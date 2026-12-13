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
        public EnduranceFactAttribute(string flag = "QUARTZ_R8")
        {
            if (Environment.GetEnvironmentVariable(flag) != "1")
                Skip = $"Set {flag}=1 to run the isolated endurance test.";
        }
    }

    [Fact]
    public async Task c4a_OccupiedPortLeavesDiagnostic()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        var root = Directory.CreateTempSubdirectory("Quartz-Port-");
        try
        {
            var server = new EnduranceServer(root, port);
            try
            {
                server.Launch();
                await server.Host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
                Assert.NotEqual(0, server.Host.ExitCode);
                var files = root.GetFiles("schedule-execution-*.log", SearchOption.AllDirectories);
                Assert.Contains($":{port}", string.Join("\n", files.Select(f => File.ReadAllText(f.FullName))));
            }
            finally { server.Stop(); }
        }
        finally { root.Delete(true); }
    }

    [EnduranceFact("QUARTZ_C5")]
    public Task c5_IsolatedEndurance_OnSta() => RunEndurance(false, shortRun: true);

    [EnduranceFact]
    public Task r8_IsolatedEndurance_OnSta() => RunEndurance(false);

    [EnduranceFact("QUARTZ_B6")]
    public Task b6_IsolatedEndurance_OnSta() => RunEndurance(true);

    private static Task RunEndurance(bool extended, bool shortRun = false) => RunOnStaAsync(async () =>
    {
        var root = Directory.CreateTempSubdirectory("Quartz-R8-");
        var store = new UiSettingsStore(Path.Combine(root.FullName, "ui-settings.json"));
        var registry = new ConnectionWindows(store);
        var windows = new List<Window>();
        var servers = new List<EnduranceServer>();
        var report = Path.Combine(AppContext.BaseDirectory, shortRun ? "c5-results.txt" : extended ? "b6-results.txt" : "r8-results.txt");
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
                if (extended && port == 15297) await server.SeedLoadAsync();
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
            Assert.All(servers, s => Assert.Equal(s.ExpectedJobs, s.Model.Jobs.Count));
            Assert.All(windows.OfType<TimelineWindow>(), w =>
                Assert.NotEmpty(((TimelineViewModel)w.DataContext).Rows));

            var clock = Stopwatch.StartNew();
            for (int minutes = 0; minutes <= (shortRun ? 10 : extended ? 60 : 30); minutes += extended ? 1 : 5)
            {
                var wait = TimeSpan.FromMinutes(minutes) - clock.Elapsed;
                if (wait > TimeSpan.Zero) await Task.Delay(wait);
                Record($"{minutes} UI {Sample(ui)}");
                if (minutes % 5 != 0) continue;
                foreach (var s in servers)
                {
                    Record($"{minutes} {s.Port} {Sample(s.Host)} events={s.Count()} connected={s.Model.IsConnected}");
                    Assert.True(s.Model.IsConnected);
                    Assert.Equal(s.ExpectedJobs, s.Model.Jobs.Count);
                    Assert.True(s.Count() > 0);
                }

                if (extended && minutes < 50)
                {
                    await servers[1].ExerciseAsync();
                    await servers[1].ExerciseAsync();
                    Record($"manual stops={servers[1].ManualStops}");
                }

                if (minutes == (shortRun ? 5 : 15))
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
            if (extended)
            {
                var loaded = servers[1];
                Record($"outputs={loaded.Outputs} timeouts={loaded.Timeouts} manual={loaded.ManualStops}");
                Assert.True(loaded.Outputs >= 8900);
                Assert.True(loaded.Timeouts >= 710);
                Assert.Equal(20, loaded.ManualStops);
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                Record($"UI after GC {Sample(ui)}");
            }
            foreach (var s in servers)
            {
                s.Stop();
                Record($"{s.Port} lock={s.Locks} errors={s.Errors} expected328={s.StopLogs}");
                Assert.Equal(0, s.Locks);
                Assert.Equal(s.StopLogs, s.Errors);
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
        internal int StopLogs;
        internal int ExpectedErrors;
        internal int ExpectedJobs { get; private set; } = 50;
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

        internal void Launch()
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
        }

        internal async Task StartAsync()
        {
            Launch();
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
            if (line.Contains("ActionStopped(328) Job=B6/") && line.Contains(" Error="))
                Interlocked.Increment(ref StopLogs);
            if (line.Contains("ActionStopped(328) Job=D3/Timeout Error=") ||
                line.Contains("ActionFailed(203) Job=D3/Failure Error="))
                Interlocked.Increment(ref ExpectedErrors);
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

        internal async Task SeedLoadAsync()
        {
            using var client = new SchedulerApiService(Url);
            for (int i = 0; i < 5; i++)
                await client.CreateJobAsync(new ScheduleRequest
                {
                    JobName = $"Output{i}", JobGroup = "B6", IsHidden = true,
                    FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                    Arguments = "/d /c echo " + new string('x', 1024),
                    Triggers = { new TriggerDto { CronExpression = $"{i % 2}/2 * * * * ?" } }
                }, true);
            for (int i = 0; i < 3; i++)
            {
                var job = new ScheduleRequest
                {
                    JobName = i == 2 ? "Manual" : $"Timeout{i}", JobGroup = "B6", IsHidden = true,
                    MaxRunTimeSeconds = i == 2 ? 15 : 1,
                    FileName = Path.Combine(Environment.SystemDirectory, "ping.exe"),
                    Arguments = "-n 30 127.0.0.1"
                };
                if (i < 2) job.Triggers.Add(new TriggerDto { CronExpression = $"{i * 5}/10 * * * * ?" });
                await client.CreateJobAsync(job, true);
            }
            ExpectedJobs += 8;
        }

        internal int Outputs => Count("SELECT count(*) FROM JobExecutionOutputs WHERE length(StdOut) >= 1024");
        internal int Timeouts => Count("SELECT count(*) FROM JobExecutionLogs WHERE JobGroup='B6' AND JobName LIKE 'Timeout%' AND EventId=328");
        internal int ManualStops => Count("SELECT count(*) FROM JobExecutionLogs WHERE JobGroup='B6' AND JobName='Manual' AND EventId=328");

        internal async Task ExerciseAsync()
        {
            using var client = new SchedulerApiService(Url);
            int target = ManualStops + 1;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await client.TriggerJobAsync("B6", "Manual");
            while (Count("SELECT count(*) FROM JobExecutionLogs WHERE JobGroup='B6' AND JobName='Manual' AND EventId=129") < target)
                await Task.Delay(100, timeout.Token);
            await client.InterruptJobAsync("B6", "Manual");
            while (ManualStops < target) await Task.Delay(100, timeout.Token);
        }

        internal int Count(string sql = "SELECT count(*) FROM JobExecutionLogs WHERE EventId=201")
        {
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(_dir, "quartz.db"), Mode = SqliteOpenMode.ReadOnly, Pooling = false
            }.ToString());
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = sql;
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