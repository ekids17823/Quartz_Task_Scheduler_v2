using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Scheduler.Core.Models;
using Scheduler.Ui.Services;

namespace Scheduler.Ui.ViewModels;

public sealed record TimelineVisualSegment(
    double StartX,
    double EndX,
    bool IsMerged,
    int Count,
    string ToolTipText);

public sealed record TimelineBucket15m(
    int BucketIndex,
    DateTime StartUtc,
    DateTime EndUtc,
    int Count,
    double Ratio,
    string ToolTipText);

public sealed class TimelineRowViewModel
{
    public string JobGroup { get; init; } = string.Empty;
    public string JobName { get; init; } = string.Empty;
    public DateTime FirstFireTimeUtc { get; init; }
    public IReadOnlyList<UpcomingOccurrenceDto> Occurrences { get; init; } = Array.Empty<UpcomingOccurrenceDto>();
    public string CountDisplay => $"{Occurrences.Count} 次";
    public string HeaderToolTip => string.IsNullOrWhiteSpace(JobGroup) ? JobName : $"{JobName}（{JobGroup}）";
}

public partial class TimelineViewModel : ObservableObject
{
    public const string AllGroupOption = "(全部)";
    public const string Future6Hours = "未來 6 小時";
    public const string Future12Hours = "未來 12 小時";
    public const string Future24Hours = "未來 24 小時";
    public const string Future7Days = "未來 7 天";

    internal bool IsClosed { get; set; }
    private readonly SchedulerApiService _apiService;
    internal SchedulerApiService ApiService => _apiService;
    private readonly Func<string, string, Task<bool>>? _openJobAsync;
    private List<UpcomingOccurrenceDto> _rawItems = new();

    public IReadOnlyList<string> HorizonOptions { get; } = new[]
    {
        Future6Hours,
        Future12Hours,
        Future24Hours,
        Future7Days
    };

    public ObservableCollection<string> GroupOptions { get; } = new();
    public ObservableCollection<TimelineRowViewModel> Rows { get; } = new();

    [ObservableProperty]
    private string _selectedHorizon = Future24Hours;

    private long _horizonVersion;

    partial void OnSelectedHorizonChanged(string value)
    {
        _horizonVersion++;
        if (HasLoadedOnce && !IsLoading)
        {
            _ = RefreshAsync();
        }
    }

    [ObservableProperty]
    private string _selectedGroup = AllGroupOption;

    partial void OnSelectedGroupChanged(string value)
    {
        RebuildProjection();
    }

    [ObservableProperty]
    private TimelineRowViewModel? _selectedRow;

    [ObservableProperty]
    private DateTime _windowStartUtc = DateTime.UtcNow;

    [ObservableProperty]
    private DateTime _windowEndUtc = DateTime.UtcNow.AddHours(24);

    [ObservableProperty]
    private DateTime _currentUtc = DateTime.UtcNow;

    [ObservableProperty]
    private IReadOnlyList<TimelineBucket15m> _histogramBuckets = Array.Empty<TimelineBucket15m>();

    [ObservableProperty]
    private bool _isTruncated;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string _statusText = "準備載入未來排程時間軸...";

    public bool HasLoadedOnce { get; private set; }

    public TimelineViewModel(
        SchedulerApiService? apiService = null,
        IEnumerable<string>? availableGroups = null,
        Func<string, string, Task<bool>>? openJobAsync = null)
    {
        _apiService = apiService ?? new SchedulerApiService();
        _openJobAsync = openJobAsync;

        GroupOptions.Add(AllGroupOption);
        if (availableGroups != null)
        {
            foreach (var g in availableGroups
                         .Where(x => !string.IsNullOrWhiteSpace(x))
                         .Select(x => x.Trim())
                         .Distinct(StringComparer.OrdinalIgnoreCase)
                         .OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                GroupOptions.Add(g);
            }
        }
    }

    public static int ResolveHorizonHours(string? option) => option switch
    {
        Future6Hours => 6,
        Future12Hours => 12,
        Future7Days => 168,
        _ => 24
    };

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (IsLoading)
        {
            return;
        }

