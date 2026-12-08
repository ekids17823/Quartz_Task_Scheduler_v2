using Scheduler.Ui.Services;
using Xunit;

namespace Scheduler.Tests;

public sealed class ConnectionDiagnosticsLogTests
{
    [Fact]
    public async Task N16_DiagnosticsLog_SkipsNormalSuccessAndWritesHourlySummaryAndStateChange()
    {
        var dir = Path.Combine(Path.GetTempPath(), "QuartzTaskSchedulerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var t1 = new DateTime(2026, 12, 8, 10, 15, 0, DateTimeKind.Utc);
            var t2 = new DateTime(2026, 12, 8, 11, 0, 5, DateTimeKind.Utc);

            await using (var log = new ConnectionDiagnosticsLog(dir))
            {
                log.RecordHealthProbe(true, 12, t1);
                log.RecordJobsRefresh(true);
                log.RecordHealthProbe(true, 28, t1.AddSeconds(3));
                log.RecordJobsRefresh(true);

                // 換小時應自動產生上一小時摘要
                log.RecordHealthProbe(false, 3000, t2);
                log.Write(new { Event = "ConnectionStateChanged", FinalConnectionState = "Degraded" });
            }

            var file = Assert.Single(Directory.GetFiles(dir, "ui-connection-*.jsonl"));
            var lines = await File.ReadAllLinesAsync(file);
            Assert.Contains(lines, l => l.Contains("ConnectionHourlySummary") && l.Contains("\"ProbeCount\":2") && l.Contains("\"MaxDurationMs\":28"));
            Assert.Contains(lines, l => l.Contains("ConnectionStateChanged"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task N16_DiagnosticsLog_EnforcesMaxTotalSizeLimit()
    {
        var dir = Path.Combine(Path.GetTempPath(), "QuartzTaskSchedulerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var oldFile = Path.Combine(dir, "ui-connection-20260101.jsonl");
            await File.WriteAllTextAsync(oldFile, new string('Z', 1024));
            File.SetLastWriteTimeUtc(oldFile, DateTime.UtcNow.AddDays(-5));

            await using (var log = new ConnectionDiagnosticsLog(dir, maxTotalBytes: 500))
            {
                log.Write(new { Event = "ConnectionProbeFailed", Message = "TriggerCleanup" });
            }

            Assert.False(File.Exists(oldFile));
            var todayFile = Path.Combine(dir, $"ui-connection-{DateTime.Now:yyyyMMdd}.jsonl");
            Assert.True(File.Exists(todayFile));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void R15_RecordUnhandledException_WritesDiagnosticsWithoutThrowing()
    {
        var dir = Path.Combine(Path.GetTempPath(), "QuartzTaskSchedulerTests", Guid.NewGuid().ToString("N"));
        try
        {
            Scheduler.Ui.App.RecordUnhandledException("DispatcherUnhandledException", new InvalidOperationException("UI Test Error"), dir);
            var file = Assert.Single(Directory.GetFiles(dir, "ui-unhandled-*.jsonl"));
            var content = File.ReadAllText(file);
            Assert.Contains("DispatcherUnhandledException", content);
            Assert.Contains("UI Test Error", content);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}
