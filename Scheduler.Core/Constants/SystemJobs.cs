using Quartz;

namespace Scheduler.Core.Constants;

/// <summary>
/// 集中管理系統內部排程識別與群組保留規則。
/// </summary>
public static class SystemJobs
{
    public const string SystemGroup = "System";
    public const string SystemRetryTriggerGroup = "SystemRetry";
    public const string SystemStartupTriggerGroup = "SystemStartup";

    public const string LogCleanupJobName = "System_LogCleanup";
    public const string LogCleanupTriggerName = "System_LogCleanup_Trigger";

    public const string DatabaseBackupJobName = "System_DatabaseBackup";
    public const string DatabaseBackupTriggerName = "System_DatabaseBackup_Trigger";

    public static readonly JobKey LogCleanupJobKey = new(LogCleanupJobName, SystemGroup);
    public static readonly JobKey DatabaseBackupJobKey = new(DatabaseBackupJobName, SystemGroup);

    /// <summary>
    /// 判斷指定 JobKey 是否屬於系統保留群組。
    /// </summary>
    public static bool IsSystemJob(JobKey? jobKey) =>
        jobKey != null && IsSystemGroup(jobKey.Group);

    /// <summary>
    /// 判斷群組名稱是否為系統保留名稱（不分大小寫）。
    /// </summary>
    public static bool IsSystemGroup(string? group) =>
        !string.IsNullOrWhiteSpace(group) &&
        string.Equals(group.Trim(), SystemGroup, StringComparison.OrdinalIgnoreCase);
}
