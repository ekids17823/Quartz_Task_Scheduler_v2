using System.Runtime.InteropServices;
using Scheduler.Core.Models;

namespace Scheduler.Api.Services;

public interface IWindowsTaskSource
{
    LocalWindowsTasksResponse ListTasks(bool includeMicrosoft);
    IReadOnlyList<(string Path, string? Xml, string? Error)> ReadTasksXml(IReadOnlyList<string> paths);
}

public interface IWindowsTaskDisabler
{
    DisableWindowsTasksResponse DisableTasks(IReadOnlyList<string> paths);
}

/// <summary>
/// 透過 Windows Task Scheduler COM (Schedule.Service) 唯讀讀取本機工作清單與 XML。
/// 本類別只進行查詢與讀取，絕不修改、停用或刪除任何 Windows 工作。
/// </summary>
public sealed class ComWindowsTaskSource : IWindowsTaskSource
{
    public LocalWindowsTasksResponse ListTasks(bool includeMicrosoft)
    {
        var response = new LocalWindowsTasksResponse();
        if (!OperatingSystem.IsWindows())
        {
            response.SkippedFolders.Add("非 Windows 作業系統");
            return response;
        }

        var comType = Type.GetTypeFromProgID("Schedule.Service");
        if (comType == null)
        {
            response.SkippedFolders.Add("無法載入 Schedule.Service COM 元件");
            return response;
        }

        dynamic? service = null;
        try
        {
            service = Activator.CreateInstance(comType);
            if (service == null)
            {
                response.SkippedFolders.Add("無法建立 Schedule.Service COM 實例");
                return response;
            }

            service.Connect();
            dynamic rootFolder = service.GetFolder("\\");
            try
            {
                TraverseFolder(rootFolder, includeMicrosoft, response);
            }
            finally
            {
                ReleaseCom(rootFolder);
            }
        }
        finally
        {
            ReleaseCom(service);
        }

        return response;
    }

    public IReadOnlyList<(string Path, string? Xml, string? Error)> ReadTasksXml(IReadOnlyList<string> paths)
    {
        var results = new List<(string Path, string? Xml, string? Error)>();
        if (!OperatingSystem.IsWindows())
        {
            foreach (var p in paths)
            {
                results.Add((p, null, "非 Windows 作業系統"));
            }
            return results;
        }

        var comType = Type.GetTypeFromProgID("Schedule.Service");
        if (comType == null)
        {
            foreach (var p in paths)
            {
                results.Add((p, null, "無法載入 Schedule.Service COM 元件"));
            }
            return results;
        }

        dynamic? service = null;
        try
        {
            service = Activator.CreateInstance(comType);
            if (service == null)
            {
                foreach (var p in paths)
                {
                    results.Add((p, null, "無法建立 Schedule.Service COM 實例"));
                }
                return results;
            }

            service.Connect();

            foreach (var rawPath in paths)
            {
                var normalized = NormalizeTaskPath(rawPath);
                var lastSlash = normalized.LastIndexOf('\\');
                var folderPath = lastSlash <= 0 ? "\\" : normalized[..lastSlash];
                var taskName = lastSlash < 0 ? normalized : normalized[(lastSlash + 1)..];

                dynamic? folder = null;
                dynamic? task = null;
                try
                {
                    folder = service.GetFolder(folderPath);
                    task = folder.GetTask(taskName);
                    string xml = (string)task.Xml;
                    results.Add((normalized, xml, null));
                }
                catch (Exception ex)
                {
                    results.Add((normalized, null, $"無法讀取本機工作「{normalized}」：{ex.Message}"));
                }
                finally
                {
                    ReleaseCom(task);
                    ReleaseCom(folder);
                }
            }
        }
        finally
        {
            ReleaseCom(service);
        }

        return results;
    }

