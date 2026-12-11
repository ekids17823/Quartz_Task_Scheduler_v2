using System;
using System.Collections.Generic;

namespace Scheduler.Core.Services;

public sealed record SystemJobLastRunRecord(
    DateTime LastRunTimeUtc,
    string LastResult,
    string LastMessage);

/// <summary>
/// 保存 API 啟動後系統內部排程（清理、備份）最後一次執行結果於記憶體中，不寫入資料庫。
/// </summary>
public sealed class SystemJobStatusStore
{
    public const string NotRunYetText = "(本次啟動後尚未執行)";

    private readonly object _sync = new();
    private readonly Dictionary<string, SystemJobLastRunRecord> _records = new(StringComparer.OrdinalIgnoreCase);

    public void Record(string jobName, DateTime lastRunTimeUtc, string lastResult, string lastMessage)
    {
        if (string.IsNullOrWhiteSpace(jobName))
        {
            return;
        }

        lock (_sync)
        {
            _records[jobName] = new SystemJobLastRunRecord(
                lastRunTimeUtc.Kind == DateTimeKind.Utc ? lastRunTimeUtc : lastRunTimeUtc.ToUniversalTime(),
                lastResult ?? string.Empty,
                lastMessage ?? string.Empty);
        }
    }

    public bool TryGet(string jobName, out SystemJobLastRunRecord? record)
    {
        lock (_sync)
        {
            return _records.TryGetValue(jobName, out record);
        }
    }
}
