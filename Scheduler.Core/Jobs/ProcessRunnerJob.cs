using Quartz;
using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Scheduler.Core.Constants;
using Scheduler.Core.Helpers;
using Scheduler.Core.Services;
using System.Text;
using System;
using System.Threading.Tasks;
using System.Threading;

namespace Scheduler.Core.Jobs;

public class ProcessRunnerJob : IJob
{
    static ProcessRunnerJob()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    private readonly ILogger<ProcessRunnerJob> _logger;
    private readonly IJobExecutionLogService _jobLogService;
    private readonly IConfiguration? _configuration;
    private readonly JobConcurrencyGate _concurrencyGate;
    private readonly TimeProvider _timeProvider;
    private readonly MisfireOriginalTimeStore? _misfireOriginalTimeStore;

    public ProcessRunnerJob(
        ILogger<ProcessRunnerJob> logger,
        IJobExecutionLogService jobLogService,
        IConfiguration? configuration = null,
        JobConcurrencyGate? concurrencyGate = null,
        TimeProvider? timeProvider = null,
        MisfireOriginalTimeStore? misfireOriginalTimeStore = null)
    {
        _logger = logger;
        _jobLogService = jobLogService;
        _configuration = configuration;
        _concurrencyGate = concurrencyGate ?? new JobConcurrencyGate();
        _timeProvider = timeProvider ?? TimeProvider.System;
        _misfireOriginalTimeStore = misfireOriginalTimeStore;
    }

