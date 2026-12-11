using Quartz;
using Scheduler.Core.Services;

namespace Scheduler.Core.Jobs;

/// <summary>
/// 系統內部每日資料庫備份工作。
/// </summary>
[DisallowConcurrentExecution]
public sealed class DatabaseBackupJob : IJob
{
    private readonly DatabaseBackupService _backupService;

    public DatabaseBackupJob(DatabaseBackupService backupService)
    {
        _backupService = backupService;
    }

    public Task Execute(IJobExecutionContext context)
    {
        return _backupService.ExecuteBackupAsync(context.CancellationToken);
    }
}
