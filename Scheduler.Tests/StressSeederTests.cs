using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Quartz;
using Scheduler.Api.Services;
using Scheduler.Core.Models;
using Scheduler.Core.Services;
using Xunit;

namespace Scheduler.Tests;

[Collection("ApiIntegration")]
public class StressSeederTests
{
    private readonly JobsApiIntegrationFixture _fixture;

    public StressSeederTests(JobsApiIntegrationFixture fixture)
    {
        _fixture = fixture;
    }
    [Fact]
    public void P0_StressSeeder_RequiresExplicitDbPath()
    {
        var result = RunStressSeeder(Array.Empty<string>());
        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("--db-path", result.StdErr + result.StdOut);

        string repoProductionDb = Path.Combine(FindRepoRoot(), "Scheduler.Api", "quartz.db");
        var prodGuardResult = RunStressSeeder(new[] { "--db-path", repoProductionDb });
        Assert.NotEqual(0, prodGuardResult.ExitCode);
        Assert.Contains("拒絕操作正式資料庫路徑", prodGuardResult.StdErr);
    }

    [Fact]
    public async Task P0_StressSeeder_SeedsTempCopyWithQuartzJobsLogsOutputsAndSummary()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "StressSeederTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string dbPath = Path.Combine(tempDir, "quartz.db");

