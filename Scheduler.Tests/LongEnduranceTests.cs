using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using Scheduler.Core.Models;
using Scheduler.Ui;
using Scheduler.Ui.Services;
using Scheduler.Ui.ViewModels;
using Xunit;

namespace Scheduler.Tests;

public sealed partial class UiWindowConstructionTests
{
    [Fact]
    public void d3_QuarterComparisonReportsSustainedGrowth()
    {
        var rows = Enumerable.Range(0, 40).Select(i => new SampleRow("UI", i,
            100 + i * 2, 100, 100 + i, 10, 20, 20, 0, 0, 0, 0)).ToList();
        var issues = Growth(rows);
        Assert.Contains(issues, s => s.Contains("WorkingSet"));
        Assert.Contains(issues, s => s.Contains("Handles"));
        Assert.Equal(2, issues.Count);
        Assert.Empty(Growth(rows.Select(r => r with { Handles = 100, WorkingSet = r.Minute == 39 ? 500 : 100 }).ToList()));
    }

    private record SampleRow(string Role, int Minute, long WorkingSet, long PrivateBytes,
        int Handles, int Threads, int Gdi, int User, long DatabaseBytes, long Events, int Errors, int Locks);
    private static List<string> Growth(List<SampleRow> rows)
    {
        var issues = new List<string>();
        foreach (var group in rows.GroupBy(r => r.Role))
        {
            int n = group.Count() / 4;
            var first = group.Take(n).ToArray();
            var last = group.TakeLast(n).ToArray();
            void Check(string name, Func<SampleRow,double> value, double threshold = .20)
            {
                double a = first.Average(value), b = last.Average(value);
                // An isolated peak must not count as sustained growth.
                if (b > a * (1 + threshold) && last.Count(r => value(r) > a * (1 + threshold)) > n / 2)
                    issues.Add($"{group.Key} {name} {a:F1} -> {b:F1}");
            }
            Check("WorkingSet", r => r.WorkingSet, .30);
            Check("PrivateBytes", r => r.PrivateBytes, .30);
            Check("Handles", r => r.Handles);
            Check("Threads", r => r.Threads);
            Check("GDI", r => r.Gdi);
            Check("USER", r => r.User);
            // SQLite retains history. Compare space per event, including WAL, as the workload grows.
            Check("DatabaseBytes/Event", r => (double)r.DatabaseBytes / Math.Max(1,r.Events), .30);
            if (group.Any(r => r.Errors != 0 || r.Locks != 0))
                issues.Add($"{group.Key} errors={group.Max(r=>r.Errors)} locks={group.Max(r=>r.Locks)}");
        }
        return issues;
    }

    [DllImport("user32.dll")]
    private static extern int GetGuiResources(IntPtr process, int flags);

