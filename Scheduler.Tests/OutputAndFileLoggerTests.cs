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
        var dir = Path.Combine(Path.GetTempPath(), "QuartzTaskSchedulerTests", Guid.NewGuid().ToString("N"));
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
        var dir = Path.Combine(Path.GetTempPath(), "QuartzTaskSchedulerTests", Guid.NewGuid().ToString("N"));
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
        var dir = Path.Combine(Path.GetTempPath(), "QuartzTaskSchedulerTests", Guid.NewGuid().ToString("N"));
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
        var dir = Path.Combine(Path.GetTempPath(), "QuartzTaskSchedulerTests", Guid.NewGuid().ToString("N"));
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
        var dir = Path.Combine(Path.GetTempPath(), "QuartzTaskSchedulerTests", Guid.NewGuid().ToString("N"));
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
}