    private static void TraverseFolder(dynamic folder, bool includeMicrosoft, LocalWindowsTasksResponse response)
    {
        string folderPath;
        try
        {
            folderPath = (string)folder.Path;
        }
        catch
        {
            folderPath = "\\";
        }

        if (!includeMicrosoft && IsMicrosoftFolder(folderPath))
        {
            return;
        }

        dynamic? tasks = null;
        try
        {
            tasks = folder.GetTasks(1); // 1 = TASK_ENUM_HIDDEN（包含隱藏工作，僅讀取）
            foreach (dynamic task in tasks)
            {
                try
                {
                    string path = (string)task.Path;
                    string name = (string)task.Name;
                    int rawState = (int)task.State;
                    DateTime? lastRun = ParseComDate(task.LastRunTime);
                    DateTime? nextRun = ParseComDate(task.NextRunTime);

                    response.Tasks.Add(new LocalWindowsTaskSummary
                    {
                        Path = path,
                        Name = name,
                        State = MapTaskState(rawState),
                        LastRunTime = lastRun,
                        NextRunTime = nextRun
                    });
                }
                catch
                {
                }
                finally
                {
                    ReleaseCom(task);
                }
            }
        }
        catch
        {
            response.SkippedFolders.Add(folderPath);
        }
        finally
        {
            ReleaseCom(tasks);
        }

        dynamic? subFolders = null;
        try
        {
            subFolders = folder.GetFolders(0);
            foreach (dynamic sub in subFolders)
            {
                try
                {
                    string subPath = (string)sub.Path;
                    if (!includeMicrosoft && IsMicrosoftFolder(subPath))
                    {
                        continue;
                    }

                    TraverseFolder(sub, includeMicrosoft, response);
                }
                catch
                {
                }
                finally
                {
                    ReleaseCom(sub);
                }
            }
        }
        catch
        {
            if (!response.SkippedFolders.Contains(folderPath, StringComparer.OrdinalIgnoreCase))
            {
                response.SkippedFolders.Add(folderPath);
            }
        }
        finally
        {
            ReleaseCom(subFolders);
        }
    }

    private static bool IsMicrosoftFolder(string folderPath)
    {
        return string.Equals(folderPath, "\\Microsoft", StringComparison.OrdinalIgnoreCase)
            || folderPath.StartsWith("\\Microsoft\\", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeTaskPath(string rawPath)
    {
        var trimmed = (rawPath ?? string.Empty).Replace('/', '\\').Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return "\\";
        }
        return trimmed.StartsWith('\\') ? trimmed : "\\" + trimmed;
    }

    private static string MapTaskState(int state) => state switch
    {
        1 => "已停用",
        2 => "已排入佇列",
        3 => "就緒",
        4 => "執行中",
        _ => "未知"
    };

    private static DateTime? ParseComDate(object? raw)
    {
        if (raw is DateTime dt && dt.Year >= 1970)
        {
            return dt;
        }
        return null;
    }

    private static void ReleaseCom(object? comObj)
    {
        if (comObj != null && Marshal.IsComObject(comObj))
        {
            try
            {
                Marshal.FinalReleaseComObject(comObj);
            }
            catch
            {
            }
        }
    }
}

/// <summary>
/// 透過 Schedule.Service COM 停用已匯入的原 Windows 工作（僅變更 Enabled = false，絕不刪除或改動其他設定）。
/// </summary>
public sealed class ComWindowsTaskDisabler : IWindowsTaskDisabler
{
    private readonly ILogger<ComWindowsTaskDisabler> _logger;

    public ComWindowsTaskDisabler(ILogger<ComWindowsTaskDisabler> logger)
    {
        _logger = logger;
    }

