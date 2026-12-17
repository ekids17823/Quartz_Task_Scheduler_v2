using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Scheduler.Core.Helpers;
using Scheduler.Core.Models;
using Scheduler.Ui.Services;

namespace Scheduler.Ui.ViewModels;

public partial class EditTriggerViewModel : ObservableObject
{
    private readonly TriggerDto _original;
    private readonly string? _initialEditorCron;
    private readonly DateTime? _initialCronDate;
    private int _previewVersion;
    private readonly string? _initialBoundaryTime;
    public bool IsCustomCron { get; }
    public bool CanEditRule => !IsCustomCron;
    public string RuleSummary => IsCustomCron ? _original.HumanDescription : string.Empty;

    internal void InvalidatePreview()
    {
        _previewVersion++;
        if (PreviewTimes.Count > 0) PreviewTimes.Clear();
    }
    private readonly SchedulerApiService _apiService;
    private readonly UiSettingsStore _settingsStore;
    private bool _suppressAdvancedPrefSave;

    [ObservableProperty]
    private bool _showAdvancedSettings;

    partial void OnShowAdvancedSettingsChanged(bool value)
    {
        if (!_suppressAdvancedPrefSave)
        {
            _settingsStore.Update(data => data.ShowTriggerAdvancedSettings = value);
        }
    }

    public ObservableCollection<string> PreviewTimes { get; } = new();

    [ObservableProperty]
    private DateTime? _startAtDate = DateTime.Today;

    private string _startAtTimeString = DateTime.Now.ToString("HH:mm:ss");
    public string StartAtTimeString
    {
        get => _startAtTimeString;
        set
        {
            if (TimeSpan.TryParse(value, out var time))
            {
                SetProperty(ref _startAtTimeString, time.ToString(@"hh\:mm\:ss"));
            }
            else
            {
                OnPropertyChanged(nameof(StartAtTimeString));
            }
        }
    }

    [ObservableProperty]
    private DateTime? _endAtDate;

