using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Scheduler.Core.Constants;
using Scheduler.Core.Helpers;
using Scheduler.Core.Models;

namespace Scheduler.Core.Services;

/// <summary>
/// 將 Windows 工作排程器匯出之 XML 轉換為本系統之 ScheduleRequest 規格。
/// 全程不拋出例外，遇到無法解析或無效內容時回傳 Unsupported 與說明。
/// </summary>
public static class WindowsTaskXmlConverter
{
    private static readonly string[] OrderedDayNames =
        { "Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday" };

    private static readonly Dictionary<string, string> DayCodeMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Sunday"] = "SUN",
        ["Monday"] = "MON",
        ["Tuesday"] = "TUE",
        ["Wednesday"] = "WED",
        ["Thursday"] = "THU",
        ["Friday"] = "FRI",
        ["Saturday"] = "SAT"
    };

    private static readonly Dictionary<string, int> MonthNumberMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["January"] = 1,
        ["February"] = 2,
        ["March"] = 3,
        ["April"] = 4,
        ["May"] = 5,
        ["June"] = 6,
        ["July"] = 7,
        ["August"] = 8,
        ["September"] = 9,
        ["October"] = 10,
        ["November"] = 11,
        ["December"] = 12
    };

    public static WindowsTaskConversion Convert(string sourcePath, string xmlContent)
    {
        var result = new WindowsTaskConversion
        {
            SourcePath = sourcePath ?? string.Empty
        };

        if (string.IsNullOrWhiteSpace(xmlContent))
        {
            result.Status = "Unsupported";
            result.Notes.Add("XML 格式：內容為空白");
            return result;
        }

        XDocument doc;
        try
        {
            doc = XDocument.Parse(xmlContent);
        }
        catch (Exception ex)
        {
            result.Status = "Unsupported";
            result.Notes.Add($"XML 格式錯誤：{ex.Message}");
            return result;
        }

        var root = doc.Root;
        if (root == null || !string.Equals(root.Name.LocalName, "Task", StringComparison.OrdinalIgnoreCase))
        {
            result.Status = "Unsupported";
            result.Notes.Add("XML 格式錯誤：根元素必須為 Task");
            return result;
        }

        bool hasDropped = false;
        var (jobGroup, jobName) = ParseJobIdentity(sourcePath, result.Notes);

        // 1. 解析動作（Actions）
        var execAction = ParseActions(root, result.Notes, ref hasDropped);
        if (execAction == null)
        {
            result.Status = "Unsupported";
            return result;
        }

        // 2. 解析基本資訊、主體與設定
        var regInfo = ChildByLocalName(root, "RegistrationInfo");
        var description = ChildValue(regInfo, "Description") ?? string.Empty;
        var author = ChildValue(regInfo, "Author") ?? string.Empty;

        var principal = ChildByLocalName(ChildByLocalName(root, "Principals"), "Principal");
        bool isHidden = ParsePrincipal(principal, result.Notes, ref hasDropped);

        var settings = ChildByLocalName(root, "Settings");
        var parsedSettings = ParseSettings(settings, result.Notes, ref hasDropped);

        // 3. 解析觸發程序
        var triggersElem = ChildByLocalName(root, "Triggers");
        var triggers = ParseTriggers(triggersElem, result.Notes, ref hasDropped);

        var request = new ScheduleRequest
        {
            JobName = jobName,
            JobGroup = jobGroup,
            Description = description,
            Author = author,
            FileName = execAction.Value.Command,
            Arguments = execAction.Value.Arguments,
            WorkingDirectory = execAction.Value.WorkingDirectory,
            IsHidden = isHidden,
            ConcurrencyRule = parsedSettings.ConcurrencyRule,
            MisfireActionFireAndProceed = parsedSettings.MisfireFireAndProceed,
            MisfireGraceMinutes = 10,
            MaxRunTimeSeconds = parsedSettings.MaxRunTimeSeconds,
            RetryCount = parsedSettings.RetryCount,
            RetryDelaySeconds = parsedSettings.RetryDelaySeconds,
            OutputEncoding = "OEM",
            SuccessExitCodes = "0",
            Triggers = triggers
        };

        result.Request = request;

        if (triggers.Count == 0)
        {
            result.Notes.Add("觸發程序：無可用觸發程序，將以僅手動方式匯入");
            result.Status = "Partial";
        }
        else
        {
            result.Status = hasDropped ? "Partial" : "Full";
        }

        return result;
    }

    private static (string JobGroup, string JobName) ParseJobIdentity(string? sourcePath, List<string> notes)
    {
        var normalized = (sourcePath ?? string.Empty).Replace('/', '\\').Trim();
        var segments = normalized
            .Split('\\', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

        if (segments.Count == 0)
        {
            notes.Add("工作名稱：來源路徑空白，已預設為「未命名工作」");
            return ("Windows 匯入", "未命名工作");
        }

        var jobName = segments[^1];
        if (segments.Count == 1)
        {
            return ("Windows 匯入", jobName);
        }

        var group = string.Join("\\", segments.Take(segments.Count - 1));
        if (SystemJobs.IsSystemGroup(group))
        {
            notes.Add("群組名稱：System 為系統保留，已改為 System (匯入)");
            group = "System (匯入)";
        }

        return (group, jobName);
    }

    private static (string Command, string Arguments, string WorkingDirectory)? ParseActions(
        XElement root,
        List<string> notes,
        ref bool hasDropped)
    {
        var actionsElem = ChildByLocalName(root, "Actions");
        if (actionsElem == null)
        {
            notes.Add("動作：找不到任何啟動程式（Exec）動作");
            return null;
        }

        var execElements = new List<XElement>();
        foreach (var child in actionsElem.Elements())
        {
            if (string.Equals(child.Name.LocalName, "Exec", StringComparison.OrdinalIgnoreCase))
            {
                execElements.Add(child);
            }
            else
            {
                hasDropped = true;
                notes.Add($"動作 ({child.Name.LocalName})：捨棄（不支援此動作類型）");
            }
        }

        if (execElements.Count == 0)
        {
            notes.Add("動作：找不到任何啟動程式（Exec）動作");
            return null;
        }

        if (execElements.Count > 1)
        {
            hasDropped = true;
            notes.Add($"動作 (Exec)：捨棄其餘 {execElements.Count - 1} 個動作，僅保留第一個");
        }

        var firstExec = execElements[0];
        var rawCommand = ChildValue(firstExec, "Command") ?? string.Empty;
        var rawArgs = ChildValue(firstExec, "Arguments") ?? string.Empty;
        var rawWorkDir = ChildValue(firstExec, "WorkingDirectory") ?? string.Empty;

        if (string.IsNullOrWhiteSpace(rawCommand))
        {
            notes.Add("動作 (Exec)：Command 欄位為空白");
            return null;
        }

        var expandedCommand = ExpandEnvWithNote("Command", rawCommand, notes);
        var expandedArgs = ExpandEnvWithNote("Arguments", rawArgs, notes);
        var expandedWorkDir = ExpandEnvWithNote("WorkingDirectory", rawWorkDir, notes);

        return (expandedCommand, expandedArgs, expandedWorkDir);
    }

    private static string ExpandEnvWithNote(string fieldName, string rawValue, List<string> notes)
    {
        if (string.IsNullOrEmpty(rawValue))
        {
            return string.Empty;
        }

        var expanded = Environment.ExpandEnvironmentVariables(rawValue);
        if (!string.Equals(expanded, rawValue, StringComparison.Ordinal))
        {
            notes.Add($"環境變數展開 ({fieldName})：已於 API 主機端展開");
        }

        return expanded;
    }

    private static bool ParsePrincipal(XElement? principal, List<string> notes, ref bool hasDropped)
    {
        if (principal == null)
        {
            return false;
        }

        var logonType = ChildValue(principal, "LogonType")?.Trim();
        bool isHidden = logonType switch
        {
            "Password" or "S4U" or "ServiceAccount" => true,
            "InteractiveToken" => false,
            _ => false
        };

        var userId = ChildValue(principal, "UserId");
        if (!string.IsNullOrWhiteSpace(userId) && !IsCurrentProcessAccount(userId))
        {
            hasDropped = true;
            notes.Add($"指定執行帳號 (UserId={userId.Trim()})：捨棄（改由 API 執行帳號執行）");
        }

        var runLevel = ChildValue(principal, "RunLevel")?.Trim();
        if (string.Equals(runLevel, "HighestAvailable", StringComparison.OrdinalIgnoreCase))
        {
            hasDropped = true;
            notes.Add("最高權限 (RunLevel=HighestAvailable)：捨棄（沿用 API 執行權限）");
        }

        return isHidden;
    }

    /// <summary>
    /// 判斷工作指定的執行帳號是否就是 API 目前的執行帳號（比對 SID、網域\帳號或帳號名稱，不分大小寫）。
    /// 相同帳號時沒有任何設定被捨棄，因此不寫入 Notes、不影響轉換狀態。
    /// </summary>
    internal static bool IsCurrentProcessAccount(string userId)
    {
        var candidate = userId.Trim();
        if (candidate.Length == 0)
        {
            return false;
        }

        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
                if (string.Equals(candidate, identity.User?.Value, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(candidate, identity.Name, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        catch
        {
        }

        var domainAccount = $"{Environment.UserDomainName}\\{Environment.UserName}";
        var machineAccount = $"{Environment.MachineName}\\{Environment.UserName}";
        return string.Equals(candidate, domainAccount, StringComparison.OrdinalIgnoreCase)
            || string.Equals(candidate, machineAccount, StringComparison.OrdinalIgnoreCase)
            || string.Equals(candidate, Environment.UserName, StringComparison.OrdinalIgnoreCase);
    }

    private sealed record ParsedSettings(
        string ConcurrencyRule,
        bool MisfireFireAndProceed,
        int? MaxRunTimeSeconds,
        int? RetryCount,
        int? RetryDelaySeconds);

    private static ParsedSettings ParseSettings(XElement? settings, List<string> notes, ref bool hasDropped)
    {
        string concurrency = "DoNotStart";
        bool misfireFireAndProceed = false;
        int? maxRunTimeSeconds = null;
        int? retryCount = null;
        int? retryDelaySeconds = null;

        if (settings == null)
        {
            return new ParsedSettings(concurrency, misfireFireAndProceed, maxRunTimeSeconds, retryCount, retryDelaySeconds);
        }

        var policy = ChildValue(settings, "MultipleInstancesPolicy")?.Trim();
        if (!string.IsNullOrEmpty(policy))
        {
            switch (policy)
            {
                case "IgnoreNew":
                    concurrency = "DoNotStart";
                    break;
                case "Parallel":
                    concurrency = "Parallel";
                    break;
                case "StopExisting":
                    concurrency = "StopExisting";
                    break;
                case "Queue":
                    concurrency = "DoNotStart";
                    hasDropped = true;
                    notes.Add("同時執行原則 (Queue)：捨棄佇列行為，改為不要啟動新執行個體 (DoNotStart)");
                    break;
                default:
                    concurrency = "DoNotStart";
                    hasDropped = true;
                    notes.Add($"同時執行原則 ({policy})：捨棄，改為 DoNotStart");
                    break;
            }
        }

        if (TryParseBool(ChildValue(settings, "StartWhenAvailable"), out var startWhenAvailable))
        {
            misfireFireAndProceed = startWhenAvailable;
        }

        var execLimitRaw = ChildValue(settings, "ExecutionTimeLimit")?.Trim();
        if (!string.IsNullOrEmpty(execLimitRaw))
        {
            if (TryParseIsoDuration(execLimitRaw, out var limitTs))
            {
                if (limitTs <= TimeSpan.Zero)
                {
                    maxRunTimeSeconds = null;
                }
                else
                {
                    maxRunTimeSeconds = Math.Max(1, (int)Math.Round(limitTs.TotalSeconds));
                }
            }
            else
            {
                hasDropped = true;
                notes.Add($"執行時間上限 ({execLimitRaw})：格式無法解析，已捨棄");
            }
        }

        var restartElem = ChildByLocalName(settings, "RestartOnFailure");
        if (restartElem != null)
        {
            if (int.TryParse(ChildValue(restartElem, "Count"), out var rawCount) && rawCount > 0)
            {
                if (rawCount > 100)
                {
                    retryCount = 100;
                    hasDropped = true;
                    notes.Add($"失敗重試次數 ({rawCount})：超過上限 100，已調整為 100");
                }
                else
                {
                    retryCount = rawCount;
                }
            }

            var intervalRaw = ChildValue(restartElem, "Interval");
            if (!string.IsNullOrWhiteSpace(intervalRaw) && TryParseIsoDuration(intervalRaw, out var retryTs))
            {
                int secs = (int)Math.Round(retryTs.TotalSeconds);
                if (secs < 1)
                {
                    retryDelaySeconds = 1;
                    hasDropped = true;
                    notes.Add($"失敗重試間隔 ({intervalRaw})：小於 1 秒，已調整為 1 秒");
                }
                else if (secs > 86400)
                {
                    retryDelaySeconds = 86400;
                    hasDropped = true;
                    notes.Add($"失敗重試間隔 ({intervalRaw})：超過 86400 秒，已調整為 86400 秒");
                }
                else
                {
                    retryDelaySeconds = secs;
                }
            }
        }

        if (TryParseBool(ChildValue(settings, "WakeToRun"), out var wake) && wake)
        {
            hasDropped = true;
            notes.Add("喚醒電腦 (WakeToRun)：捨棄");
        }

        if (TryParseBool(ChildValue(settings, "RunOnlyIfNetworkAvailable"), out var netOnly) && netOnly)
        {
            hasDropped = true;
            notes.Add("僅網路可用時執行 (RunOnlyIfNetworkAvailable)：捨棄");
        }

        if (TryParseBool(ChildValue(settings, "RunOnlyIfIdle"), out var idleOnly) && idleOnly)
        {
            hasDropped = true;
            notes.Add("僅閒置時執行 (RunOnlyIfIdle)：捨棄");
        }

        return new ParsedSettings(concurrency, misfireFireAndProceed, maxRunTimeSeconds, retryCount, retryDelaySeconds);
    }

    private static List<TriggerDto> ParseTriggers(XElement? triggersElem, List<string> notes, ref bool hasDropped)
    {
        var result = new List<TriggerDto>();
        if (triggersElem == null)
        {
            return result;
        }

        bool hasStartupTrigger = false;

        foreach (var elem in triggersElem.Elements())
        {
            var typeName = elem.Name.LocalName;

            if (TryParseBool(ChildValue(elem, "Enabled"), out var enabled) && !enabled)
            {
                hasDropped = true;
                notes.Add($"觸發程序 ({typeName})：捨棄（該觸發程序為停用狀態 Enabled=false）");
                continue;
            }

            var randomDelay = ChildValue(elem, "RandomDelay")?.Trim();
            if (!string.IsNullOrEmpty(randomDelay)
                && (!TryParseIsoDuration(randomDelay, out var rdTs) || rdTs > TimeSpan.Zero))
            {
                hasDropped = true;
                notes.Add($"隨機延遲 (RandomDelay={randomDelay})：捨棄");
            }

            switch (typeName)
            {
                case "BootTrigger":
                case "LogonTrigger":
                {
                    if (hasStartupTrigger)
                    {
                        hasDropped = true;
                        notes.Add($"觸發程序 ({typeName})：捨棄多餘的開機／登入觸發程序，只保留第一個");
                        continue;
                    }

                    int delaySeconds = 30;
                    var delayRaw = ChildValue(elem, "Delay")?.Trim();
                    if (!string.IsNullOrEmpty(delayRaw))
                    {
                        if (TryParseIsoDuration(delayRaw, out var delayTs))
                        {
                            int totalSec = (int)Math.Round(delayTs.TotalSeconds);
                            if (totalSec < 0 || totalSec > 3600)
                            {
                                delaySeconds = Math.Clamp(totalSec, 0, 3600);
                                hasDropped = true;
                                notes.Add($"啟動延遲 ({delayRaw})：超出 0～3600 秒範圍，已調整為 {delaySeconds} 秒");
                            }
                            else
                            {
                                delaySeconds = totalSec;
                            }
                        }
                        else
                        {
                            hasDropped = true;
                            notes.Add($"啟動延遲 ({delayRaw})：格式無法解析，已改為預設 30 秒");
                        }
                    }

                    result.Add(new TriggerDto
                    {
                        TriggerName = Guid.NewGuid().ToString(),
                        TriggerGroup = "DefaultGroup",
                        UiTabType = "OnStartup",
                        StartupDelaySeconds = delaySeconds
                    });
                    hasStartupTrigger = true;
                    break;
                }

                case "TimeTrigger":
                    ConvertTimeTrigger(elem, result, notes, ref hasDropped);
                    break;

                case "CalendarTrigger":
                    ConvertCalendarTrigger(elem, result, notes, ref hasDropped);
                    break;

                default:
                    hasDropped = true;
                    notes.Add($"觸發程序 ({typeName})：捨棄（不支援此觸發程序類型）");
                    break;
            }
        }

        return result;
    }

    private static void ConvertTimeTrigger(XElement elem, List<TriggerDto> output, List<string> notes, ref bool hasDropped)
    {
        var startAt = ParseBoundary(ChildValue(elem, "StartBoundary")) ?? AlignToLocalSecond(DateTimeOffset.Now);
        var endAt = ParseBoundary(ChildValue(elem, "EndBoundary"));
        var rep = ParseRepetition(ChildByLocalName(elem, "Repetition"), notes, ref hasDropped);

        if (rep == null)
        {
            output.Add(new TriggerDto
            {
                TriggerName = Guid.NewGuid().ToString(),
                TriggerGroup = "DefaultGroup",
                StartAt = startAt,
                EndAt = endAt,
                UiTabType = "OneTime"
            });
            return;
        }

        if (!rep.DurationValue.HasValue)
        {
            // 無限期重複的一次性觸發 -> 定期循環
            output.Add(new TriggerDto
            {
                TriggerName = Guid.NewGuid().ToString(),
                TriggerGroup = "DefaultGroup",
                StartAt = startAt,
                EndAt = endAt,
                RepeatInterval = rep.IntervalValue,
                RepeatIntervalUnit = rep.IntervalUnit,
                UiTabType = "Interval"
            });
            return;
        }

        // 有持續時間的一次性觸發 -> 僅一次 + 進階重複
        var advUnit = NormalizeAdvancedRepeatUnit(rep.IntervalValue, rep.IntervalUnit, out var advVal, notes, ref hasDropped);
        output.Add(new TriggerDto
        {
            TriggerName = Guid.NewGuid().ToString(),
            TriggerGroup = "DefaultGroup",
            StartAt = startAt,
            EndAt = endAt,
            RepeatInterval = advVal,
            RepeatIntervalUnit = advUnit,
            RepeatDuration = rep.DurationValue,
            RepeatDurationUnit = rep.DurationUnit,
            UiTabType = "OneTime"
        });
    }

    private static void ConvertCalendarTrigger(XElement elem, List<TriggerDto> output, List<string> notes, ref bool hasDropped)
    {
        var startAt = ParseBoundary(ChildValue(elem, "StartBoundary")) ?? AlignToLocalSecond(DateTimeOffset.Now);
        var endAt = ParseBoundary(ChildValue(elem, "EndBoundary"));
        var rep = ParseRepetition(ChildByLocalName(elem, "Repetition"), notes, ref hasDropped);

        var local = startAt.ToLocalTime();
        int sec = local.Second;
        int min = local.Minute;
        int hour = local.Hour;

        var scheduleByDay = ChildByLocalName(elem, "ScheduleByDay");
        if (scheduleByDay != null)
        {
            int daysInterval = int.TryParse(ChildValue(scheduleByDay, "DaysInterval"), out var d) && d > 0 ? d : 1;
            if (daysInterval == 1 && rep != null && (!rep.DurationTotal.HasValue || rep.DurationTotal.Value >= TimeSpan.FromDays(1)))
            {
                output.Add(new TriggerDto
                {
                    TriggerName = Guid.NewGuid().ToString(),
                    TriggerGroup = "DefaultGroup",
                    StartAt = startAt,
                    EndAt = endAt,
                    RepeatInterval = rep.IntervalValue,
                    RepeatIntervalUnit = rep.IntervalUnit,
                    UiTabType = "Interval"
                });
                return;
            }

            int? advInterval = null;
            string? advUnit = null;
            int? advDuration = null;
            string? advDurationUnit = null;

            if (rep != null)
            {
                if (daysInterval > 1)
                {
                    hasDropped = true;
                    notes.Add("重複間隔：捨棄（每隔 N 天排程目前不支援搭配重複間隔）");
                }
                else
                {
                    TryApplyAdvancedRepeat(hour, min, sec, rep, out advInterval, out advUnit, out advDuration, out advDurationUnit, notes, ref hasDropped);
                }
            }

            output.Add(new TriggerDto
            {
                TriggerName = Guid.NewGuid().ToString(),
                TriggerGroup = "DefaultGroup",
                StartAt = startAt,
                EndAt = endAt,
                CronExpression = $"{sec} {min} {hour} * * ?",
                DailyInterval = daysInterval > 1 ? daysInterval : null,
                RepeatInterval = advInterval,
                RepeatIntervalUnit = advUnit,
                RepeatDuration = advDuration,
                RepeatDurationUnit = advDurationUnit,
                UiTabType = "Daily"
            });
            return;
        }

        var scheduleByWeek = ChildByLocalName(elem, "ScheduleByWeek");
        if (scheduleByWeek != null)
        {
            int weeksInterval = int.TryParse(ChildValue(scheduleByWeek, "WeeksInterval"), out var w) && w > 0 ? w : 1;
            var daysElem = ChildByLocalName(scheduleByWeek, "DaysOfWeek");
            var days = ExtractOrderedDayCodes(daysElem);
            if (days.Count == 0)
            {
                hasDropped = true;
                notes.Add("每週觸發程序：捨棄（未指定任何星期幾）");
                return;
            }

            int? advInterval = null;
            string? advUnit = null;
            int? advDuration = null;
            string? advDurationUnit = null;
            if (rep != null)
            {
                TryApplyAdvancedRepeat(hour, min, sec, rep, out advInterval, out advUnit, out advDuration, out advDurationUnit, notes, ref hasDropped);
            }

            output.Add(new TriggerDto
            {
                TriggerName = Guid.NewGuid().ToString(),
                TriggerGroup = "DefaultGroup",
                StartAt = startAt,
                EndAt = endAt,
                CronExpression = $"{sec} {min} {hour} ? * {string.Join(",", days)}",
                WeeklyInterval = weeksInterval > 1 ? weeksInterval : null,
                RepeatInterval = advInterval,
                RepeatIntervalUnit = advUnit,
                RepeatDuration = advDuration,
                RepeatDurationUnit = advDurationUnit,
                UiTabType = "Weekly"
            });
            return;
        }

        var scheduleByMonth = ChildByLocalName(elem, "ScheduleByMonth");
        if (scheduleByMonth != null)
        {
            if (rep != null)
            {
                hasDropped = true;
                notes.Add("重複間隔：捨棄（每月排程目前不支援搭配重複間隔）");
            }

            string mStr = ExtractMonthCronSegment(ChildByLocalName(scheduleByMonth, "Months"));
            var daysOfMonth = ChildByLocalName(scheduleByMonth, "DaysOfMonth");
            var specificDays = new SortedSet<int>();
            bool hasLastDay = false;

            if (daysOfMonth != null)
            {
                foreach (var dElem in daysOfMonth.Elements())
                {
                    if (string.Equals(dElem.Name.LocalName, "LastDay", StringComparison.OrdinalIgnoreCase))
                    {
                        hasLastDay = true;
                    }
                    else if (string.Equals(dElem.Name.LocalName, "Day", StringComparison.OrdinalIgnoreCase))
                    {
                        var val = dElem.Value.Trim();
                        if (string.Equals(val, "Last", StringComparison.OrdinalIgnoreCase))
                        {
                            hasLastDay = true;
                        }
                        else if (int.TryParse(val, out int dayNum) && dayNum is >= 1 and <= 31)
                        {
                            specificDays.Add(dayNum);
                        }
                    }
                }
            }

            if (specificDays.Count == 0 && !hasLastDay)
            {
                hasDropped = true;
                notes.Add("每月觸發程序：捨棄（未指定任何日期）");
                return;
            }

            if (specificDays.Count > 0 && hasLastDay)
            {
                notes.Add("每月觸發程序（最後一天與指定日期並存）：已拆分為 2 個觸發程序");
            }

            if (specificDays.Count > 0)
            {
                output.Add(new TriggerDto
                {
                    TriggerName = Guid.NewGuid().ToString(),
                    TriggerGroup = "DefaultGroup",
                    StartAt = startAt,
                    EndAt = endAt,
                    CronExpression = $"{sec} {min} {hour} {string.Join(",", specificDays)} {mStr} ?",
                    UiTabType = "Monthly"
                });
            }

            if (hasLastDay)
            {
                output.Add(new TriggerDto
                {
                    TriggerName = Guid.NewGuid().ToString(),
                    TriggerGroup = "DefaultGroup",
                    StartAt = startAt,
                    EndAt = endAt,
                    CronExpression = $"{sec} {min} {hour} L {mStr} ?",
                    UiTabType = "Monthly"
                });
            }
            return;
        }

        var scheduleByMonthDow = ChildByLocalName(elem, "ScheduleByMonthDayOfWeek");
        if (scheduleByMonthDow != null)
        {
            if (rep != null)
            {
                hasDropped = true;
                notes.Add("重複間隔：捨棄（每月排程目前不支援搭配重複間隔）");
            }

            string mStr = ExtractMonthCronSegment(ChildByLocalName(scheduleByMonthDow, "Months"));
            var weeks = ExtractWeekSequences(ChildByLocalName(scheduleByMonthDow, "Weeks"));
            var days = ExtractOrderedDayCodes(ChildByLocalName(scheduleByMonthDow, "DaysOfWeek"));

            if (weeks.Count == 0 || days.Count == 0)
            {
                hasDropped = true;
                notes.Add("每月（第 N 個星期幾）觸發程序：捨棄（未指定週次或星期幾）");
                return;
            }

            if (weeks.Count * days.Count > 1)
            {
                notes.Add($"每月（第 N 個星期幾）觸發程序：已拆分為 {weeks.Count * days.Count} 個觸發程序");
            }

            foreach (var seq in weeks)
            {
                foreach (var dow in days)
                {
                    output.Add(new TriggerDto
                    {
                        TriggerName = Guid.NewGuid().ToString(),
                        TriggerGroup = "DefaultGroup",
                        StartAt = startAt,
                        EndAt = endAt,
                        CronExpression = $"{sec} {min} {hour} ? {mStr} {dow}{seq}",
                        UiTabType = "Monthly"
                    });
                }
            }
            return;
        }

        hasDropped = true;
        notes.Add("行事曆觸發程序：捨棄（找不到可辨識的排程區段）");
    }

    private sealed record ParsedRepetition(
        int IntervalValue,
        string IntervalUnit,
        int? DurationValue,
        string? DurationUnit,
        TimeSpan? DurationTotal);

    private static ParsedRepetition? ParseRepetition(XElement? repElem, List<string> notes, ref bool hasDropped)
    {
        if (repElem == null)
        {
            return null;
        }

        var intervalRaw = ChildValue(repElem, "Interval")?.Trim();
        if (string.IsNullOrEmpty(intervalRaw))
        {
            return null;
        }

        if (!TryParseIsoDuration(intervalRaw, out var intervalTs) || intervalTs <= TimeSpan.Zero)
        {
            hasDropped = true;
            notes.Add($"重複間隔 ({intervalRaw})：格式無效或小於等於 0，已捨棄");
            return null;
        }

        if (TryParseBool(ChildValue(repElem, "StopAtDurationEnd"), out var stopAtEnd) && stopAtEnd)
        {
            hasDropped = true;
            notes.Add("Repetition/StopAtDurationEnd：捨棄（本系統不在持續時間結束時強制停止）");
        }

        var (intervalVal, intervalUnit) = ToIntervalValueAndUnit(intervalTs, notes, ref hasDropped);

        int? durVal = null;
        string? durUnit = null;
        TimeSpan? durTotal = null;
        var durationRaw = ChildValue(repElem, "Duration")?.Trim();
        if (!string.IsNullOrEmpty(durationRaw))
        {
            if (TryParseIsoDuration(durationRaw, out var durTs) && durTs > TimeSpan.Zero)
            {
                durTotal = durTs;
                (durVal, durUnit) = ToDurationValueAndUnit(durTs);
            }
            else
            {
                hasDropped = true;
                notes.Add($"重複持續時間 ({durationRaw})：格式無效，已捨棄");
            }
        }

        return new ParsedRepetition(intervalVal, intervalUnit, durVal, durUnit, durTotal);
    }

    private static (int Value, string Unit) ToIntervalValueAndUnit(TimeSpan ts, List<string> notes, ref bool hasDropped)
    {
        long totalSeconds = (long)Math.Round(ts.TotalSeconds);
        if (totalSeconds >= 86400 && totalSeconds % 86400 == 0)
        {
            return ((int)(totalSeconds / 86400), "Day");
        }

        if (totalSeconds >= 3600 && totalSeconds % 3600 == 0)
        {
            return ((int)(totalSeconds / 3600), "Hour");
        }

        if (totalSeconds >= 60 && totalSeconds % 60 == 0)
        {
            return ((int)(totalSeconds / 60), "Minute");
        }

        hasDropped = true;
        notes.Add($"重複間隔 ({ts})：非整分鐘數值，已調整為 1 分鐘");
        return (1, "Minute");
    }

    private static (int Value, string Unit) ToDurationValueAndUnit(TimeSpan ts)
    {
        long totalSeconds = (long)Math.Round(ts.TotalSeconds);
        if (totalSeconds >= 86400 && totalSeconds % 86400 == 0)
        {
            return ((int)(totalSeconds / 86400), "Day");
        }

        if (totalSeconds >= 3600 && totalSeconds % 3600 == 0)
        {
            return ((int)(totalSeconds / 3600), "Hour");
        }

        return (Math.Max(1, (int)Math.Ceiling(ts.TotalMinutes)), "Minute");
    }

    private static string NormalizeAdvancedRepeatUnit(int value, string unit, out int normalizedValue, List<string> notes, ref bool hasDropped)
    {
        if (unit == "Day")
        {
            normalizedValue = value * 24;
            return "Hour";
        }

        if (unit is "Minute" or "Hour")
        {
            normalizedValue = value;
            return unit;
        }

        hasDropped = true;
        notes.Add($"重複間隔單位 ({unit})：已調整為 1 分鐘");
        normalizedValue = 1;
        return "Minute";
    }

    private static void TryApplyAdvancedRepeat(
        int hour,
        int min,
        int sec,
        ParsedRepetition rep,
        out int? advInterval,
        out string? advUnit,
        out int? advDuration,
        out string? advDurationUnit,
        List<string> notes,
        ref bool hasDropped)
    {
        if (rep.DurationTotal.HasValue)
        {
            var startTimeOfDay = new TimeSpan(hour, min, sec);
            if (startTimeOfDay + rep.DurationTotal.Value > TimeSpan.FromHours(24))
            {
                hasDropped = true;
                notes.Add("重複間隔：捨棄（每日重複的持續時間不可跨越午夜）");
                advInterval = null;
                advUnit = null;
                advDuration = null;
                advDurationUnit = null;
                return;
            }
        }

        advUnit = NormalizeAdvancedRepeatUnit(rep.IntervalValue, rep.IntervalUnit, out var normalizedVal, notes, ref hasDropped);
        advInterval = normalizedVal;
        advDuration = rep.DurationValue;
        advDurationUnit = rep.DurationUnit;
    }

    private static List<string> ExtractOrderedDayCodes(XElement? daysElem)
    {
        var list = new List<string>();
        if (daysElem == null)
        {
            return list;
        }

        var present = daysElem.Elements()
            .Select(e => e.Name.LocalName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var dayName in OrderedDayNames)
        {
            if (present.Contains(dayName))
            {
                list.Add(DayCodeMap[dayName]);
            }
        }

        return list;
    }

    private static List<string> ExtractWeekSequences(XElement? weeksElem)
    {
        var list = new List<string>();
        if (weeksElem == null)
        {
            return list;
        }

        foreach (var w in weeksElem.Elements())
        {
            var val = w.Value.Trim();
            if (string.Equals(val, "Last", StringComparison.OrdinalIgnoreCase))
            {
                list.Add("L");
            }
            else if (int.TryParse(val, out int num) && num is >= 1 and <= 4)
            {
                list.Add($"#{num}");
            }
        }

        return list;
    }

    private static string ExtractMonthCronSegment(XElement? monthsElem)
    {
        if (monthsElem == null)
        {
            return "*";
        }

        var selected = new SortedSet<int>();
        foreach (var m in monthsElem.Elements())
        {
            if (MonthNumberMap.TryGetValue(m.Name.LocalName, out int num))
            {
                selected.Add(num);
            }
        }

        if (selected.Count == 0 || selected.Count == 12)
        {
            return "*";
        }

        return string.Join(",", selected);
    }

    private static DateTimeOffset? ParseBoundary(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        if (DateTimeOffset.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var parsed))
        {
            return AlignToLocalSecond(parsed);
        }

        return null;
    }

    private static DateTimeOffset AlignToLocalSecond(DateTimeOffset value)
    {
        var local = value.ToLocalTime();
        var truncated = new DateTime(local.Year, local.Month, local.Day, local.Hour, local.Minute, local.Second, DateTimeKind.Unspecified);
        return new DateTimeOffset(truncated, TimeZoneInfo.Local.GetUtcOffset(truncated));
    }

    private static bool TryParseIsoDuration(string raw, out TimeSpan result)
    {
        result = TimeSpan.Zero;
        try
        {
            result = XmlConvert.ToTimeSpan(raw.Trim());
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryParseBool(string? raw, out bool value)
    {
        value = false;
        return !string.IsNullOrWhiteSpace(raw) && bool.TryParse(raw.Trim(), out value);
    }

    private static XElement? ChildByLocalName(XElement? parent, string localName)
    {
        if (parent == null)
        {
            return null;
        }

        return parent.Elements().FirstOrDefault(e => string.Equals(e.Name.LocalName, localName, StringComparison.OrdinalIgnoreCase));
    }

    private static string? ChildValue(XElement? parent, string localName)
    {
        return ChildByLocalName(parent, localName)?.Value;
    }
}
