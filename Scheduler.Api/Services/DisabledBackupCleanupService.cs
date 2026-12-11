using Quartz;
using Scheduler.Core.Constants;

namespace Scheduler.Api.Services;

/// <summary>
/// 當 <c>DatabaseBackup:Enabled</c> 為 false 時，於 Quartz 開始觸發之前刪除資料庫中先前保存的
/// <c>System/System_DatabaseBackup</c> 工作與觸發器，避免關閉備份後仍持續每日執行。
/// 必須註冊在 <c>AddQuartzHostedService</c> 之前。
/// </summary>
public sealed class DisabledBackupCleanupService : IHostedService
{
    private readonly ISchedulerFactory _schedulerFactory;
    private readonly IConfiguration _configuration;
    private readonly ILogger<DisabledBackupCleanupService> _logger;

    public DisabledBackupCleanupService(
        ISchedulerFactory schedulerFactory,
        IConfiguration configuration,
        ILogger<DisabledBackupCleanupService> logger)
    {
        _schedulerFactory = schedulerFactory;
        _configuration = configuration;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (_configuration.GetValue("DatabaseBackup:Enabled", true))
        {
            return;
        }

        try
        {
            var scheduler = await _schedulerFactory.GetScheduler(cancellationToken);
            if (await scheduler.CheckExists(SystemJobs.DatabaseBackupJobKey, cancellationToken))
            {
                await scheduler.DeleteJob(SystemJobs.DatabaseBackupJobKey, cancellationToken);
                _logger.LogInformation("資料庫自動備份已停用（DatabaseBackup:Enabled=false）：已移除先前保存的 {JobKey} 工作與觸發器。", SystemJobs.DatabaseBackupJobKey);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "移除已停用的資料庫備份排程時發生錯誤。");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