    [EnduranceFact("QUARTZ_D3")]
    public Task d3_IsolatedEndurance_OnSta() => RunOnStaAsync(async () =>
    {
        int duration = int.Parse(Environment.GetEnvironmentVariable("QUARTZ_D3_MINUTES") ?? "480");
        Assert.True(duration >= 8);
        var output = Directory.CreateDirectory(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "QuartzTaskScheduler", "endurance"));
        var csv = Path.Combine(output.FullName, $"d3-{DateTime.Now:yyyyMMdd-HHmmss}-{Environment.ProcessId}.csv");
        File.WriteAllText(csv, "Timestamp,Minute,Role,PID,WorkingSet,PrivateBytes,Handles,Threads,GDI,USER,SQLiteBytes,Events,UnexpectedErrors,Locks,ExpectedErrors\n");
        Console.WriteLine(csv);
        var root = Directory.CreateTempSubdirectory("Quartz-D3-");
        var store = new UiSettingsStore(Path.Combine(root.FullName, "ui-settings.json"));
        var registry = new ConnectionWindows(store);
        var servers = new List<EnduranceServer>();
        var windows = new List<Window>();
        var samples = new List<SampleRow>();
        using var ui = Process.GetCurrentProcess();
        void Record(int minute, Process process, EnduranceServer? server = null)
        {
            process.Refresh();
            var role = server?.Port.ToString() ?? "UI";
            long size = server == null ? 0 : root.GetDirectories(role).Single().GetFiles("quartz.db*").Sum(f => f.Length);
            int expected = server?.ExpectedErrors ?? 0;
            var row = new SampleRow(role, minute, process.WorkingSet64, process.PrivateMemorySize64,
                process.HandleCount, process.Threads.Count, GetGuiResources(process.Handle,0), GetGuiResources(process.Handle,1),
                size, server?.Count("SELECT count(*) FROM JobExecutionLogs") ?? 0,
                (server?.Errors ?? 0) - expected, server?.Locks ?? 0);
            samples.Add(row);
            File.AppendAllText(csv, $"{DateTimeOffset.Now:O},{minute},{role},{process.Id},{row.WorkingSet},{row.PrivateBytes}," +
                $"{row.Handles},{row.Threads},{row.Gdi},{row.User},{size},{row.Events},{row.Errors},{row.Locks},{expected}\n");
        }
        try
        {
            foreach (int port in new[] { 15296, 15297 })
            {
                var s = new EnduranceServer(root, port);
                servers.Add(s);
                await s.StartAsync();
                using var api = new SchedulerApiService(s.Url);
                Assert.Empty(await api.GetAllJobsAsync());
                foreach (var name in new[] { "Cron", "Interval", "Failure", "Timeout" })
                {
                    var timeout = name == "Timeout";
                    await api.CreateJobAsync(new ScheduleRequest
                    {
                        JobGroup = "D3", JobName = name, IsHidden = true,
                        FileName = Path.Combine(Environment.SystemDirectory, timeout ? "ping.exe" : "cmd.exe"),
                        Arguments = timeout ? "-n 6 127.0.0.1" : name == "Failure" ? "/d /c exit 7" : "/d /c exit 0",
                        MaxRunTimeSeconds = timeout ? 1 : 10,
                        Triggers = { name switch
                        {
                            "Interval" => new TriggerDto { RepeatInterval = 15, RepeatIntervalUnit = "Second" },
                            "Cron" => new TriggerDto { CronExpression = "3/20 * * * * ?" },
                            "Failure" => new TriggerDto { CronExpression = "10 0/3 * * * ?" },
                            _ => new TriggerDto { CronExpression = "40 1/3 * * * ?" }
                        } }
                    }, true);
                }
                var main = registry.Open(s.Url);
                windows.Add(main);
                s.Model = (MainViewModel)main.DataContext;
                var timeline = new TimelineWindow(new TimelineViewModel(main.Connection), store);
                windows.Add(timeline);
                timeline.Show();
            }
            await Task.Delay(25000);
            var clock = Stopwatch.StartNew();
            for (int i = 0; i <= duration; i++)
            {
                var delay = TimeSpan.FromMinutes(i) - clock.Elapsed;
                if (delay > TimeSpan.Zero) await Task.Delay(delay);
                foreach (var w in windows.OfType<TimelineWindow>())
                {
                    var timeline = (TimelineViewModel)w.DataContext;
                    await timeline.RefreshAsync();
                    Assert.NotEmpty(timeline.Rows);
                }
                Record(i, ui);
                foreach (var s in servers)
                {
                    Record(i, s.Host, s);
                    Assert.True(s.Model.IsConnected);
                    Assert.Equal(4, s.Model.Jobs.Count);
                }
                if (i == duration / 2)
                {
                    servers[0].Stop();
                    await Task.Delay(15000);
                    Assert.False(servers[0].Model.IsConnected);
                    Assert.True(servers[1].Model.IsConnected);
                    await servers[0].StartAsync();
                }
            }
            var issues = Growth(samples);
            foreach (var s in servers)
            {
                s.Stop();
                Assert.True(s.Count("SELECT count(*) FROM JobExecutionLogs WHERE JobName='Failure' AND EventId=203 AND ExitCode=7") > 0);
                Assert.True(s.Count("SELECT count(*) FROM JobExecutionLogs WHERE JobName='Timeout' AND EventId=328") > 0);
                foreach (var name in new[] { "Interval", "Cron" })
                    Assert.True(s.Count($"SELECT count(*) FROM JobExecutionLogs WHERE JobName='{name}' AND EventId=201") > 0);
                Assert.Equal(s.ExpectedErrors, s.Errors);
                Assert.Equal(0, s.Locks);
            }
            Assert.True(issues.Count == 0, string.Join(Environment.NewLine, issues));
        }
        finally
        {
            foreach (var w in windows.AsEnumerable().Reverse()) w.Close();
            foreach (var s in servers) s.Stop();
            root.Delete(true);
        }
    });
}