    public async Task Execute(IJobExecutionContext context)
    {
        var dataMap = context.MergedJobDataMap;
        var correlationId = dataMap.GetNonEmptyStringOrDefault("OriginalCorrelationId", Guid.NewGuid().ToString("N"));
        int retryAttempt = Math.Max(0, dataMap.GetIntOrDefault("RetryAttempt", 0));
        int retryCount = Math.Max(0, dataMap.GetIntOrDefault("RetryCount", 0));
        int retryDelaySeconds = Math.Max(1, dataMap.GetIntOrDefault("RetryDelaySeconds", 60));
        var fileName = dataMap.GetStringOrDefault("FileName");
        var arguments = dataMap.GetStringOrDefault("Arguments", string.Empty) ?? string.Empty;
        var workingDirectory = dataMap.GetStringOrDefault("WorkingDirectory", string.Empty) ?? string.Empty;

        int? maxRunTimeSeconds = dataMap.GetNullableInt("MaxRunTimeSeconds");

        var jobKey = context.JobDetail.Key;
        var triggerReason = dataMap.GetStringOrDefault("TriggerReason");
        bool isManual = triggerReason == "Manual";
        bool isRetry = triggerReason == "Retry";
        bool isStartup = triggerReason == "Startup";
        if ((isRetry || isStartup) && dataMap.GetBoolOrDefault("IsDisabled", false))
        {
            var disabledMsg = isStartup
                ? "排程已停用，取消 API 啟動時觸發"
                : $"排程已停用，取消第 {retryAttempt} 次重試（原 CorrelationId={correlationId}）";
            _logger.LogInformation("Job {JobKey} execution skipped because job is disabled (Reason={Reason}).", jobKey, triggerReason);
            await SaveLog(
                SchedulerEventIds.SkippedByDisabled,
                correlationId,
                jobKey.Name,
                jobKey.Group,
                DateTime.UtcNow,
                0,
                false,
                null,
                null,
                null,
                disabledMsg);
            return;
        }
        DateTimeOffset originalMissedUtc = default;
        bool hasOriginalMissed = _misfireOriginalTimeStore?.TryConsume(context.Trigger.Key, out originalMissedUtc) == true;

        // 補跑時間窗檢查（僅套用於 MisfireRecorderListener 記錄到錯過後補跑之情況；排除手動、重試與重複型 SimpleTrigger）
        bool misfireFireAndProceed = dataMap.GetBoolOrDefault("MisfireActionFireAndProceed", true);
        int graceMinutes = dataMap.GetIntOrDefault("MisfireGraceMinutes", 10);
        bool isRepeatingSimple = context.Trigger is ISimpleTrigger simpleT && simpleT.RepeatCount != 0;

        if (hasOriginalMissed && !isManual && !isRetry && !isStartup && misfireFireAndProceed && !isRepeatingSimple && graceMinutes > 0)
        {
            var nowUtc = _timeProvider.GetUtcNow();
            var graceWindow = TimeSpan.FromMinutes(graceMinutes);
            bool withinGrace = nowUtc - originalMissedUtc <= graceWindow;
            if (!withinGrace && context.Trigger is not ISimpleTrigger)
            {
                // 週期型觸發器停機期間可能連續錯過多次；這類觸發器的 GetFireTimeAfter 不受 TimesTriggered 影響，
                // 只要時間窗內還有排定時間點，就視為在時間窗內
                var candidateFire = context.Trigger.GetFireTimeAfter(nowUtc - graceWindow - TimeSpan.FromMilliseconds(1));
                withinGrace = candidateFire.HasValue && candidateFire.Value <= nowUtc;
            }

            if (!withinGrace)
            {
                var msg = $"錯過排程超過補跑時間窗：原排定時間 {originalMissedUtc.ToLocalTime():yyyy/MM/dd HH:mm:ss}，時間窗 {graceMinutes} 分鐘，未執行。";
                _logger.LogWarning("Job {JobKey} skipped due to misfire grace window ({Grace}m).", jobKey, graceMinutes);
                await SaveLog(
                    SchedulerEventIds.SkippedByMisfireGrace,
                    correlationId,
                    jobKey.Name,
                    jobKey.Group,
                    DateTime.UtcNow,
                    0,
                    false,
                    null,
                    null,
                    null,
                    msg);
                return;
            }
        }

        // WeeklyInterval 跳過機制（必須在寫入 107/110 之前判斷，且使用排定觸發時間）
        int wInt = context.Trigger.JobDataMap.GetIntOrDefault("WeeklyInterval", 1);
        if (wInt > 1)
        {
            var anchorSunday = WeeklyIntervalHelper.ResolveAnchorSunday(context.Trigger.JobDataMap, context.Trigger.StartTimeUtc);
            var scheduledFireTime = context.ScheduledFireTimeUtc ?? context.FireTimeUtc;

            if (!WeeklyIntervalHelper.IsActiveWeek(anchorSunday, wInt, scheduledFireTime))
            {
                _logger.LogInformation("Job {JobKey} skipped this execution because it is an 'off' week (WeeklyInterval = {wInt}).", jobKey, wInt);
                await SaveLog(
                    SchedulerEventIds.SkippedByWeeklyInterval,
                    correlationId,
                    jobKey.Name,
                    jobKey.Group,
                    DateTime.UtcNow,
                    0,
                    false,
                    null,
                    null,
                    null,
                    $"因每隔 {wInt} 週規則略過該次執行：間隔={wInt} 週，基準週={anchorSunday:yyyy-MM-dd}，排定時間={scheduledFireTime.ToLocalTime():yyyy/MM/dd HH:mm:ss}");
                return;
            }
        }

        int triggerEventId = isManual ? SchedulerEventIds.UserTriggered : SchedulerEventIds.SchedulerTriggered;
        int startupDelay = dataMap.GetIntOrDefault("StartupDelaySeconds", 30);
        string? triggerNote = isRetry
            ? $"第 {retryAttempt}/{retryCount} 次重試，原 CorrelationId={correlationId}"
            : isStartup
                ? $"API 啟動時觸發（延遲 {startupDelay} 秒）"
                : null;

        await SaveLog(triggerEventId, correlationId, jobKey.Name, jobKey.Group, DateTime.UtcNow, 0, true, null, null, null, triggerNote);

        var fireInstanceId = string.IsNullOrEmpty(context.FireInstanceId) ? correlationId : context.FireInstanceId;
        var concurrencyRule = dataMap.GetNonEmptyStringOrDefault("ConcurrencyRule", "Parallel");
        var enterResult = await _concurrencyGate.EnterAsync(
            jobKey,
            fireInstanceId,
            correlationId,
            concurrencyRule,
            id => context.Scheduler.Interrupt(id));

        if (!enterResult.Allowed)
        {
            _logger.LogInformation("Job {JobKey} aborted because another instance is running (Rule: DoNotStart, RunningCorrelationId: {BlockingCorrelationId}).", jobKey, enterResult.BlockingCorrelationId);
            await SaveLog(
                SchedulerEventIds.SkippedByConcurrency,
                correlationId,
                jobKey.Name,
                jobKey.Group,
                DateTime.UtcNow,
                0,
                false,
                null,
                null,
                null,
                $"因並發規則 (DoNotStart) 略過：正在執行中的實例 CorrelationId={enterResult.BlockingCorrelationId}");
            return;
        }

        if (enterResult.StopExistingTimedOut)
        {
            _logger.LogWarning("Job {JobKey} StopExisting 等待舊實例結束逾時 15 秒，仍繼續啟動新實例。", jobKey);
        }

        try
        {
            var stopwatch = Stopwatch.StartNew();
            bool isSuccess = false;
            int? exitCode = null;
            int? finalEventIdOverride = null;
            int defaultMaxKb = int.TryParse(_configuration?["ProcessOutput:DefaultMaxCapturedKB"], out var parsedKb) ? parsedKb : 16;
            int maxOutputKb = dataMap.GetIntOrDefault("MaxOutputKB", defaultMaxKb);
            maxOutputKb = Math.Clamp(maxOutputKb, 1, 1024);
            var stdOutBuffer = new TailOutputBuffer(maxOutputKb);
            var stdErrBuffer = new TailOutputBuffer(maxOutputKb);
            string? errorMessage = null;

            if (string.IsNullOrWhiteSpace(fileName))
            {
                errorMessage = "執行緒失敗: 未提供 FileName";
                _logger.LogError(errorMessage);
                await SaveLog(SchedulerEventIds.ActionFailed, correlationId, jobKey.Name, jobKey.Group, DateTime.UtcNow, stopwatch.ElapsedMilliseconds, false, null, null, null, errorMessage);
                return;
            }

            // [129] 已建立工作處理程序
            await SaveLog(SchedulerEventIds.ProcessCreated, correlationId, jobKey.Name, jobKey.Group, DateTime.UtcNow, stopwatch.ElapsedMilliseconds, true, null, null, null, null);

            _logger.LogInformation("執行緒 [{JobKey}] 開始啟動程序: {FileName} {Arguments}", jobKey, fileName, arguments);

            try
            {
                bool isHidden = dataMap.GetBoolOrDefault("IsHidden", false);

                if (!string.IsNullOrWhiteSpace(workingDirectory) && !fileName.Contains('\\') && !fileName.Contains('/'))
                {
                    string combinedPath = System.IO.Path.Combine(workingDirectory, fileName);
                    if (System.IO.File.Exists(combinedPath))
                    {
                        fileName = combinedPath; // 修正為絕對路徑
                    }
                }
                else if (string.IsNullOrWhiteSpace(workingDirectory)
                    && !string.IsNullOrWhiteSpace(fileName)
                    && System.IO.Path.IsPathRooted(fileName)
                    && System.IO.File.Exists(fileName))
                {
                    // 未指定「開始於」且執行檔為完整路徑時，預設以執行檔所在資料夾作為工作目錄
                    workingDirectory = System.IO.Path.GetDirectoryName(fileName) ?? string.Empty;
                }

                var processStartInfo = new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = arguments,
                    WorkingDirectory = workingDirectory
                };

                if (isHidden)
                {
                    processStartInfo.UseShellExecute = false;
                    processStartInfo.CreateNoWindow = true;
                    processStartInfo.RedirectStandardInput = true;
                    processStartInfo.RedirectStandardOutput = true;
                    processStartInfo.RedirectStandardError = true;

                    var outputEncoding = ResolveOutputEncoding(dataMap.GetStringOrDefault("OutputEncoding"));
                    processStartInfo.StandardOutputEncoding = outputEncoding;
                    processStartInfo.StandardErrorEncoding = outputEncoding;
                }
                else
                {
                    // 用原生的 Shell 彈出終端機畫面讓使用者肉眼可見並進行互動
                    processStartInfo.UseShellExecute = true;
                    processStartInfo.CreateNoWindow = false;
                    processStartInfo.RedirectStandardOutput = false;
                    processStartInfo.RedirectStandardError = false;
                }

                using var process = new Process { StartInfo = processStartInfo };

                // 等待前一實例退出或寫入啟動紀錄期間，Quartz 可能已收到中斷。
                if (context.CancellationToken.IsCancellationRequested)
                {
                    finalEventIdOverride = SchedulerEventIds.ActionStopped;
                    var source = _concurrencyGate.GetInterruptInfo(jobKey, fireInstanceId)?.Source;
                    errorMessage = $"程序啟動前已被強制中斷：中斷來源={source ?? "未知外部要求"}";
                    return;
                }
                process.Start();
                if (isHidden)
                {
                    // 隱藏模式下立即關閉標準輸入，使讀取鍵盤輸入的子程序立即收到輸入結束而不會卡住
                    try
                    {
                        process.StandardInput.Close();
                    }
                    catch
                    {
                    }
                }
                
                // [100] 工作已開始
                await SaveLog(SchedulerEventIds.WorkStarted, correlationId, jobKey.Name, jobKey.Group, DateTime.UtcNow, stopwatch.ElapsedMilliseconds, true, null, null, null, null);
                // [200] 動作已經啟動
                await SaveLog(SchedulerEventIds.ActionStarted, correlationId, jobKey.Name, jobKey.Group, DateTime.UtcNow, stopwatch.ElapsedMilliseconds, true, null, null, null, null);
                // 超時 / 中斷 處理機制
                using var drain = new CancellationTokenSource();
                using var stdout = isHidden ? process.StandardOutput : null;
                using var stderr = isHidden ? process.StandardError : null;
                var capture = isHidden
                    ? Task.WhenAll(CaptureAsync(stdout!, stdOutBuffer, drain.Token),
                                   CaptureAsync(stderr!, stdErrBuffer, drain.Token))
                    : Task.CompletedTask;
                try
                {
                    await WaitForExitAsync(process, maxRunTimeSeconds, context.CancellationToken);
                    exitCode = process.ExitCode;
                    var effectiveRule = dataMap.GetNonEmptyStringOrDefault("SuccessExitCodes", "0").Trim();
                    isSuccess = ExitCodeMatcher.IsSuccess(exitCode.Value, effectiveRule);
                    if (!isSuccess)
                    {
                        finalEventIdOverride = SchedulerEventIds.ActionFailed;
                        errorMessage = $"執行程序結束，傳回結束代碼：{exitCode}（不在允許的成功代碼 {effectiveRule} 內）";
                    }
                }
                catch (OperationCanceledException)
                {
                    if (!context.CancellationToken.IsCancellationRequested)
                    {
                        errorMessage = $"執行時間超過上限 {maxRunTimeSeconds} 秒！觸發強制中斷。";
                        _logger.LogWarning("[{JobKey}] {Msg}", jobKey, errorMessage);
                    }
                    else
                    {
                        var interruptInfo = _concurrencyGate.GetInterruptInfo(jobKey, fireInstanceId);
                        errorMessage = interruptInfo == null
                            ? "已被外部強制中斷：來源=未知外部要求。"
                            : string.IsNullOrWhiteSpace(interruptInfo.TriggeredByCorrelationId)
                                ? $"已被強制中斷：中斷來源={interruptInfo.Source}"
                                : $"已被強制中斷：中斷來源={interruptInfo.Source}，新實例 CorrelationId={interruptInfo.TriggeredByCorrelationId}";
                        _logger.LogWarning("[{JobKey}] {Msg}", jobKey, errorMessage);
                    }
                    
                    isSuccess = false;
                    finalEventIdOverride = SchedulerEventIds.ActionStopped;
                    var terminationError = await TerminateProcessTreeAsync(process);
                    if (terminationError != null)
                    {
                        errorMessage += $" {terminationError}";
                        _logger.LogError("[{JobKey}] {TerminationError}", jobKey, terminationError);
                    }

                    if (process.HasExited)
                    {
                        exitCode = process.ExitCode;
                    }
                }

                finally
                {
                    // 子程序可能繼承管線。主程序結束後僅短暫等候尾端資料，不無限等待 EOF。
                    try
                    {
                        await capture.WaitAsync(TimeSpan.FromSeconds(1));
                    }
                    catch (TimeoutException)
                    {
                        drain.Cancel();
                    }
                }

                if (exitCode.HasValue)
                {
                    _logger.LogInformation("執行緒 [{JobKey}] 結束，Exit Code: {ExitCode}", jobKey, exitCode);
                }
            }
            catch (Exception ex)
            {
                var displayWorkDir = string.IsNullOrWhiteSpace(workingDirectory) ? "(未指定)" : workingDirectory;
                errorMessage = $"無法啟動程序：FileName={fileName}，WorkingDirectory={displayWorkDir}，錯誤：{ex.Message}{Environment.NewLine}{ex}";
                _logger.LogError(ex, "執行緒 [{JobKey}] 發生未預期的錯誤。FileName={FileName}, WorkingDirectory={WorkingDirectory}", jobKey, fileName, displayWorkDir);
                isSuccess = false;
            }
            finally
            {
                stopwatch.Stop();
                if (enterResult.StopExistingTimedOut)
                {
                    const string timeoutNote = "等待舊實例結束逾時 15 秒";
                    errorMessage = string.IsNullOrWhiteSpace(errorMessage)
                        ? timeoutNote
                        : $"{timeoutNote}；{errorMessage}";
                }

                int finalEventId = finalEventIdOverride ?? (isSuccess ? SchedulerEventIds.ActionCompleted : SchedulerEventIds.ActionFailed);
                if (isRetry && string.IsNullOrWhiteSpace(errorMessage) && isSuccess)
                {
                    errorMessage = $"第 {retryAttempt}/{retryCount} 次重試完成，原 CorrelationId={correlationId}";
                }
                else if (finalEventId == SchedulerEventIds.ActionFailed && retryCount > 0)
                {
                    if (retryAttempt < retryCount)
                    {
                        int nextAttempt = retryAttempt + 1;
                        errorMessage = string.IsNullOrWhiteSpace(errorMessage)
                            ? $"第 {nextAttempt}/{retryCount} 次重試排程中（{retryDelaySeconds} 秒後），原 CorrelationId={correlationId}"
                            : $"{errorMessage}；將於 {retryDelaySeconds} 秒後進行第 {nextAttempt}/{retryCount} 次重試（原 CorrelationId={correlationId}）";
                        await ScheduleRetryTriggerAsync(context, jobKey, nextAttempt, correlationId, retryDelaySeconds);
                    }
                    else if (retryAttempt >= retryCount)
                    {
                        var exhaustedNote = $"已重試 {retryCount} 次仍失敗（原 CorrelationId={correlationId}）";
                        errorMessage = string.IsNullOrWhiteSpace(errorMessage)
                            ? exhaustedNote
                            : $"{errorMessage}；{exhaustedNote}";
                    }
                }

                await SaveLog(finalEventId, correlationId, jobKey.Name, jobKey.Group, DateTime.UtcNow, stopwatch.ElapsedMilliseconds, isSuccess, exitCode, stdOutBuffer.BuildString(), stdErrBuffer.BuildString(), errorMessage);
            }
        }
        finally
        {
            _concurrencyGate.Exit(jobKey, fireInstanceId);
        }
    }

    private static async Task WaitForExitAsync(Process process, int? seconds, CancellationToken token)
    {
        if (seconds is null or <= 0)
        {
            await process.WaitForExitAsync(token);
            return;
        }

        // 單次 CancelAfter 最長約 49 天，較長的執行上限分段計時。
        var remaining = TimeSpan.FromSeconds(seconds.Value);
        var segment = TimeSpan.FromDays(49);
        while (true)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(remaining > segment ? segment : remaining);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
                return;
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested && remaining > segment)
            {
                remaining -= segment;
            }
        }
    }

    private async Task CaptureAsync(StreamReader reader, TailOutputBuffer buffer, CancellationToken token)
    {
        // 逐塊讀取，避免 ReadLine 為無換行的輸出配置無上限的字串。
        var chars = new char[4097];
        int pending = 0;
        try
        {
            while (!token.IsCancellationRequested)
            {
                int read = await reader.ReadAsync(chars.AsMemory(pending, 4096), token);
                if (read == 0) break;
                int count = read + pending;
                pending = char.IsHighSurrogate(chars[count - 1]) ? 1 : 0;
                buffer.Append(new string(chars, 0, count - pending));
                if (pending != 0) chars[0] = chars[count - 1];
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            if (!token.IsCancellationRequested) _logger.LogWarning(ex, "讀取程序輸出失敗");
        }
    }

    private async Task ScheduleRetryTriggerAsync(
        IJobExecutionContext context,
        JobKey jobKey,
        int nextAttempt,
        string correlationId,
        int retryDelaySeconds)
    {
        try
        {
            var retryTrigger = TriggerBuilder.Create()
                .WithIdentity($"Retry_{jobKey.Group}_{jobKey.Name}_{Guid.NewGuid():N}", "SystemRetry")
                .ForJob(jobKey)
                .StartAt(_timeProvider.GetUtcNow().AddSeconds(retryDelaySeconds))
                .UsingJobData("TriggerReason", "Retry")
                .UsingJobData("RetryAttempt", nextAttempt.ToString())
                .UsingJobData("OriginalCorrelationId", correlationId)
                .WithSimpleSchedule(x => x.WithRepeatCount(0).WithMisfireHandlingInstructionFireNow())
                .Build();

            await context.Scheduler.ScheduleJob(retryTrigger);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "排程失敗重試觸發器時發生錯誤：{JobKey}, Attempt={Attempt}", jobKey, nextAttempt);
        }
    }

    private static async Task<string?> TerminateProcessTreeAsync(Process process)
    {
        if (process.HasExited)
        {
            return null;
        }

        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex)
        {
            return $"無法終止程序樹：{ex.Message}";
        }

        using var terminationCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await process.WaitForExitAsync(terminationCts.Token);
            return null;
        }
        catch (OperationCanceledException)
        {
            return "已送出終止訊號，但程序樹在 5 秒內仍未確認退出。";
        }
        catch (Exception ex)
        {
            return $"等待程序終止時發生錯誤：{ex.Message}";
        }
    }

    private Task SaveLog(int eventId, string correlation, string name, string group, DateTime fireTime, long runTime, bool isSuccess, int? exitCode, string? stdOut, string? stdErr, string? error)
    {
        var eventName = GetEventName(eventId);
        var logMessage = "排程事件 {EventName}({EventId}) Job={JobGroup}/{JobName} CorrelationId={CorrelationId} RunTimeMs={RunTimeMs} Success={IsSuccess} ExitCode={ExitCode}";
        if (!isSuccess || eventId is SchedulerEventIds.ActionFailed or SchedulerEventIds.ActionStopped or SchedulerEventIds.SkippedByConcurrency or SchedulerEventIds.SkippedByWeeklyInterval or SchedulerEventIds.ScheduleMissed or SchedulerEventIds.SkippedByMisfireGrace or SchedulerEventIds.SkippedByDisabled)
        {
            _logger.LogWarning(logMessage, eventName, eventId, group, name, correlation, runTime, isSuccess, exitCode);
        }
        else
        {
            _logger.LogInformation(logMessage, eventName, eventId, group, name, correlation, runTime, isSuccess, exitCode);
        }

        if (!string.IsNullOrWhiteSpace(error))
        {
            _logger.LogError("排程事件 {EventName}({EventId}) Job={JobGroup}/{JobName} Error={Error}", eventName, eventId, group, name, error);
        }

        if (!string.IsNullOrWhiteSpace(stdErr))
        {
            _logger.LogWarning("排程事件 {EventName}({EventId}) Job={JobGroup}/{JobName} STDERR:{NewLine}{StdErr}", eventName, eventId, group, name, Environment.NewLine, stdErr);
        }

        if (!string.IsNullOrWhiteSpace(stdOut))
        {
            _logger.LogInformation("排程事件 {EventName}({EventId}) Job={JobGroup}/{JobName} STDOUT:{NewLine}{StdOut}", eventName, eventId, group, name, Environment.NewLine, stdOut);
        }

        return _jobLogService.SaveAsync(eventId, correlation, name, group, fireTime, runTime, isSuccess, exitCode, stdOut, stdErr, error);
    }

    public static string GetEventName(int eventId)
    {
        return eventId switch
        {
            SchedulerEventIds.WorkStarted => nameof(SchedulerEventIds.WorkStarted),
            SchedulerEventIds.SchedulerTriggered => nameof(SchedulerEventIds.SchedulerTriggered),
            SchedulerEventIds.UserTriggered => nameof(SchedulerEventIds.UserTriggered),
            SchedulerEventIds.ProcessCreated => nameof(SchedulerEventIds.ProcessCreated),
            SchedulerEventIds.ActionStarted => nameof(SchedulerEventIds.ActionStarted),
            SchedulerEventIds.ActionCompleted => nameof(SchedulerEventIds.ActionCompleted),
            SchedulerEventIds.ActionFailed => nameof(SchedulerEventIds.ActionFailed),
            SchedulerEventIds.SkippedByConcurrency => nameof(SchedulerEventIds.SkippedByConcurrency),
            SchedulerEventIds.SkippedByWeeklyInterval => nameof(SchedulerEventIds.SkippedByWeeklyInterval),
            SchedulerEventIds.ActionStopped => nameof(SchedulerEventIds.ActionStopped),
            SchedulerEventIds.ScheduleMissed => nameof(SchedulerEventIds.ScheduleMissed),
            SchedulerEventIds.SkippedByMisfireGrace => nameof(SchedulerEventIds.SkippedByMisfireGrace),
            SchedulerEventIds.SkippedByDisabled => nameof(SchedulerEventIds.SkippedByDisabled),
            _ => "Unknown"
        };
    }

    private static Encoding ResolveOutputEncoding(string? configured)
    {
        try
        {
            if (string.Equals(configured, "UTF8", StringComparison.OrdinalIgnoreCase))
            {
                return Encoding.UTF8;
            }

            if (string.Equals(configured, "Big5", StringComparison.OrdinalIgnoreCase))
            {
                return Encoding.GetEncoding(950);
            }

            int codePage = System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage;
            return Encoding.GetEncoding(codePage > 0 ? codePage : 950);
        }
        catch
        {
            return Encoding.UTF8;
        }
    }
}
