using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Data.Sqlite;
using Scheduler.Core.Models;
using Scheduler.Ui;
using Scheduler.Ui.Services;
using Scheduler.Ui.ViewModels;
using Xunit;

namespace Scheduler.Tests;

public sealed partial class UiWindowConstructionTests
{
    private sealed class EnduranceFactAttribute : FactAttribute
    {
        public EnduranceFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("QUARTZ_R8") != "1")
                Skip = "Set QUARTZ_R8=1 to run the isolated 30-minute test.";
        }
    }

    [EnduranceFact]
    public Task r8_IsolatedEndurance_OnSta() => RunOnStaAsync(async () =>
    {
        var root = Directory.CreateTempSubdirectory("Quartz-R8-");
        var store = new UiSettingsStore(Path.Combine(root.FullName, "ui-settings.json"));
        var registry = new ConnectionWindows(store);
        var windows = new List<Window>();
        var servers = new List<EnduranceServer>();
        var report = Path.Combine(AppContext.BaseDirectory, "r8-results.txt");
        File.WriteAllText(report, $"Private MiB / handles / threads, count 201. Temp={root.FullName}\n");
        void Record(string line) => File.AppendAllText(report, $"{DateTimeOffset.Now:O} {line}\n");
        using var ui = Process.GetCurrentProcess();
        try
        {
            foreach (int port in new[] { 15296, 15297 })
            {
                var server = new EnduranceServer(root, port);
                servers.Add(server);
                await server.StartAsync();
                await server.SeedAsync();
                Record($"seeded {port} PID {server.Host.Id}");
            }

            foreach (var server in servers)
            {
                var main = registry.Open(server.Url);
                windows.Add(main);
                server.Model = (MainViewModel)main.DataContext;
                var timeline = new TimelineWindow(new TimelineViewModel(main.Connection), store);
                windows.Add(timeline);
                timeline.Show();
            }
            await Task.Delay(12000);
            Assert.All(servers, s => Assert.Equal(50, s.Model.Jobs.Count));
            Assert.All(windows.OfType<TimelineWindow>(), w =>
                Assert.NotEmpty(((TimelineViewModel)w.DataContext).Rows));

            var clock = Stopwatch.StartNew();
            for (int minutes = 0; minutes <= 30; minutes += 5)
            {
                var wait = TimeSpan.FromMinutes(minutes) - clock.Elapsed;
                if (wait > TimeSpan.Zero) await Task.Delay(wait);
                Record($"{minutes} UI {Sample(ui)}");
                foreach (var s in servers)
                {
                    Record($"{minutes} {s.Port} {Sample(s.Host)} events={s.Count()} connected={s.Model.IsConnected}");
                    Assert.True(s.Model.IsConnected);
                    Assert.Equal(50, s.Model.Jobs.Count);
                    Assert.True(s.Count() > 0);
                }

                if (minutes == 15)
                {
                    var first = servers[0];
                    first.Stop();
                    await Task.Delay(15000);
                    Assert.False(first.Model.IsConnected);
                    Assert.True(servers[1].Model.IsConnected);
                    Record("disconnected");
                    await first.StartAsync();
                    await Task.Delay(12000);
                    Assert.True(first.Model.IsConnected);
                    Assert.True(first.Model.OpenAddJobCommand.CanExecute(null));
                    Record($"recovered PID {first.Host.Id}");
                }
            }
            foreach (var s in servers)
            {
                s.Stop();
                Record($"{s.Port} lock={s.Locks} errors={s.Errors}");
                Assert.Equal(0, s.Locks);
                Assert.Equal(0, s.Errors);
            }
        }
        finally
        {
            foreach (var w in windows.AsEnumerable().Reverse()) w.Close();
            foreach (var s in servers) s.Stop();
            root.Delete(true);
            Record("cleanup complete");
        }
    });

    private static string Sample(Process process)
    {
        process.Refresh();
        return $"{process.PrivateMemorySize64 / 1048576.0:F1}/{process.HandleCount}/{process.Threads.Count}";
    }

    private sealed class EnduranceServer
    {
        private readonly string _dir;
        internal int Port { get; }
        internal string Url => $"http://127.0.0.1:{Port}/";
        internal Process Host { get; private set; } = null!;
        internal MainViewModel Model { get; set; } = null!;
        internal int Errors;
        internal int Locks;
        private bool _running;

        internal EnduranceServer(DirectoryInfo root, int port)
        {
            Port = port;
            _dir = root.CreateSubdirectory(port.ToString()).FullName;
            var bin = new DirectoryInfo(AppContext.BaseDirectory);
            var source = Path.Combine(bin.Parent!.Parent!.Parent!.Parent!.FullName,
                "Scheduler.Api", "bin", bin.Parent.Name, bin.Name);
            foreach (var pattern in new[] { "*.dll", "*.deps.json", "*.runtimeconfig.json", "appsettings.json", "tables_sqlite.sql" })
                foreach (var file in Directory.GetFiles(source, pattern))
                    File.Copy(file, Path.Combine(_dir, Path.GetFileName(file)));
            const string native = "runtimes/win-x64/native/e_sqlite3.dll";
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_dir, native))!);
            File.Copy(Path.Combine(source, native), Path.Combine(_dir, native));
        }

        internal async Task StartAsync()
        {
            var start = new ProcessStartInfo("dotnet", "Scheduler.Api.dll")
            {
                WorkingDirectory = _dir, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            start.Environment["ASPNETCORE_ENVIRONMENT"] = "Testing";
            start.Environment["DOTNET_ENVIRONMENT"] = "Testing";
            start.Environment["Kestrel__Endpoints__Http__Url"] = Url;
            start.Environment["Logging__LogLevel__Default"] = "Warning";
            Host = Process.Start(start)!;
            _running = true;
            Host.OutputDataReceived += Inspect;
            Host.ErrorDataReceived += Inspect;
            Host.BeginOutputReadLine();
            Host.BeginErrorReadLine();
            using var client = new SchedulerApiService(Url);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (!Host.HasExited)
            {
                try
                {
                    var health = await client.CheckHealthAsync(timeout.Token);
                    Assert.Equal(Host.Id, health.ProcessId);
                    return;
                }
                catch (System.Net.Http.HttpRequestException) { await Task.Delay(300, timeout.Token); }
            }
            throw new InvalidOperationException($"API exited {Host.ExitCode}");
        }

        private void Inspect(object sender, DataReceivedEventArgs e)
        {
            if (e.Data is not string line) return;
            if (line.Contains("database is locked", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("SQLITE_BUSY") || line.Contains("SQLITE_LOCKED")) Interlocked.Increment(ref Locks);
            if (line.StartsWith("fail:") || line.StartsWith("crit:") || line.Contains("Exception"))
                Interlocked.Increment(ref Errors);
        }

        internal async Task SeedAsync()
        {
            using var client = new SchedulerApiService(Url);
            Assert.Empty(await client.GetAllJobsAsync());
            for (int i = 0; i < 50; i++)
                await client.CreateJobAsync(new ScheduleRequest
                {
                    JobName = $"R8_{i:D2}", JobGroup = "R8", IsHidden = true,
                    FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                    Arguments = "/d /c exit 0",
                    Triggers = { new TriggerDto { CronExpression = $"{i % 10}/10 * * * * ?" } }
                }, true);
        }

        internal int Count()
        {
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(_dir, "quartz.db"), Mode = SqliteOpenMode.ReadOnly, Pooling = false
            }.ToString());
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT count(*) FROM JobExecutionLogs WHERE EventId=201";
            return Convert.ToInt32(cmd.ExecuteScalar());
        }

        internal void Stop()
        {
            if (!_running) return;
            if (!Host.HasExited) Host.Kill(entireProcessTree: true);
            Host.WaitForExit();
            Host.Dispose();
            _running = false;
        }
    }
}