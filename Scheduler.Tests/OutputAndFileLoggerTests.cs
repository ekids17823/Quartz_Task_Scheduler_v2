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
}