        IsLoading = true;
        StatusText = "讀取未來排程時間軸中...";
        try
        {
            while (!IsClosed)
            {
                long version = _horizonVersion;
                int hours = ResolveHorizonHours(SelectedHorizon);
                UpcomingScheduleResponse response;
                try
                {
                    response = await _apiService.GetUpcomingScheduleAsync(hours);
                    if (IsClosed) return;
                }
                catch (Exception) when (version != _horizonVersion)
                {
                    continue;
                }

                if (version != _horizonVersion) continue;
                ApplyResponse(response);
                HasLoadedOnce = true;
                break;
            }
        }
        catch (Exception ex)
        {
            if (IsClosed) return;
            StatusText = $"載入失敗：{ex.Message}";
        }
        finally
        {
            IsLoading = false;
        }
    }

    public void UpdateCurrentTime()
    {
        CurrentUtc = DateTime.UtcNow;
    }

    public void ApplyResponse(UpcomingScheduleResponse response)
    {
        _rawItems = response.Items ?? new List<UpcomingOccurrenceDto>();
        WindowStartUtc = response.FromUtc;
        WindowEndUtc = response.ToUtc > response.FromUtc
            ? response.ToUtc
            : response.FromUtc.AddHours(ResolveHorizonHours(SelectedHorizon));
        CurrentUtc = DateTime.UtcNow;
        IsTruncated = response.Truncated;

        // 同步補充回應中出現但未在預先群組清單中的群組
        foreach (var g in _rawItems
                     .Select(i => i.JobGroup)
                     .Where(g => !string.IsNullOrWhiteSpace(g))
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!GroupOptions.Contains(g, StringComparer.OrdinalIgnoreCase))
            {
                GroupOptions.Add(g);
            }
        }

        RebuildProjection();
    }

    internal event Action? RowsChanging;
    internal event Action? RowsChanged;

    private void RebuildProjection()
    {
        var filterGroup = string.Equals(SelectedGroup, AllGroupOption, StringComparison.Ordinal)
            ? null
            : SelectedGroup;

        var filtered = _rawItems
            .Where(item => filterGroup == null || MatchesGroup(item.JobGroup, filterGroup))
            .OrderBy(item => item.FireTimeUtc)
            .ToList();

        var groupedRows = filtered
            .GroupBy(item => (item.JobGroup, item.JobName))
            .Select(g =>
            {
                var ordered = g.OrderBy(x => x.FireTimeUtc).ToList();
                return new TimelineRowViewModel
                {
                    JobGroup = g.Key.JobGroup,
                    JobName = g.Key.JobName,
                    FirstFireTimeUtc = ordered[0].FireTimeUtc,
                    Occurrences = ordered
                };
            })
            .OrderBy(r => r.FirstFireTimeUtc)
            .ThenBy(r => r.JobGroup, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.JobName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        RowsChanging?.Invoke();
        Rows.Clear();
        foreach (var row in groupedRows)
        {
            Rows.Add(row);
        }

        RowsChanged?.Invoke();
        HistogramBuckets = BuildBuckets15m(filtered, WindowStartUtc, WindowEndUtc);

        string truncatedSuffix = IsTruncated ? "（已達上限截斷）" : string.Empty;
        StatusText = $"排程：{Rows.Count} 個，預計觸發：{filtered.Count} 次{truncatedSuffix}";
    }

    public async Task OpenSelectedRowJobAsync()
    {
        if (SelectedRow == null || _openJobAsync == null)
        {
            return;
        }

        bool opened = await _openJobAsync(SelectedRow.JobGroup, SelectedRow.JobName);
        if (!opened)
        {
            StatusText = $"找不到排程：{SelectedRow.JobGroup}.{SelectedRow.JobName}";
        }
    }

    public static List<TimelineVisualSegment> BuildVisualSegments(
        IReadOnlyList<UpcomingOccurrenceDto> occurrences,
        DateTime windowStartUtc,
        DateTime windowEndUtc,
        double trackWidth,
        double mergeThresholdPx = 4.0)
    {
        var segments = new List<TimelineVisualSegment>();
        if (occurrences == null || occurrences.Count == 0 || trackWidth <= 0 || windowEndUtc <= windowStartUtc)
        {
            return segments;
        }

        double totalTicks = (windowEndUtc - windowStartUtc).Ticks;
        var sorted = occurrences.OrderBy(o => o.FireTimeUtc).ToList();

        int clusterStartIndex = 0;
        double clusterStartX = ToCanvasX(sorted[0].FireTimeUtc, windowStartUtc, totalTicks, trackWidth);
        double clusterLastX = clusterStartX;

        for (int i = 1; i < sorted.Count; i++)
        {
            double x = ToCanvasX(sorted[i].FireTimeUtc, windowStartUtc, totalTicks, trackWidth);
            if (x - clusterLastX < mergeThresholdPx)
            {
                clusterLastX = x;
                continue;
            }

            segments.Add(CreateSegment(sorted, clusterStartIndex, i - 1, clusterStartX, clusterLastX));
            clusterStartIndex = i;
            clusterStartX = x;
            clusterLastX = x;
        }

        segments.Add(CreateSegment(sorted, clusterStartIndex, sorted.Count - 1, clusterStartX, clusterLastX));
        return segments;
    }

    public static List<TimelineBucket15m> BuildBuckets15m(
        IReadOnlyList<UpcomingOccurrenceDto> items,
        DateTime windowStartUtc,
        DateTime windowEndUtc)
    {
        if (windowEndUtc <= windowStartUtc)
        {
            return new List<TimelineBucket15m>();
        }

        const int bucketMinutes = 15;
        long bucketTicks = TimeSpan.FromMinutes(bucketMinutes).Ticks;
        long totalTicks = (windowEndUtc - windowStartUtc).Ticks;
        int bucketCount = Math.Max(1, (int)Math.Ceiling(totalTicks / (double)bucketTicks));

        var bucketsData = new List<UpcomingOccurrenceDto>[bucketCount];
        foreach (var item in items)
        {
            if (item.FireTimeUtc < windowStartUtc || item.FireTimeUtc > windowEndUtc)
            {
                continue;
            }

            int idx = (int)((item.FireTimeUtc - windowStartUtc).Ticks / bucketTicks);
            if (idx >= bucketCount) idx = bucketCount - 1;
            if (idx < 0) idx = 0;

            bucketsData[idx] ??= new List<UpcomingOccurrenceDto>();
            bucketsData[idx].Add(item);
        }

        int maxCount = 0;
        for (int i = 0; i < bucketCount; i++)
        {
            if (bucketsData[i] != null && bucketsData[i].Count > maxCount)
            {
                maxCount = bucketsData[i].Count;
            }
        }

        var result = new List<TimelineBucket15m>(bucketCount);
        for (int i = 0; i < bucketCount; i++)
        {
            var bStart = windowStartUtc.AddMinutes(i * bucketMinutes);
            var bEnd = i == bucketCount - 1 ? windowEndUtc : windowStartUtc.AddMinutes((i + 1) * bucketMinutes);
            var list = bucketsData[i];
            int count = list?.Count ?? 0;
            double ratio = maxCount > 0 ? count / (double)maxCount : 0;

            string tooltip;
            if (count == 0)
            {
                tooltip = $"{bStart.ToLocalTime():MM/dd HH:mm} ～ {bEnd.ToLocalTime():HH:mm}：0 次";
            }
            else
            {
                var sb = new StringBuilder();
                sb.AppendLine($"{bStart.ToLocalTime():MM/dd HH:mm} ～ {bEnd.ToLocalTime():HH:mm}：共 {count} 次");
                var distinctJobs = list!
                    .GroupBy(x => string.IsNullOrWhiteSpace(x.JobGroup) ? x.JobName : $"{x.JobGroup}.{x.JobName}")
                    .ToList();
                foreach (var g in distinctJobs.Take(12))
                {
                    sb.AppendLine($"• {g.Key} ({g.Count()})");
                }
                if (distinctJobs.Count > 12)
                {
                    sb.Append($"…等共 {distinctJobs.Count} 個排程");
                }
                tooltip = sb.ToString().TrimEnd();
            }

            result.Add(new TimelineBucket15m(i, bStart, bEnd, count, ratio, tooltip));
        }

        return result;
    }

    internal static string PointTip(UpcomingOccurrenceDto first)
    {
        var localText = first.FireTimeUtc.ToLocalTime().ToString("MM/dd HH:mm:ss");
        return string.IsNullOrWhiteSpace(first.TriggerDescription)
            ? $"{first.JobName} {localText}"
            : $"{first.JobName} {localText}（{first.TriggerDescription}）";
    }

    private static TimelineVisualSegment CreateSegment(
        List<UpcomingOccurrenceDto> sorted,
        int startIndex,
        int endIndex,
        double startX,
        double endX)
    {
        int count = endIndex - startIndex + 1;
        var first = sorted[startIndex];
        if (count == 1)
        {
            var tip = PointTip(first);
            return new TimelineVisualSegment(startX, endX, IsMerged: false, 1, tip);
        }

        var last = sorted[endIndex];
        var firstText = first.FireTimeUtc.ToLocalTime().ToString("MM/dd HH:mm:ss");
        var lastText = last.FireTimeUtc.ToLocalTime().ToString("MM/dd HH:mm:ss");
        return new TimelineVisualSegment(
            startX,
            endX,
            IsMerged: true,
            count,
            $"{first.JobName} 共 {count} 次（{firstText} ～ {lastText}）");
    }

    internal static double ToCanvasX(DateTime utc, DateTime windowStartUtc, double totalTicks, double width)
    {
        double ratio = Math.Clamp((utc - windowStartUtc).Ticks / totalTicks, 0.0, 1.0);
        return ratio * width;
    }

    private static bool MatchesGroup(string candidate, string filterGroup)
    {
        var normCand = GroupTreeBuilder.NormalizeGroupPath(candidate);
        var normFilter = GroupTreeBuilder.NormalizeGroupPath(filterGroup);
        return string.Equals(normCand, normFilter, StringComparison.OrdinalIgnoreCase)
            || normCand.StartsWith(normFilter + "\\", StringComparison.OrdinalIgnoreCase);
    }
}