    public DisableWindowsTasksResponse DisableTasks(IReadOnlyList<string> paths)
    {
        var response = new DisableWindowsTasksResponse();
        if (paths == null || paths.Count == 0)
        {
            return response;
        }

        if (!OperatingSystem.IsWindows())
        {
            foreach (var raw in paths)
            {
                var path = NormalizePath(raw);
                response.Results.Add(new DisableWindowsTaskItemResult { Path = path, Success = false, Error = "非 Windows 作業系統" });
                response.FailedCount++;
                _logger.LogWarning("[Windows工作停用] Path={Path}, Success=False, Error=非 Windows 作業系統", path);
            }
            return response;
        }

        dynamic? service = null;
        string? initError = null;
        try
        {
            foreach (var rawPath in paths)
            {
                var normalized = NormalizePath(rawPath);
                if (IsMicrosoftPath(normalized))
                {
                    const string err = "系統資料夾 \\Microsoft\\ 下的工作不可停用。";
                    response.Results.Add(new DisableWindowsTaskItemResult { Path = normalized, Success = false, Error = err });
                    response.FailedCount++;
                    _logger.LogWarning("[Windows工作停用] Path={Path}, Success=False, Error={Error}", normalized, err);
                    continue;
                }

                if (service == null && initError == null)
                {
                    var comType = Type.GetTypeFromProgID("Schedule.Service");
                    if (comType == null)
                    {
                        initError = "無法載入 Schedule.Service COM 元件";
                    }
                    else
                    {
                        service = Activator.CreateInstance(comType);
                        if (service == null)
                        {
                            initError = "無法建立 Schedule.Service COM 實例";
                        }
                        else
                        {
                            service.Connect();
                        }
                    }
                }

                if (initError != null || service is not object activeServiceObj)
                {
                    string err = initError ?? "無法連線至工作排程器服務";
                    response.Results.Add(new DisableWindowsTaskItemResult { Path = normalized, Success = false, Error = err });
                    response.FailedCount++;
                    _logger.LogWarning("[Windows工作停用] Path={Path}, Success=False, Error={Error}", normalized, err);
                    continue;
                }

                dynamic activeService = activeServiceObj;
                var lastSlash = normalized.LastIndexOf('\\');
                var folderPath = lastSlash <= 0 ? "\\" : normalized[..lastSlash];
                var taskName = lastSlash < 0 ? normalized : normalized[(lastSlash + 1)..];
                if (string.IsNullOrWhiteSpace(taskName))
                {
                    const string err = "工作路徑格式無效。";
                    response.Results.Add(new DisableWindowsTaskItemResult { Path = normalized, Success = false, Error = err });
                    response.FailedCount++;
                    _logger.LogWarning("[Windows工作停用] Path={Path}, Success=False, Error={Error}", normalized, err);
                    continue;
                }

                dynamic? folder = null;
                dynamic? task = null;
                try
                {
                    folder = activeService.GetFolder(folderPath);
                    if (folder == null)
                    {
                        throw new InvalidOperationException($"找不到工作資料夾「{folderPath}」。");
                    }

                    task = folder.GetTask(taskName);
                    if (task == null)
                    {
                        throw new InvalidOperationException($"找不到工作「{normalized}」。");
                    }

                    task.Enabled = false;
                    response.Results.Add(new DisableWindowsTaskItemResult { Path = normalized, Success = true });
                    response.SucceededCount++;
                    _logger.LogInformation("[Windows工作停用] Path={Path}, Success=True", normalized);
                }
                catch (UnauthorizedAccessException ex)
                {
                    string err = $"權限不足：{ex.Message}";
                    response.Results.Add(new DisableWindowsTaskItemResult { Path = normalized, Success = false, Error = err });
                    response.FailedCount++;
                    _logger.LogWarning(ex, "[Windows工作停用] Path={Path}, Success=False, Error={Error}", normalized, err);
                }
                catch (COMException ex) when (ex.HResult == unchecked((int)0x80070005))
                {
                    const string err = "權限不足（需要系統管理員或原工作擁有者權限）。";
                    response.Results.Add(new DisableWindowsTaskItemResult { Path = normalized, Success = false, Error = err });
                    response.FailedCount++;
                    _logger.LogWarning(ex, "[Windows工作停用] Path={Path}, Success=False, Error={Error}", normalized, err);
                }
                catch (Exception ex)
                {
                    response.Results.Add(new DisableWindowsTaskItemResult { Path = normalized, Success = false, Error = ex.Message });
                    response.FailedCount++;
                    _logger.LogWarning(ex, "[Windows工作停用] Path={Path}, Success=False, Error={Error}", normalized, ex.Message);
                }
                finally
                {
                    ReleaseCom(task);
                    ReleaseCom(folder);
                }
            }
        }
        finally
        {
            ReleaseCom(service);
        }

        return response;
    }

    internal static bool IsMicrosoftPath(string normalizedPath)
    {
        return string.Equals(normalizedPath, "\\Microsoft", StringComparison.OrdinalIgnoreCase)
            || normalizedPath.StartsWith("\\Microsoft\\", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizePath(string rawPath)
    {
        var trimmed = (rawPath ?? string.Empty).Replace('/', '\\').Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return "\\";
        }
        return trimmed.StartsWith('\\') ? trimmed : "\\" + trimmed;
    }

    private static void ReleaseCom(object? comObj)
    {
        if (comObj != null && Marshal.IsComObject(comObj))
        {
            try
            {
                Marshal.FinalReleaseComObject(comObj);
            }
            catch
            {
            }
        }
    }
}
