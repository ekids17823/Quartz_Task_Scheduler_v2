using Microsoft.Extensions.Logging.Abstractions;
using Quartz;
using Quartz.Impl;
using Quartz.Spi;
using Scheduler.Core.Constants;
using Scheduler.Core.Helpers;
using Scheduler.Core.Jobs;
using Scheduler.Core.Services;
using Xunit;

namespace Scheduler.Tests;

public class LegacyCompatibilityTests
{
    private sealed class RecordingLogService : IJobExecutionLogService
    {
        public List<(int EventId, bool IsSuccess, int? ExitCode, string? ErrorMessage)> Events { get; } = new();

        public Task SaveAsync(
            int eventId,
            string correlationId,
            string jobName,
            string jobGroup,
            DateTime fireTimeUtc,
            long runTimeMs,
            bool isSuccess,
            int? exitCode,
            string? stdOut,
            string? stdErr,
            string? errorMessage)
        {
            Events.Add((eventId, isSuccess, exitCode, errorMessage));
            return Task.CompletedTask;
        }

        public Task DeleteSummaryAsync(string group, string name) => Task.CompletedTask;
    }

    private sealed class LegacyTestJobContext : IJobExecutionContext
    {
        public LegacyTestJobContext(IJobDetail jobDetail, ITrigger trigger)
        {
            JobDetail = jobDetail;
            Trigger = trigger;
            MergedJobDataMap = new JobDataMap();
            foreach (var kvp in jobDetail.JobDataMap)
            {
                MergedJobDataMap.Put(kvp.Key, kvp.Value);
            }
            foreach (var kvp in trigger.JobDataMap)
            {
                MergedJobDataMap.Put(kvp.Key, kvp.Value);
            }
            FireTimeUtc = DateTimeOffset.UtcNow;
            ScheduledFireTimeUtc = FireTimeUtc;
        }

        public IScheduler Scheduler => null!;
        public ITrigger Trigger { get; }
        public ICalendar? Calendar => null;
        public bool Recovering => false;
        public TriggerKey RecoveringTriggerKey => throw new NotSupportedException();
        public int RefireCount => 0;
        public JobDataMap MergedJobDataMap { get; }
        public IJobDetail JobDetail { get; }
        public IJob JobInstance => null!;
        public DateTimeOffset FireTimeUtc { get; }
        public DateTimeOffset? ScheduledFireTimeUtc { get; }
        public DateTimeOffset? PreviousFireTimeUtc => null;
        public DateTimeOffset? NextFireTimeUtc => null;
        public string FireInstanceId { get; } = Guid.NewGuid().ToString("N");
        public object? Result { get; set; }
        public TimeSpan JobRunTime => TimeSpan.Zero;
        public CancellationToken CancellationToken => CancellationToken.None;
        public void Put(object key, object objectValue) { }
        public object? Get(object key) => null;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task B2_LegacyJobWithoutNewKeys_HiddenAndVisible_ExecuteSuccessfully(bool isHidden)
    {
        var logService = new RecordingLogService();
        var job = new ProcessRunnerJob(NullLogger<ProcessRunnerJob>.Instance, logService);

        // 僅含舊版基本欄位，完全不含 OutputEncoding/SuccessExitCodes/MaxOutputKB/MisfireGraceMinutes/Retry 等新增 key
        var detail = JobBuilder.Create<ProcessRunnerJob>()
            .WithIdentity($"LegacyJob_{isHidden}", "LegacyGroup")
            .UsingJobData("FileName", "cmd.exe")
            .UsingJobData("Arguments", "/c exit 0")
            .UsingJobData("IsHidden", isHidden ? "True" : "False")
            .Build();

        var trigger = TriggerBuilder.Create()
            .WithIdentity($"LegacyTrigger_{isHidden}", "LegacyGroup")
            .ForJob(detail.Key)
            .StartNow()
            .Build();

        await job.Execute(new LegacyTestJobContext(detail, trigger));

        Assert.Contains(logService.Events, e => e.EventId == SchedulerEventIds.ActionCompleted && e.IsSuccess && e.ExitCode == 0);
        Assert.DoesNotContain(logService.Events, e => e.EventId == SchedulerEventIds.ActionFailed);
    }

    [Fact]
    public void B2_JobDataMapExtensions_MissingKeysReturnDefaults()
    {
        var empty = new JobDataMap();
        JobDataMap? nullMap = null;

        Assert.Null(empty.GetStringOrDefault("OutputEncoding"));
        Assert.Equal("OEM", empty.GetNonEmptyStringOrDefault("OutputEncoding", "OEM"));
        Assert.Equal("0", empty.GetNonEmptyStringOrDefault("SuccessExitCodes", "0"));
        Assert.Equal(10, empty.GetIntOrDefault("MisfireGraceMinutes", 10));
        Assert.Equal(0, empty.GetIntOrDefault("RetryCount", 0));
        Assert.Equal(60, empty.GetIntOrDefault("RetryDelaySeconds", 60));
        Assert.Null(empty.GetNullableInt("MaxOutputKB"));
        Assert.True(empty.GetBoolOrDefault("MisfireActionFireAndProceed", true));
        Assert.False(empty.GetBoolOrDefault("IsDisabled", false));
        Assert.Null(empty.GetNullableDateTimeOffset("CreatedAtUtc"));
        Assert.Equal("OEM", nullMap.GetNonEmptyStringOrDefault("OutputEncoding", "OEM"));
    }
}
