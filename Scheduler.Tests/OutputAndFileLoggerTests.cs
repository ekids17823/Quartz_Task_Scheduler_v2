using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Scheduler.Api.Services;
using Scheduler.Core.Helpers;
using Xunit;

namespace Scheduler.Tests;

public sealed class OutputAndFileLoggerTests
{
    [Fact]
    public void TotalLimitIncludesGrowthBeforeNextRollover()
    {
        var root = Directory.CreateTempSubdirectory("QuartzLogLimit-");
        try
        {
            var logs = root.CreateSubdirectory("logs/schedules");
            var prior = Path.Combine(logs.FullName, "schedule-execution-20250101.log");
            File.WriteAllText(prior, new string('x', 900));
            using (var provider = new ScheduleExecutionFileLoggerProvider(
                new ConfigurationBuilder().Build(), root.FullName, maxFileBytesOverride: 800, maxTotalBytesOverride: 1024))
            {
                provider.CreateLogger("Scheduler.Api.LimitTest").LogInformation("New entry {Data}", new string('y', 300));
            }
            var files = logs.GetFiles("*.log");
            Assert.True(files.Sum(f => f.Length) <= 1024);
            Assert.Contains("New entry", File.ReadAllText(Assert.Single(files).FullName));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void b1d_ExactCapacityDoesNotReportTruncation()
    {
        var buffer = new TailOutputBuffer(1);
        var line = new string('x', 1024 - Environment.NewLine.Length);
        buffer.AppendLine(line);
        Assert.Equal(line + Environment.NewLine, buffer.BuildString());
    }

    [Fact]
    public void R07_TailOutputBuffer_TruncatesLargeOutputToLimitWithHeader()
    {
        var buffer = new TailOutputBuffer(16);
        var line = new string('A', 1024);
        // 寫入約 50 MB
        for (int i = 0; i < 50 * 1024; i++)
        {
            buffer.AppendLine(line);
        }

        var result = buffer.BuildString();
        Assert.StartsWith("[...已截斷，僅保留最後 16 KB...]", result);
        var headerEnd = result.IndexOf(Environment.NewLine, StringComparison.Ordinal) + Environment.NewLine.Length;
        var payloadBytes = Encoding.UTF8.GetByteCount(result.Substring(headerEnd));
        Assert.True(payloadBytes <= 16 * 1024);
    }

    [Fact]
    public void R07_FileLogger_SwallowsIOExceptionAndDoesNotThrowToCaller()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"QuartzTaskSchedulerTests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var config = new ConfigurationBuilder().Build();
            using var provider = new ScheduleExecutionFileLoggerProvider(
                config,
                dir,
                _ => throw new IOException("模擬檔案被鎖定"));
            var logger = provider.CreateLogger("Scheduler.Core.Test");

            var ex = Record.Exception(() =>
            {
                for (int i = 0; i < 50; i++)
                {
                    logger.LogInformation("Line {Index}", i);
                }
            });

            Assert.Null(ex);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void R07_FileLogger_BackgroundChannelFlushesOnDispose()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"QuartzTaskSchedulerTests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var config = new ConfigurationBuilder().Build();
            using (var provider = new ScheduleExecutionFileLoggerProvider(config, dir))
            {
                var logger = provider.CreateLogger("Scheduler.Api.Test");
                logger.LogInformation("FlushCheckMessage");
            }

            var logFile = Assert.Single(Directory.GetFiles(Path.Combine(dir, "logs", "schedules"), "schedule-execution-*.log"));
            var content = File.ReadAllText(logFile);
            Assert.Contains("FlushCheckMessage", content);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void N15_FileLogger_RollsOverWhenExceedingMaxFileSize()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"QuartzTaskSchedulerTests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var config = new ConfigurationBuilder().Build();
            using (var provider = new ScheduleExecutionFileLoggerProvider(
                config, dir, maxFileBytesOverride: 512, maxTotalBytesOverride: 1024 * 1024))
            {
                var logger = provider.CreateLogger("Scheduler.Api.RollTest");
                for (int i = 0; i < 15; i++)
                {
                    logger.LogInformation("RollPayload-{Index}-{Data}", i, new string('X', 120));
                }
            }

            var logDir = Path.Combine(dir, "logs", "schedules");
            var files = Directory.GetFiles(logDir, "schedule-execution-*.log").Select(Path.GetFileName).OrderBy(x => x).ToList();
            Assert.True(files.Count >= 2);
            Assert.Contains(files, name => name!.Contains("_001.log", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void N15_FileLogger_DeletesOldestWhenExceedingMaxTotalSize_AndPreservesActiveFile()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"QuartzTaskSchedulerTests-{Guid.NewGuid():N}");
        var logDir = Path.Combine(dir, "logs", "schedules");
        Directory.CreateDirectory(logDir);
        try
        {
            var old1 = Path.Combine(logDir, "schedule-execution-20260101.log");
            var old2 = Path.Combine(logDir, "schedule-execution-20260102_001.log");
            File.WriteAllText(old1, new string('1', 600));
            File.SetLastWriteTimeUtc(old1, DateTime.UtcNow.AddDays(-5));
            File.WriteAllText(old2, new string('2', 600));
            File.SetLastWriteTimeUtc(old2, DateTime.UtcNow.AddDays(-2));

            var config = new ConfigurationBuilder().Build();
            using (var provider = new ScheduleExecutionFileLoggerProvider(
                config, dir, maxFileBytesOverride: 2048, maxTotalBytesOverride: 1000))
            {
                var logger = provider.CreateLogger("Scheduler.Api.LimitTest");
                logger.LogInformation("ActiveLogEntry-{Data}", new string('A', 200));
            }

            Assert.False(File.Exists(old1));
            Assert.True(File.Exists(Path.Combine(logDir, $"schedule-execution-{DateTime.Today:yyyyMMdd}.log")));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void N15_FileLogger_RetentionCleanupCoversRolledFiles()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"QuartzTaskSchedulerTests-{Guid.NewGuid():N}");
        var logDir = Path.Combine(dir, "logs", "schedules");
        Directory.CreateDirectory(logDir);
        try
        {
            var expiredRolled = Path.Combine(logDir, "schedule-execution-20250101_003.log");
            File.WriteAllText(expiredRolled, "expired");
            File.SetLastWriteTimeUtc(expiredRolled, DateTime.UtcNow.AddDays(-45));

            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["ScheduleExecutionFileLog:RetentionDays"] = "30" })
                .Build();

            using (var provider = new ScheduleExecutionFileLoggerProvider(config, dir))
            {
                provider.CreateLogger("Scheduler.Api.RetentionTest").LogInformation("TriggerCleanup");
            }

            Assert.False(File.Exists(expiredRolled));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task R02_TrayConsoleOutput_WriteLineDoesNotBlockAndRespectsBufferLimit()
    {
        // 第一階段：驗證初始化前最多保留 1000 行緩衝
        await TrayConsoleOutput.ShutdownForTestAsync();
        for (int i = 0; i < 1200; i++)
        {
            TrayConsoleOutput.WriteLine($"PreInit-{i}");
        }

        var preReceived = new List<string>();
        TrayConsoleOutput.Initialize(line =>
        {
            lock (preReceived)
            {
                preReceived.Add(line);
            }
        });
        await TrayConsoleOutput.ShutdownForTestAsync();

        Assert.Equal(1000, preReceived.Count);
        Assert.DoesNotContain(preReceived, x => x == "PreInit-0");
        Assert.Contains(preReceived, x => x == "PreInit-200");
        Assert.Contains(preReceived, x => x == "PreInit-1199");

        // 第二階段：驗證消費端被阻塞時 WriteLine 不阻塞且遵循 5000 上限
        using var blockGate = new ManualResetEventSlim(false);
        using var firstItemEntered = new ManualResetEventSlim(false);
        var postReceived = new List<string>();
        TrayConsoleOutput.Initialize(line =>
        {
            firstItemEntered.Set();
            blockGate.Wait(TimeSpan.FromSeconds(5));
            lock (postReceived)
            {
                postReceived.Add(line);
            }
        });

        TrayConsoleOutput.WriteLine("First");
        Assert.True(firstItemEntered.Wait(TimeSpan.FromSeconds(2)));

        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 6000; i++)
        {
            TrayConsoleOutput.WriteLine($"PostInit-{i}");
        }
        sw.Stop();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2));

        blockGate.Set();
        await TrayConsoleOutput.ShutdownForTestAsync();
        Assert.Contains(postReceived, x => x == "First");
        Assert.Contains(postReceived, x => x == "PostInit-5999");
        Assert.True(postReceived.Count <= 5001);
    }

    [Fact]
    public void R02_DefaultWebApplicationBuilder_RegistersBuiltInConsoleLoggerProvider()
    {
        var defaultBuilder = Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder();
        var providerTypes = defaultBuilder.Logging.Services
            .Where(s => s.ServiceType == typeof(ILoggerProvider))
            .Select(s => s.ImplementationType?.FullName)
            .ToList();

        Assert.Contains(providerTypes, t => t != null && t.Contains("ConsoleLoggerProvider"));
    }
}
