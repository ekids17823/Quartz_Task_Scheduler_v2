using CommunityToolkit.Mvvm.ComponentModel;
using Scheduler.Core.Models;
using System;

namespace Scheduler.Ui.ViewModels;

public enum LastResultKind
{
    NeverRun,
    Success,
    Failed,
    Missed,
    Skipped
}

public partial class JobItemViewModel : ObservableObject
{
    [ObservableProperty]
    private string _jobName = string.Empty;

    [ObservableProperty]
    private string _jobGroup = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayDescription))]
    private string? _description;

    public string? DisplayDescription => string.IsNullOrWhiteSpace(Description) ? Description : Description.Replace("\r", "").Replace("\n", " ");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NextFireTimeDisplay))]
    private DateTime? _nextFireTime;

    public string NextFireTimeDisplay => FormatNextFireTimeDisplay(NextFireTime, DateTime.Now);

    public static string FormatNextFireTimeDisplay(DateTime? nextFireTime, DateTime now)
    {
        if (!nextFireTime.HasValue)
        {
            return "無";
        }

        var target = nextFireTime.Value;
        var delta = target - now;
        string relative;
        if (delta.TotalMinutes < 1)
        {
            relative = "即將執行";
        }
        else if (delta.TotalMinutes < 60)
        {
            relative = $"{Math.Max(1, (int)Math.Floor(delta.TotalMinutes))} 分鐘後";
        }
        else if (delta.TotalHours < 24)
        {
            relative = $"{Math.Max(1, (int)Math.Floor(delta.TotalHours))} 小時後";
        }
        else
        {
            relative = $"{Math.Max(1, (int)Math.Floor(delta.TotalDays))} 天後";
        }

        return FormattableString.Invariant($"{target:yyyy/MM/dd HH:mm:ss}（{relative}）");
    }

    [ObservableProperty]
    private DateTime? _previousFireTime;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActiveState))]
    [NotifyPropertyChangedFor(nameof(IsDisabledState))]
    private string _state = string.Empty;

    public bool IsActiveState => State != "已停用";
    public bool IsDisabledState => State == "已停用";

    [ObservableProperty]
    private string? _cronExpression;

    [ObservableProperty]
    private string _triggerDescription = string.Empty;

    [ObservableProperty]
    private string? _fileName;

    [ObservableProperty]
    private string? _arguments;

    [ObservableProperty]
    private string? _workingDirectory;

    [ObservableProperty]
    private int? _maxRunTimeSeconds;

    [ObservableProperty]
    private bool _misfireActionFireAndProceed = true;

    [ObservableProperty]
    private int _misfireGraceMinutes = 10;

    [ObservableProperty]
    private int _retryCount = 0;

    [ObservableProperty]
    private int _retryDelaySeconds = 60;

    [ObservableProperty]
    private string _concurrencyRule = "Parallel";

    [ObservableProperty]
    private bool _isHidden = false;

    [ObservableProperty]
    private int? _maxOutputKB;

    [ObservableProperty]
    private string _outputEncoding = "OEM";

    [ObservableProperty]
    private string _successExitCodes = "0";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LastResultKind))]
    private string _lastRunResult = "(尚未讀取紀錄)";

    public LastResultKind LastResultKind => ClassifyLastRunResult(LastRunResult);

    public static LastResultKind ClassifyLastRunResult(string? lastRunResult)
    {
        if (string.IsNullOrWhiteSpace(lastRunResult)
            || string.Equals(lastRunResult, "(從未執行)", StringComparison.Ordinal)
            || string.Equals(lastRunResult, "(尚未讀取紀錄)", StringComparison.Ordinal))
        {
            return LastResultKind.NeverRun;
        }

        if (lastRunResult.StartsWith("成功執行", StringComparison.Ordinal))
        {
            return LastResultKind.Success;
        }

        if (lastRunResult.StartsWith("執行失敗", StringComparison.Ordinal)
            || string.Equals(lastRunResult, "已終止", StringComparison.Ordinal))
        {
            return LastResultKind.Failed;
        }

        if (string.Equals(lastRunResult, "錯過排程", StringComparison.Ordinal)
            || lastRunResult.Contains("超過補跑時間窗", StringComparison.Ordinal))
        {
            return LastResultKind.Missed;
        }

        if ((lastRunResult.StartsWith("依", StringComparison.Ordinal) && lastRunResult.Contains("略過", StringComparison.Ordinal))
            || string.Equals(lastRunResult, "已停用略過", StringComparison.Ordinal))
        {
            return LastResultKind.Skipped;
        }

        return LastResultKind.NeverRun;
    }

    [ObservableProperty]
    private string _author = string.Empty;

    [ObservableProperty]
    private DateTimeOffset? _creationDate;

    [ObservableProperty]
    private System.Collections.ObjectModel.ObservableCollection<TriggerDto> _triggers = new();

    public void UpdateFromInfo(JobInfo info)
    {
        JobName = info.JobName;
        JobGroup = info.JobGroup;
        Description = info.Description;
        State = info.State;
        FileName = info.FileName;
        Arguments = info.Arguments;
        WorkingDirectory = info.WorkingDirectory;
        MaxRunTimeSeconds = info.MaxRunTimeSeconds;
        MisfireActionFireAndProceed = info.MisfireActionFireAndProceed;
        MisfireGraceMinutes = info.MisfireGraceMinutes ?? 10;
        RetryCount = info.RetryCount ?? 0;
        RetryDelaySeconds = info.RetryDelaySeconds ?? 60;
        ConcurrencyRule = info.ConcurrencyRule;
        IsHidden = info.IsHidden;
        MaxOutputKB = info.MaxOutputKB;
        OutputEncoding = string.IsNullOrWhiteSpace(info.OutputEncoding) ? "OEM" : info.OutputEncoding;
        SuccessExitCodes = string.IsNullOrWhiteSpace(info.SuccessExitCodes) ? "0" : info.SuccessExitCodes;
        LastRunResult = info.LastRunResult ?? "(從未執行)";
        Author = info.Author ?? string.Empty;
        CreationDate = info.CreatedAtUtc?.ToLocalTime();

        // 避免每 2.5 秒無條件觸發 CollectionChanged 造成 UI 點擊中斷與重新綁定 (Flicker)
        bool isTriggersChanged = Triggers.Count != info.Triggers.Count;
        if (!isTriggersChanged)
        {
            for(int i = 0; i < Triggers.Count; i++)
            {
                if (Triggers[i].TriggerName != info.Triggers[i].TriggerName ||
                    Triggers[i].NextFireTime != info.Triggers[i].NextFireTime ||
                    Triggers[i].CronExpression != info.Triggers[i].CronExpression ||
                    Triggers[i].RepeatInterval != info.Triggers[i].RepeatInterval ||
                    Triggers[i].StartupDelaySeconds != info.Triggers[i].StartupDelaySeconds ||
                    Triggers[i].UiTabType != info.Triggers[i].UiTabType)
                {
                    isTriggersChanged = true;
                    break;
                }
            }
        }

        if (isTriggersChanged)
        {
            Triggers.Clear();
            foreach(var t in info.Triggers)
            {
                Triggers.Add(t);
            }
        }

        else
        {
            // A manual run may change only the last execution time. Preserve the bound trigger objects.
            for (int i = 0; i < Triggers.Count; i++)
                Triggers[i].PreviousFireTime = info.Triggers[i].PreviousFireTime;
        }

        var firstTrigger = info.Triggers.FirstOrDefault();
        NextFireTime = System.Linq.Enumerable.Min(System.Linq.Enumerable.Select(
            System.Linq.Enumerable.Where(Triggers, t => t.NextFireTime.HasValue),
            t => t.NextFireTime));
        PreviousFireTime = firstTrigger?.PreviousFireTime;
        CronExpression = firstTrigger?.CronExpression;

        if (Triggers.Count > 1)
        {
            TriggerDescription = "已定義多個觸發程序";
        }
        else if (Triggers.Count == 1)
        {
            TriggerDescription = Scheduler.Core.Helpers.TriggerDescriptionHelper.GetDescription(Triggers[0]);
        }
        else
        {
            TriggerDescription = "無排程 (僅手動)";
        }

        // 每 2.5 秒刷新時即便下次執行時間本身沒變，也要更新相對時間文字
        OnPropertyChanged(nameof(NextFireTimeDisplay));
    }
}