    private string _endAtTimeString = "23:59:59";
    public string EndAtTimeString
    {
        get => _endAtTimeString;
        set
        {
            if (TimeSpan.TryParse(value, out var time))
            {
                SetProperty(ref _endAtTimeString, time.ToString(@"hh\:mm\:ss"));
            }
            else
            {
                OnPropertyChanged(nameof(EndAtTimeString));
            }
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    private bool _hasEndDate;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    private bool _isStartTimeValid = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    private bool _isEndTimeValid = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    [NotifyPropertyChangedFor(nameof(HasInlineValidationError))]
    private string _inlineValidationMessage = string.Empty;

    public bool HasInlineValidationError => !string.IsNullOrEmpty(InlineValidationMessage);

    public bool CanSave => IsStartTimeValid && (!HasEndDate || IsEndTimeValid) && string.IsNullOrEmpty(InlineValidationMessage);

    partial void OnHasEndDateChanged(bool value)
    {
        if (value && !EndAtDate.HasValue)
        {
            EndAtDate = StartAtDate ?? DateTime.Today;
        }
    }

    [ObservableProperty]
    private bool _isRepeating;

    [ObservableProperty]
    private int _repeatInterval = 1;
    
    [ObservableProperty]
    private int _repeatIntervalUnitIndex = 0; // 0=分鐘, 1=小時

    [ObservableProperty]
    private bool _hasRepeatDuration;

    [ObservableProperty]
    private int _repeatDuration = 1;

    [ObservableProperty]
    private int _repeatDurationUnitIndex = 1; // 0=分鐘, 1=小時, 2=天

    [ObservableProperty]
    private string _cronExpression = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotInterval))]
    [NotifyPropertyChangedFor(nameof(CanUseAdvancedSettingsPanel))]
    [NotifyPropertyChangedFor(nameof(CanUseAdvancedRepeat))]
    [NotifyPropertyChangedFor(nameof(AdvancedRepeatDisabledReason))]
    [NotifyPropertyChangedFor(nameof(HasAdvancedRepeatDisabledReason))]
    private bool _isOneTime = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotInterval))]
    [NotifyPropertyChangedFor(nameof(CanUseAdvancedSettingsPanel))]
    [NotifyPropertyChangedFor(nameof(CanUseAdvancedRepeat))]
    [NotifyPropertyChangedFor(nameof(AdvancedRepeatDisabledReason))]
    [NotifyPropertyChangedFor(nameof(HasAdvancedRepeatDisabledReason))]
    private bool _isInterval;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotOnStartup))]
    [NotifyPropertyChangedFor(nameof(CanUseAdvancedSettingsPanel))]
    [NotifyPropertyChangedFor(nameof(CanUseAdvancedRepeat))]
    [NotifyPropertyChangedFor(nameof(AdvancedRepeatDisabledReason))]
    [NotifyPropertyChangedFor(nameof(HasAdvancedRepeatDisabledReason))]
    private bool _isOnStartup;

    [ObservableProperty]
    private int _startupDelaySeconds = 30;

    public bool IsNotInterval => !IsInterval;
    public bool IsNotOnStartup => !IsOnStartup;
    public bool CanUseAdvancedSettingsPanel => CanEditRule && !IsInterval && !IsOnStartup;
    public bool CanUseAdvancedRepeat => CanEditRule && !IsInterval && !IsOnStartup && !IsMonthly && !(IsDaily && DailyInterval > 1);

    /// <summary>
    /// #09：進階重複因排程類型不適用時顯示的原因說明。
    /// </summary>
    public string AdvancedRepeatDisabledReason => !CanEditRule
        ? string.Empty
        : IsInterval
            ? "「定期循環」已有專屬間隔設定，不重複套用進階重複。"
            : IsOnStartup
                ? "「API 啟動時」僅於啟動時觸發一次，不適用進階重複。"
                : IsMonthly
                    ? "「每月」排程目前不支援搭配進階重複。"
                    : (IsDaily && DailyInterval > 1)
                        ? "「每天（間隔大於 1 天）」排程目前不支援搭配進階重複。"
                        : string.Empty;

    public bool HasAdvancedRepeatDisabledReason => !string.IsNullOrEmpty(AdvancedRepeatDisabledReason);

    [ObservableProperty]
    private int _intervalValue = 5;

    [ObservableProperty]
    private int _intervalUnitIndex = 0; // 0=分鐘, 1=小時, 2=天

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUseAdvancedRepeat))]
    [NotifyPropertyChangedFor(nameof(AdvancedRepeatDisabledReason))]
    [NotifyPropertyChangedFor(nameof(HasAdvancedRepeatDisabledReason))]
    private bool _isDaily;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AdvancedRepeatDisabledReason))]
    [NotifyPropertyChangedFor(nameof(HasAdvancedRepeatDisabledReason))]
    private bool _isWeekly;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUseAdvancedRepeat))]
    [NotifyPropertyChangedFor(nameof(AdvancedRepeatDisabledReason))]
    [NotifyPropertyChangedFor(nameof(HasAdvancedRepeatDisabledReason))]
    private bool _isMonthly;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUseAdvancedRepeat))]
    [NotifyPropertyChangedFor(nameof(AdvancedRepeatDisabledReason))]
    [NotifyPropertyChangedFor(nameof(HasAdvancedRepeatDisabledReason))]
    private int _dailyInterval = 1;

    partial void OnIsIntervalChanged(bool value) => ClearAdvancedRepeatIfUnsupported();
    partial void OnIsOnStartupChanged(bool value)
    {
        if (value)
        {
            HasEndDate = false;
        }
        ClearAdvancedRepeatIfUnsupported();
    }
    partial void OnIsDailyChanged(bool value) => ClearAdvancedRepeatIfUnsupported();
    partial void OnIsMonthlyChanged(bool value) => ClearAdvancedRepeatIfUnsupported();
    partial void OnDailyIntervalChanged(int value) => ClearAdvancedRepeatIfUnsupported();

    private void ClearAdvancedRepeatIfUnsupported()
    {
        if (!CanUseAdvancedRepeat)
        {
            IsRepeating = false;
            HasRepeatDuration = false;
        }
    }
    [ObservableProperty]
    private int _weeklyInterval = 1;
    
    [ObservableProperty] private bool _weekSun;
    [ObservableProperty] private bool _weekMon;
    [ObservableProperty] private bool _weekTue;
    [ObservableProperty] private bool _weekWed;
    [ObservableProperty] private bool _weekThu;
    [ObservableProperty] private bool _weekFri;
    [ObservableProperty] private bool _weekSat;

    [ObservableProperty] private bool _monthJan = true;
    [ObservableProperty] private bool _monthFeb = true;
    [ObservableProperty] private bool _monthMar = true;
    [ObservableProperty] private bool _monthApr = true;
    [ObservableProperty] private bool _monthMay = true;
    [ObservableProperty] private bool _monthJun = true;
    [ObservableProperty] private bool _monthJul = true;
    [ObservableProperty] private bool _monthAug = true;
    [ObservableProperty] private bool _monthSep = true;
    [ObservableProperty] private bool _monthOct = true;
    [ObservableProperty] private bool _monthNov = true;
    [ObservableProperty] private bool _monthDec = true;

    [ObservableProperty] private bool _isMonthlyModeDays = true;
    [ObservableProperty] private string _monthlyDaysText = "1";
    
    [ObservableProperty] private bool _isMonthlyModeOn = false;
    [ObservableProperty] private int _monthlyOnSeqIndex = 0;
    [ObservableProperty] private int _monthlyOnDowIndex = 1;
    [ObservableProperty] private bool _isAllMonthsSelected = true;
    
    private bool _suppressMonthUpdates;

    [RelayCommand]
    private void ToggleAllMonths()
    {
        _suppressMonthUpdates = true;
        foreach (var m in MonthsList) m.IsSelected = IsAllMonthsSelected;
        _suppressMonthUpdates = false;
        UpdateMonthsSummary();
    }

    public System.Collections.ObjectModel.ObservableCollection<MonthDayItem> MonthsList { get; } = new();
    [ObservableProperty] private string _monthsSummary = "所有月份";

    private void UpdateMonthsSummary()
    {
        if (_suppressMonthUpdates) return;
        var sel = System.Linq.Enumerable.ToList(System.Linq.Enumerable.Where(MonthsList, x => x.IsSelected));
        
        _suppressMonthUpdates = true;
        IsAllMonthsSelected = sel.Count == 12;
        _suppressMonthUpdates = false;
        if (sel.Count == 12) MonthsSummary = "所有月份";
        else if (sel.Count == 0) MonthsSummary = "未選擇";
        else MonthsSummary = string.Join(",", System.Linq.Enumerable.Select(sel, x => x.Display));
        
        MonthJan = MonthsList[0].IsSelected;
        MonthFeb = MonthsList[1].IsSelected;
        MonthMar = MonthsList[2].IsSelected;
        MonthApr = MonthsList[3].IsSelected;
        MonthMay = MonthsList[4].IsSelected;
        MonthJun = MonthsList[5].IsSelected;
        MonthJul = MonthsList[6].IsSelected;
        MonthAug = MonthsList[7].IsSelected;
        MonthSep = MonthsList[8].IsSelected;
        MonthOct = MonthsList[9].IsSelected;
        MonthNov = MonthsList[10].IsSelected;
        MonthDec = MonthsList[11].IsSelected;
        RefreshValidationState();
    }

    public System.Collections.ObjectModel.ObservableCollection<MonthDayItem> MonthDaysList { get; } = new();
    [ObservableProperty] private string _monthDaysSummary = "1";

    private void UpdateMonthDaysSummary()
    {
        var sel = System.Linq.Enumerable.ToList(System.Linq.Enumerable.Where(MonthDaysList, x => x.IsSelected));
        MonthDaysSummary = sel.Count == 0 ? "未選擇" : string.Join(",", System.Linq.Enumerable.Select(sel, x => x.Display));
        MonthlyDaysText = sel.Count == 0 ? string.Empty : string.Join(",", System.Linq.Enumerable.Select(sel, x => x.Value));
        RefreshValidationState();
    }

    public SchedulerApiService ApiService => _apiService;

    public EditTriggerViewModel(TriggerDto? existing = null, SchedulerApiService? apiService = null)
        : this(existing, apiService, null)
    {
    }

    internal EditTriggerViewModel(TriggerDto? existing, SchedulerApiService? apiService, UiSettingsStore? settingsStore)
    {
        _apiService = apiService ?? new SchedulerApiService();
        _settingsStore = settingsStore ?? UiSettingsStore.Default;
        SetShowAdvancedSettingsSilent(_settingsStore.Load().ShowTriggerAdvancedSettings);
        string[] mNames = {"一月","二月","三月","四月","五月","六月","七月","八月","九月","十月","十一月","十二月"};
        for (int i=0; i<12; i++) MonthsList.Add(new MonthDayItem(mNames[i], (i+1).ToString(), UpdateMonthsSummary));
        foreach(var m in MonthsList) m.IsSelected = true;

        for (int i = 1; i <= 31; i++) MonthDaysList.Add(new MonthDayItem(i.ToString(), i.ToString(), UpdateMonthDaysSummary));
        MonthDaysList.Add(new MonthDayItem("最後", "L", UpdateMonthDaysSummary));
        MonthDaysList[0].IsSelected = true;

        _original = existing ?? new TriggerDto();
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(InlineValidationMessage)
                or nameof(HasInlineValidationError)
                or nameof(AdvancedRepeatDisabledReason)
                or nameof(HasAdvancedRepeatDisabledReason)
                or nameof(CanSave))
            {
                return;
            }

            if (e.PropertyName != nameof(ShowAdvancedSettings)) InvalidatePreview();
            RefreshValidationState();
        };
        
        if (existing != null)
        {
            if (Scheduler.Core.Helpers.TriggerValidationHelper.IsOnStartup(existing))
            {
                IsOnStartup = true;
                IsOneTime = false;
                StartupDelaySeconds = existing.StartupDelaySeconds ?? 30;
                RefreshValidationState();
                return;
            }

            if (existing.StartAt.HasValue)
            {
                StartAtDate = existing.StartAt.Value.LocalDateTime.Date;
                StartAtTimeString = existing.StartAt.Value.LocalDateTime.ToString("HH:mm:ss");
            }
            if (existing.EndAt.HasValue)
            {
                HasEndDate = true;
                EndAtDate = existing.EndAt.Value.LocalDateTime.Date;
                EndAtTimeString = existing.EndAt.Value.LocalDateTime.ToString("HH:mm:ss");
            }
            if (existing.WeeklyInterval.HasValue && existing.WeeklyInterval.Value > 1)
            {
                WeeklyInterval = existing.WeeklyInterval.Value;
            }
            if (existing.DailyInterval.HasValue && existing.DailyInterval.Value > 1)
            {
                DailyInterval = existing.DailyInterval.Value;
            }
            int repVal = existing.RepeatInterval ?? existing.RepeatIntervalMinutes ?? 0;
            if (repVal > 0)
            {
                IsRepeating = true;
                RepeatInterval = Math.Max(1, repVal);
                RepeatIntervalUnitIndex = existing.RepeatIntervalUnit == "Hour" ? 1 : 0;
            }
            if (existing.RepeatDuration.HasValue && existing.RepeatDuration.Value > 0)
            {
                HasRepeatDuration = true;
                RepeatDuration = Math.Max(1, existing.RepeatDuration.Value);
                if (existing.RepeatDurationUnit is null or "" or "Minute") RepeatDurationUnitIndex = 0;
                else if (existing.RepeatDurationUnit == "Hour") RepeatDurationUnitIndex = 1;
                else RepeatDurationUnitIndex = 2;
            }
            
            CronExpression = existing.CronExpression ?? string.Empty;
            // 進階重複只列分鐘及小時，定期循環另有天。其餘單位保留原規則。
            IsCustomCron = !CanRepresent(CronExpression)
                || (repVal > 0 && existing.RepeatIntervalUnit == "Second")
                || (repVal > 0 && existing.RepeatIntervalUnit == "Day"
                    && (existing.UiTabType == "OneTime" || (existing.UiTabType != "Interval" && HasRepeatDuration)));
            if (IsCustomCron)
            {
                IsOneTime = false;
                _initialBoundaryTime = StartAtTimeString;
            }
            else ParseCron(CronExpression, existing.UiTabType, existing.RepeatIntervalUnit);
            // 舊版每日 1/N 仍由 DailyInterval 接手，儲存時轉為標準每日 Cron。
            if (IsCustomCron || !string.IsNullOrWhiteSpace(CronExpression)) _initialCronDate = StartAtDate;
            if (IsWeekly || IsMonthly || (IsDaily && DailyInterval == 1))
                _initialEditorCron = GenerateCron();

            if (HasNonDefaultAdvancedSettings())
            {
                SetShowAdvancedSettingsSilent(true);
            }
        }

        RefreshValidationState();
    }

    internal void RefreshValidationState()
    {
        InlineValidationMessage = ValidateInput(out _) ?? string.Empty;
        OnPropertyChanged(nameof(CanSave));
    }

    internal void RevealAdvancedSettings() => SetShowAdvancedSettingsSilent(true);

    private void SetShowAdvancedSettingsSilent(bool value)
    {
        _suppressAdvancedPrefSave = true;
        try
        {
            ShowAdvancedSettings = value;
        }
        finally
        {
            _suppressAdvancedPrefSave = false;
        }
    }

    public bool HasNonDefaultAdvancedSettings()
    {
        return HasEndDate || IsRepeating || HasRepeatDuration;
    }

    private static bool CanRepresent(string cron)
    {
        if (string.IsNullOrWhiteSpace(cron)) return true;
        var fields = cron.ToUpperInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length != 6 || !fields.Take(3).All(s => int.TryParse(s, out _))) return false;
        var dom = fields[3];
        var months = fields[4];
        var dow = fields[5];
        if (dow is "*" or "?")
        {
            if (dom is "*" or "?" || dom.StartsWith("1/")) return months == "*";
            if (dom != "L" && !dom.Split(',').All(s => int.TryParse(s, out int day) && day is >= 1 and <= 31 && day.ToString() == s))
                return false;
        }
        else if (dom != "?") return false;
        else if (dow.EndsWith('L') || dow.Contains('#'))
        {
            var suffix = dow.EndsWith('L') ? 1 : 2;
            if (dow.Length <= suffix || (suffix == 2 && (dow[^2] != '#' || dow[^1] is < '1' or > '4'))) return false;
            var token = dow[..^suffix];
            if (token.Contains(',') || token.Contains('-') || CronDays.Parse(token).Length != 1) return false;
        }
        else return months == "*" && CronDays.Parse(dow).Length > 0;

        return months == "*" || months.Split(',').All(m => m is "JAN" or "FEB" or "MAR" or "APR" or "MAY" or "JUN"
            or "JUL" or "AUG" or "SEP" or "OCT" or "NOV" or "DEC" ||
            (int.TryParse(m, out int n) && n is >= 1 and <= 12 && n.ToString() == m));
    }

    private void ParseCron(string cron, string? uiTabType = null, string? repeatIntervalUnit = null)
    {
        if (string.IsNullOrWhiteSpace(cron))
        {
            int intervalUnitIdx = repeatIntervalUnit switch
            {
                "Hour" => 1,
                "Day" => 2,
                _ => 0
            };
            if (IsRepeating)
            {
                if (uiTabType == "OneTime")
                {
                    IsOneTime = true;
                    IsInterval = false;
                }
                else if (uiTabType == "Interval")
                {
                    IsInterval = true;
                    IsOneTime = false;
                    IntervalValue = RepeatInterval;
                    IntervalUnitIndex = intervalUnitIdx;
                    IsRepeating = false;
                }
                else
                {
                    if (HasRepeatDuration)
                    {
                        IsOneTime = true;
                        IsInterval = false;
                    }
                    else
                    {
                        IsInterval = true;
                        IsOneTime = false;
                        IntervalValue = RepeatInterval;
                        IntervalUnitIndex = intervalUnitIdx;
                        IsRepeating = false;
                    }
                }
            }
            else
            {
                IsOneTime = true;
                IsInterval = false;
            }
            return;
        }

        IsOneTime = false;
        var parts = cron.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 6)
        {
            if (int.TryParse(parts[0], out int second) && second is >= 0 and < 60 &&
                int.TryParse(parts[1], out int minute) && minute is >= 0 and < 60 &&
                int.TryParse(parts[2], out int hour) && hour is >= 0 and < 24)
                StartAtTimeString = $"{hour:D2}:{minute:D2}:{second:D2}";

            var dom = parts[3];
            var mon = parts[4].ToUpperInvariant();
            var dow = parts[5].ToUpperInvariant();

            if (mon != "*" && mon != "?")
            {
                var dict = new System.Collections.Generic.HashSet<string>(mon.Split(','));
                MonthsList[0].IsSelected = dict.Contains("1") || dict.Contains("JAN");
                MonthsList[1].IsSelected = dict.Contains("2") || dict.Contains("FEB");
                MonthsList[2].IsSelected = dict.Contains("3") || dict.Contains("MAR");
                MonthsList[3].IsSelected = dict.Contains("4") || dict.Contains("APR");
                MonthsList[4].IsSelected = dict.Contains("5") || dict.Contains("MAY");
                MonthsList[5].IsSelected = dict.Contains("6") || dict.Contains("JUN");
                MonthsList[6].IsSelected = dict.Contains("7") || dict.Contains("JUL");
                MonthsList[7].IsSelected = dict.Contains("8") || dict.Contains("AUG");
                MonthsList[8].IsSelected = dict.Contains("9") || dict.Contains("SEP");
                MonthsList[9].IsSelected = dict.Contains("10") || dict.Contains("OCT");
                MonthsList[10].IsSelected = dict.Contains("11") || dict.Contains("NOV");
                MonthsList[11].IsSelected = dict.Contains("12") || dict.Contains("DEC");
            }

            if (dom.StartsWith("1/"))
            {
                IsDaily = true;
                if (int.TryParse(dom.Substring(2), out int d)) DailyInterval = d;
            }
            else if ((dom == "*" || dom == "?") && (dow == "*" || dow == "?") && (mon == "*" || mon == "?"))
            {
                IsDaily = true;
                if (DailyInterval < 1) DailyInterval = 1;
            }
            else if (dow != "*" && dow != "?" && !dow.Contains("#") && !dow.EndsWith("L"))
            {
                IsWeekly = true;
                var days = CronDays.Parse(dow);
                WeekSun = days.Contains(DayOfWeek.Sunday);
                WeekMon = days.Contains(DayOfWeek.Monday);
                WeekTue = days.Contains(DayOfWeek.Tuesday);
                WeekWed = days.Contains(DayOfWeek.Wednesday);
                WeekThu = days.Contains(DayOfWeek.Thursday);
                WeekFri = days.Contains(DayOfWeek.Friday);
                WeekSat = days.Contains(DayOfWeek.Saturday);
            }
            else if (dow != "*" && dow != "?" && (dow.Contains("#") || dow.EndsWith("L")))
            {
                IsMonthly = true;
                IsMonthlyModeDays = false;
                IsMonthlyModeOn = true;
                var day = CronDays.Parse(dow.Split('#')[0].TrimEnd('L'));
                MonthlyOnDowIndex = (int)day.FirstOrDefault();

                if (dow.EndsWith("L")) MonthlyOnSeqIndex = 4;
                else if (dow.EndsWith("#1")) MonthlyOnSeqIndex = 0;
                else if (dow.EndsWith("#2")) MonthlyOnSeqIndex = 1;
                else if (dow.EndsWith("#3")) MonthlyOnSeqIndex = 2;
                else if (dow.EndsWith("#4")) MonthlyOnSeqIndex = 3;
            }
            else if (dom != "*" && dom != "?")
            {
                IsMonthly = true;
                IsMonthlyModeOn = false;
                IsMonthlyModeDays = true;
                MonthlyDaysText = dom;
                var days = new System.Collections.Generic.HashSet<string>(dom.Split(','));
                foreach(var md in MonthDaysList) md.IsSelected = days.Contains(md.Value);
            }
            else
            {
                IsDaily = true;
                DailyInterval = 1;
            }
        }
    }
    
    private string GenerateCron()
    {
        if (IsOneTime) return string.Empty;

        int hour = 0; int min = 0; int sec = 0;
        if (TimeSpan.TryParse(StartAtTimeString, out var time))
        {
            hour = time.Hours; min = time.Minutes; sec = time.Seconds;
        }

        if (IsDaily)
        {
            return $"{sec} {min} {hour} * * ?";
        }
        if (IsWeekly)
        {
            var days = new System.Collections.Generic.List<string>();
            if (WeekSun) days.Add("SUN");
            if (WeekMon) days.Add("MON");
            if (WeekTue) days.Add("TUE");
            if (WeekWed) days.Add("WED");
            if (WeekThu) days.Add("THU");
            if (WeekFri) days.Add("FRI");
            if (WeekSat) days.Add("SAT");
            if (days.Count == 0) return string.Empty;
            return $"{sec} {min} {hour} ? * {string.Join(",", days)}";
        }
        if (IsMonthly)
        {
            var mList = new System.Collections.Generic.List<string>();
            if (MonthJan) mList.Add("1");
            if (MonthFeb) mList.Add("2");
            if (MonthMar) mList.Add("3");
            if (MonthApr) mList.Add("4");
            if (MonthMay) mList.Add("5");
            if (MonthJun) mList.Add("6");
            if (MonthJul) mList.Add("7");
            if (MonthAug) mList.Add("8");
            if (MonthSep) mList.Add("9");
            if (MonthOct) mList.Add("10");
            if (MonthNov) mList.Add("11");
            if (MonthDec) mList.Add("12");
            
            string mStr = mList.Count == 0 || mList.Count == 12 ? "*" : string.Join(",", mList);

            if (IsMonthlyModeDays)
            {
                string dStr = string.IsNullOrWhiteSpace(MonthlyDaysText) ? "1" : MonthlyDaysText.Trim();
                if (dStr.Equals("最後一天", StringComparison.OrdinalIgnoreCase) || dStr.Equals("L", StringComparison.OrdinalIgnoreCase)) dStr = "L";
                return $"{sec} {min} {hour} {dStr} {mStr} ?";
            }
            else
            {
                string[] seqs = { "#1", "#2", "#3", "#4", "L" };
                string[] dows = { "SUN", "MON", "TUE", "WED", "THU", "FRI", "SAT" };
                string dow = dows[MonthlyOnDowIndex] + seqs[MonthlyOnSeqIndex];
                return $"{sec} {min} {hour} ? {mStr} {dow}";
            }
        }
        return string.Empty;
    }

    public TriggerDto ToDto()
    {
        if (IsOnStartup)
        {
            return new TriggerDto
            {
                TriggerName = _original.TriggerName,
                TriggerGroup = _original.TriggerGroup,
                Description = _original.Description,
                StartupDelaySeconds = StartupDelaySeconds,
                State = _original.State,
                UiTabType = "OnStartup"
            };
        }

        DateTimeOffset? start = null;
        if (StartAtDate.HasValue && TimeSpan.TryParse(StartAtTimeString, out var startTime))
        {
            start = new DateTimeOffset(StartAtDate.Value.Date.Add(startTime));
        }
        
        // The clock edits the Cron rule. An unchanged effective date keeps its original boundary.
        if (_initialCronDate.HasValue && StartAtDate == _initialCronDate && (IsDaily || IsWeekly || IsMonthly))
            start = _original.StartAt;

        DateTimeOffset? end = null;
        if (HasEndDate && EndAtDate.HasValue && TimeSpan.TryParse(EndAtTimeString, out var endTime))
        {
            end = new DateTimeOffset(EndAtDate.Value.Date.Add(endTime));
        }

        if (IsCustomCron)
        {
            return new TriggerDto
            {
                TriggerName = _original.TriggerName, TriggerGroup = _original.TriggerGroup,
                Description = _original.Description, State = _original.State, UiTabType = _original.UiTabType,
                CronExpression = _original.CronExpression,
                StartAt = StartAtDate == _initialCronDate && StartAtTimeString == _initialBoundaryTime ? _original.StartAt : start,
                EndAt = end,
                RepeatInterval = _original.RepeatInterval, RepeatIntervalMinutes = _original.RepeatIntervalMinutes,
                RepeatIntervalUnit = _original.RepeatIntervalUnit, RepeatDuration = _original.RepeatDuration,
                RepeatDurationUnit = _original.RepeatDurationUnit, WeeklyInterval = _original.WeeklyInterval,
                DailyInterval = _original.DailyInterval
            };
        }

        var finalCron = GenerateCron();
        // 未變更時間與日期選項時，保留原來的範圍、大小寫及其他 Cron 欄位。
        if (finalCron == _initialEditorCron) finalCron = _original.CronExpression;

        if (IsInterval)
        {
            return new TriggerDto
            {
                TriggerName = _original.TriggerName,
                TriggerGroup = _original.TriggerGroup,
                Description = _original.Description,
                StartAt = start,
                EndAt = end,
                RepeatInterval = IntervalValue,
                RepeatIntervalUnit = IntervalUnitIndex == 0 ? "Minute" : (IntervalUnitIndex == 1 ? "Hour" : "Day"),
                RepeatDuration = null,
                RepeatDurationUnit = null,
                WeeklyInterval = null,
                CronExpression = null,
                State = _original.State,
                UiTabType = "Interval"
            };
        }

        return new TriggerDto
        {
            TriggerName = _original.TriggerName,
            TriggerGroup = _original.TriggerGroup,
            Description = _original.Description,
            StartAt = start,
            EndAt = end,
            RepeatInterval = IsRepeating ? Math.Max(1, RepeatInterval) : null,
            RepeatIntervalUnit = IsRepeating ? (RepeatIntervalUnitIndex == 0 ? "Minute" : (RepeatIntervalUnitIndex == 1 ? "Hour" : "Day")) : null,
            RepeatDuration = HasRepeatDuration ? Math.Max(1, RepeatDuration) : null,
            RepeatDurationUnit = HasRepeatDuration ? (RepeatDurationUnitIndex == 0 ? "Minute" : (RepeatDurationUnitIndex == 1 ? "Hour" : "Day")) : null,
            WeeklyInterval = IsWeekly && WeeklyInterval > 1 ? WeeklyInterval : null,
            DailyInterval = IsDaily && DailyInterval > 1 ? DailyInterval : null,
            CronExpression = string.IsNullOrWhiteSpace(finalCron) ? null : finalCron.Trim(),
            State = _original.State,
            UiTabType = IsDaily ? "Daily"
                : IsWeekly ? "Weekly"
                : IsMonthly ? "Monthly"
                : "OneTime"
        };
    }

    public string? ValidateInput() => ValidateInput(out _);

    internal event Action<string>? InvalidField;
    internal event Action? PreviewReady;

    private string? ValidateInput(out string field)
    {
        field = string.Empty;
        if (IsOnStartup)
        {
            if (StartupDelaySeconds < 0 || StartupDelaySeconds > 3600)
            {
                field = nameof(StartupDelaySeconds);
                return "API 啟動延遲秒數必須介於 0 至 3600 秒之間。";
            }

            return null;
        }

        if (!IsStartTimeValid || (HasEndDate && !IsEndTimeValid))
        {
            field = !IsStartTimeValid ? nameof(StartAtTimeString) : nameof(EndAtTimeString);
            return !IsStartTimeValid ? "請設定有效的開始日期與時間。" : "請設定有效的到期日期與時間。";
        }

        if (IsInterval && IntervalValue < 1)
        {
            field = nameof(IntervalValue);
            return "定期循環的間隔數值必須大於或等於 1。";
        }

        if (IsDaily && DailyInterval < 1)
        {
            field = nameof(DailyInterval);
            return "每天的間隔天數必須大於或等於 1。";
        }

        if (IsWeekly)
        {
            if (WeeklyInterval < 1)
            {
                field = nameof(WeeklyInterval);
                return "每週的間隔週數必須大於或等於 1。";
            }

            if (!(WeekSun || WeekMon || WeekTue || WeekWed || WeekThu || WeekFri || WeekSat))
            {
                field = nameof(WeekSun);
                return "每週排程至少須選取一個星期。";
            }
        }

        if (IsMonthly)
        {
            if (!MonthsList.Any(m => m.IsSelected))
            {
                field = nameof(MonthsList);
                return "每月排程至少須選取一個月份。";
            }

            if (IsMonthlyModeDays)
            {
                var selectedDays = MonthDaysList.Where(d => d.IsSelected).ToList();
                if (selectedDays.Count == 0)
                {
                    field = nameof(MonthDaysList);
                    return "每月「天」模式至少須選取一個日期。";
                }

                if (selectedDays.Any(d => d.Value == "L") && selectedDays.Count > 1)
                {
                    field = nameof(MonthDaysList);
                    return "每月日期選取「最後」時，不可同時選取其他日期。";
                }
            }
        }

        if (CanUseAdvancedRepeat && IsRepeating)
        {
            if (RepeatInterval < 1)
            {
                field = nameof(RepeatInterval);
                return "重複工作間隔必須大於或等於 1。";
            }

            if (HasRepeatDuration && RepeatDuration < 1)
            {
                field = nameof(RepeatDuration);
                return "持續時間必須大於或等於 1。";
            }
        }

        if (HasEndDate)
        {
            if (!StartAtDate.HasValue || !TimeSpan.TryParse(StartAtTimeString, out var startTime))
            {
                field = nameof(StartAtDate);
                return "請設定有效的開始日期與時間。";
            }

            if (!EndAtDate.HasValue || !TimeSpan.TryParse(EndAtTimeString, out var endTime))
            {
                field = nameof(EndAtDate);
                return "請設定有效的到期日期與時間。";
            }

            var end = new DateTimeOffset(EndAtDate.Value.Date.Add(endTime));
            if (end <= (ToDto().StartAt ?? DateTimeOffset.Now))
            {
                field = nameof(EndAtDate);
                return "到期時間必須晚於開始時間。";
            }
        }

        return null;
    }

    [RelayCommand]
    private async Task PreviewAsync()
    {
        FlushActiveControlBindings();
        var error = ValidateInput(out var field);
        if (error != null)
        {
            MessageBox.Show(error, "設定無效", MessageBoxButton.OK, MessageBoxImage.Warning);
            InvalidField?.Invoke(field);
            return;
        }

        var version = _previewVersion;
        try
        {
            var result = await _apiService.PreviewTriggerAsync(new TriggerPreviewRequest
            {
                Trigger = ToDto(),
                MisfireActionFireAndProceed = true,
                Count = 10
            });
            if (version != _previewVersion) return;
            PreviewTimes.Clear();
            foreach (var dt in result.NextFireTimesLocal)
            {
                PreviewTimes.Add(dt.ToString("yyyy/MM/dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture));
            }
            PreviewReady?.Invoke();
        }
        catch (Exception ex)
        {
            if (version != _previewVersion) return;
            MessageBox.Show($"預覽失敗: {ex.Message}");
        }
    }

    [RelayCommand]
    private void Save(Window window)
    {
        FlushActiveControlBindings();
        var error = ValidateInput(out var field);
        if (error != null)
        {
            MessageBox.Show(error, "設定無效", MessageBoxButton.OK, MessageBoxImage.Warning);
            InvalidField?.Invoke(field);
            return;
        }

        window.DialogResult = true;
        window.Close();
    }

    private static void FlushActiveControlBindings()
    {
        if (Application.Current?.Dispatcher?.CheckAccess() == true)
        {
            Keyboard.ClearFocus();
        }
    }
}

public partial class MonthDayItem : ObservableObject
{
    public string Display { get; }
    public string Value { get; }
    
    [ObservableProperty]
    private bool _isSelected;
    
    private readonly Action _onSelectionChanged;
    
    public MonthDayItem(string display, string value, Action onSelectionChanged)
    {
        Display = display;
        Value = value;
        _onSelectionChanged = onSelectionChanged;
    }
    
    partial void OnIsSelectedChanged(bool value) => _onSelectionChanged?.Invoke();
}