        try
        {
            var result = RunStressSeeder(new[]
            {
                "--db-path", dbPath,
                "--job-count", "2",
                "--days", "1",
                "--runs-per-job-per-day", "3",
                "--output-ratio", "0.5",
                "--output-kb", "4"
            });

            Assert.True(result.ExitCode == 0, $"StressSeeder failed: {result.StdErr}\n{result.StdOut}");
            Assert.True(File.Exists(dbPath));
            Assert.Contains("事件總筆數：30", result.StdOut);

            var db = new SchedulerDatabase(tempDir);
            await using (var conn = db.CreateConnection())
            {
                await conn.OpenAsync();
                Assert.Equal(2L, await CountAsync(conn, "QRTZ_JOB_DETAILS"));
                Assert.Equal(2L, await CountAsync(conn, "QRTZ_TRIGGERS"));
                Assert.Equal(30L, await CountAsync(conn, "JobExecutionLogs"));
                Assert.Equal(3L, await CountAsync(conn, "JobExecutionOutputs"));
                Assert.Equal(2L, await CountAsync(conn, "JobRunSummary"));
            }

            var logQuery = new JobLogQueryService(db);
            var summary = await logQuery.GetRunSummaryAsync();
            Assert.Equal(2, summary.LastRunResults.Count);
            Assert.Equal(2, summary.LastRunTimes.Count);

            var logs = await logQuery.GetJobLogsAsync("StressGroup_1", "StressJob_0001");
            Assert.Equal(15, logs.Count);
            var logWithOutput = Assert.Single(logs.Where(l => l.HasOutput).Take(1));
            var output = await logQuery.GetJobLogOutputAsync("StressGroup_1", "StressJob_0001", logWithOutput.Id);
            Assert.NotNull(output);
            Assert.True(Encoding.UTF8.GetByteCount(output!.StdOut ?? string.Empty) >= 4 * 1024);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(tempDir, recursive: true);
            }
            catch
            {
                // Best effort cleanup for SQLite temp files.
            }
        }
    }

    [Fact]
    public async Task B6_StressSeeder_SeededJobsAreVisibleViaApiAndPausedByDefault()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "StressSeederApiTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string dbPath = Path.Combine(tempDir, "quartz.db");
        string repoRoot = FindRepoRoot();
        File.Copy(Path.Combine(repoRoot, "Scheduler.Api", "tables_sqlite.sql"), Path.Combine(tempDir, "tables_sqlite.sql"));

        try
        {
            var result = RunStressSeeder(new[]
            {
                "--db-path", dbPath,
                "--job-count", "3",
                "--days", "1",
                "--runs-per-job-per-day", "2",
                "--output-ratio", "0.5",
                "--output-kb", "4"
            });

            Assert.True(result.ExitCode == 0, $"StressSeeder failed: {result.StdErr}\n{result.StdOut}");

            await using (var conn = new SqliteConnection($"Data Source={dbPath};Cache=Private"))
            {
                await conn.OpenAsync();
                await using var schedCmd = conn.CreateCommand();
                schedCmd.CommandText = "SELECT DISTINCT SCHED_NAME FROM QRTZ_JOB_DETAILS;";
                var schedName = Convert.ToString(await schedCmd.ExecuteScalarAsync());
                Assert.Equal("QuartzScheduler", schedName);
            }
            SqliteConnection.ClearAllPools();

            await using var factory = new WebApplicationFactory<Program>()
                .WithWebHostBuilder(builder =>
                {
                    builder.UseEnvironment("Testing");
                    builder.UseContentRoot(tempDir);
                    builder.UseSetting("Kestrel:Endpoints:Http:Url", "http://localhost:0");
                    builder.ConfigureServices(services =>
                    {
                        var eventLogDescriptors = services
                            .Where(d => d.ServiceType == typeof(ILoggerProvider)
                                && d.ImplementationType?.FullName?.Contains("EventLogLoggerProvider", StringComparison.Ordinal) == true)
                            .ToList();
                        foreach (var d in eventLogDescriptors)
                        {
                            services.Remove(d);
                        }
                    });
                });

            using var client = factory.CreateClient();
            var jobs = await client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
            Assert.NotNull(jobs);
            Assert.Equal(3, jobs!.Count);
            Assert.All(jobs, job =>
            {
                Assert.StartsWith("StressJob_", job.JobName);
                Assert.Equal("已停用", job.State);
                Assert.All(job.Triggers, t => Assert.Equal("已停用", t.State));
            });

            await using (var conn = new SqliteConnection($"Data Source={dbPath};Cache=Private"))
            {
                await conn.OpenAsync();
                await using var misfireCountCmd = conn.CreateCommand();
                misfireCountCmd.CommandText = "SELECT COUNT(1) FROM JobExecutionLogs WHERE EventId = 330;";
                Assert.Equal(0L, Convert.ToInt64(await misfireCountCmd.ExecuteScalarAsync()));
            }

            try
            {
                var sched = await factory.Services.GetRequiredService<ISchedulerFactory>().GetScheduler();
                if (!sched.IsShutdown)
                {
                    await sched.Shutdown(waitForJobsToComplete: false);
                }
            }
            catch
            {
            }
        }
        finally
        {
            Quartz.Logging.LogContext.SetCurrentLogProvider(_fixture.Services.GetRequiredService<ILoggerFactory>());
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(tempDir, recursive: true);
            }
            catch
            {
            }
        }
    }

    private static async Task<long> CountAsync(SqliteConnection conn, string tableName)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(1) FROM {tableName};";
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    private static (int ExitCode, string StdOut, string StdErr) RunStressSeeder(string[] toolArgs)
    {
        string repoRoot = FindRepoRoot();
        string dllPath = Path.Combine(repoRoot, "tools", "StressSeeder", "bin", "Debug", "net8.0", "StressSeeder.dll");
        string csprojPath = Path.Combine(repoRoot, "tools", "StressSeeder", "StressSeeder.csproj");

        var psi = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = repoRoot,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        if (File.Exists(dllPath))
        {
            psi.ArgumentList.Add(dllPath);
        }
        else
        {
            psi.ArgumentList.Add("run");
            psi.ArgumentList.Add("--project");
            psi.ArgumentList.Add(csprojPath);
            psi.ArgumentList.Add("--");
        }

        foreach (var arg in toolArgs)
        {
            psi.ArgumentList.Add(arg);
        }

        using var proc = Process.Start(psi)!;
        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit(30000);
        return (proc.ExitCode, stdout, stderr);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "QuartzTaskScheduler.slnx")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Unable to locate QuartzTaskScheduler.slnx.");
    }
}
