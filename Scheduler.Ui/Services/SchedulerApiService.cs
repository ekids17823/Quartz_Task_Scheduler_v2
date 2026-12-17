using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using System.Collections.Generic;
using System;
using Scheduler.Core.Models;
using System.Threading;

namespace Scheduler.Ui.Services;

public class SchedulerApiService : IDisposable
{
    private readonly HttpClient _httpClient;
    public string BaseUrl => _httpClient.BaseAddress?.AbsoluteUri ?? "Unknown";
    internal InstanceInfo? Instance { get; private set; }
    internal event Action? InstanceChanged;
    private int _revision;
    internal bool JobsOffline { get; private set; }
    internal event Action<bool>? JobsAvailabilityChanged;

    internal void SetJobsOffline(bool offline)
    {
        if (JobsOffline == offline) return;
        JobsOffline = offline;
        JobsAvailabilityChanged?.Invoke(offline);
    }

    internal void SetInstance(InstanceInfo? instance)
    {
        _revision++;
        if (Instance == instance) return;
        Instance = instance;
        InstanceChanged?.Invoke();
    }

    internal async Task RefreshInstanceAsync()
    {
        var revision = _revision;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var response = await _httpClient.GetAsync("api/admin/instance", timeout.Token);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                if (revision == _revision) SetInstance(null);
                return;
            }
            response.EnsureSuccessStatusCode();
            var info = await response.Content.ReadFromJsonAsync<InstanceInfo>(cancellationToken: timeout.Token);
            if (revision == _revision && info != null && !string.IsNullOrWhiteSpace(info.EffectiveDisplayName)
                && Core.Constants.InstanceColors.Palette.ContainsKey(info.AccentColor ?? ""))
                SetInstance(info);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException
            or System.Text.Json.JsonException or ObjectDisposedException)
        {
            // Preserve the last successful response while offline.
        }
    }

    private string _titleSuffix = "";
    private event Action? TitleChanged;

    internal void SetTitleSuffix(string suffix)
    {
        if (_titleSuffix == suffix) return;
        _titleSuffix = suffix;
        TitleChanged?.Invoke();
    }

    internal void TrackWindow(System.Windows.Window window, string caption, Action? changed = null)
    {
        void Update()
        {
            if (changed == null) window.Title = FormatWindowTitle(caption);
            else changed();
            var brush = Instance == null ? null : InstanceVisuals.BrushFor(Instance.AccentColor);
            window.TaskbarItemInfo ??= new();
            window.TaskbarItemInfo.Overlay = brush == null ? null : InstanceVisuals.Overlay(brush);
            if (window is MainWindow main) main.UpdateIdentity(Instance?.EffectiveDisplayName, brush);
        }

        if (Owner?.IsLoaded == true && window != Owner && window.Owner == null) window.Owner = Owner;
        Update();
        InstanceChanged += Update;
        TitleChanged += Update;
        window.Closed += (_, _) =>
        {
            InstanceChanged -= Update;
            TitleChanged -= Update;
        };
    }

    public string FormatWindowTitle(string caption)
    {
        if (Instance != null) return $"{Instance.EffectiveDisplayName}{_titleSuffix} — {caption}";
        var endpoint = _httpClient.BaseAddress;
        return endpoint == null ? caption : $"{endpoint.Port} · {endpoint.Host} — {caption}";
    }

    internal bool IsDefaultConnection { get; init; } = true;
    internal MainWindow? Owner { get; set; }
    public bool IsLocalApi => LocalApiUrlHelper.IsLocalAddress(BaseUrl);

    public SchedulerApiService() : this((string?)null)
    {
    }

    internal SchedulerApiService(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    public SchedulerApiService(string? baseUrlOverride)
    {
        string url = "http://127.0.0.1:5196/";
        if (!string.IsNullOrWhiteSpace(baseUrlOverride))
        {
            url = baseUrlOverride.Trim();
            if (!url.EndsWith("/")) url += "/";
        }
        else
        {
            var jsonPath = System.IO.Path.Combine(System.AppDomain.CurrentDomain.BaseDirectory, "appsettings.json");
            if (System.IO.File.Exists(jsonPath))
            {
                try
                {
                    var json = System.IO.File.ReadAllText(jsonPath);
                    using var doc = System.Text.Json.JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("SchedulerApi", out var apiEl) && apiEl.TryGetProperty("BaseUrl", out var urlEl))
                    {
                        string? parsedUrl = urlEl.GetString();
                        if (!string.IsNullOrWhiteSpace(parsedUrl))
                        {
                            url = parsedUrl;
                            if (!url.EndsWith("/")) url += "/";
                        }
                    }
                }
                catch { } // fallback to default
            }
        }

        var handler = new HttpClientHandler { UseProxy = false };
        _httpClient = new HttpClient(handler)
        {
            BaseAddress = new System.Uri(url),
            Timeout = TimeSpan.FromSeconds(15)
        };
        // 附上客戶端使用者與機器資訊標頭（僅供稽核紀錄追查參考，非安全驗證機制）
        _httpClient.DefaultRequestHeaders.TryAddWithoutValidation(
            "X-Client-User",
            $"{Environment.UserDomainName}\\{Environment.UserName}");
        _httpClient.DefaultRequestHeaders.TryAddWithoutValidation(
            "X-Client-Machine",
            Environment.MachineName);
    }

    public async Task<List<JobInfo>> GetAllJobsAsync()
    {
        return await GetAllJobsAsync(CancellationToken.None);
    }

    public async Task<List<JobInfo>> GetAllJobsAsync(CancellationToken cancellationToken)
    {
        return await _httpClient.GetFromJsonAsync<List<JobInfo>>("api/jobs", cancellationToken) ?? new List<JobInfo>();
    }

    public async Task<ApiHealthInfo> CheckHealthAsync(CancellationToken cancellationToken)
    {
        using var response = await _httpClient.GetAsync("api/health", HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        await EnsureSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<ApiHealthInfo>(cancellationToken: cancellationToken)
            ?? throw new HttpRequestException("API health check returned an empty response.");
    }

    public async Task CreateJobAsync(ScheduleRequest request, bool isCreateMode = false)
    {
        var path = isCreateMode ? "api/jobs?mode=create" : "api/jobs";
        using var response = await _httpClient.PostAsJsonAsync(path, request);
        await EnsureSuccessAsync(response);
    }

    public async Task<JobInfo> RenameJobAsync(string oldGroup, string oldName, string newGroup, string newName)
    {
        using var response = await _httpClient.PostAsJsonAsync(
            $"{BuildJobPath(oldGroup, oldName)}/rename",
            new RenameJobRequest { NewGroup = newGroup, NewName = newName });
        await EnsureSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<JobInfo>()
            ?? throw new HttpRequestException("API rename response was empty.");
    }

    public async Task<RenameGroupResponse> RenameGroupAsync(string oldGroup, string newGroup, bool dryRun)
    {
        using var response = await _httpClient.PostAsJsonAsync(
            "api/jobs/groups/rename",
            new RenameGroupRequest { OldGroup = oldGroup, NewGroup = newGroup, DryRun = dryRun });

        if (response.StatusCode == System.Net.HttpStatusCode.Conflict || response.StatusCode == System.Net.HttpStatusCode.BadRequest)
        {
            try
            {
                var body = await response.Content.ReadFromJsonAsync<RenameGroupResponse>();
                if (body != null && body.Failed.Count > 0)
                {
                    return body;
                }
            }
            catch
            {
            }
        }

        await EnsureSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<RenameGroupResponse>() ?? new RenameGroupResponse();
    }

    public async Task TriggerJobAsync(string group, string name)
    {
        using var response = await _httpClient.PostAsync($"{BuildJobPath(group, name)}/trigger", null);
        await EnsureSuccessAsync(response);
    }

    public async Task PauseJobAsync(string group, string name)
    {
        using var response = await _httpClient.PostAsync($"{BuildJobPath(group, name)}/pause", null);
        await EnsureSuccessAsync(response);
    }

    public async Task ResumeJobAsync(string group, string name)
    {
        using var response = await _httpClient.PostAsync($"{BuildJobPath(group, name)}/resume", null);
        await EnsureSuccessAsync(response);
    }

    public async Task DeleteJobAsync(string group, string name)
    {
        using var response = await _httpClient.DeleteAsync(BuildJobPath(group, name));
        await EnsureSuccessAsync(response);
    }

    public async Task<JobExportPackage> ExportJobsAsync()
    {
        return await _httpClient.GetFromJsonAsync<JobExportPackage>("api/jobs/export") ?? new JobExportPackage();
    }

    public async Task<JobExportPackage> ExportJobAsync(string group, string name)
    {
        return await _httpClient.GetFromJsonAsync<JobExportPackage>($"{BuildJobPath(group, name)}/export") ?? new JobExportPackage();
    }

    public async Task<JobImportResult> ImportJobsAsync(JobExportPackage package, string mode = "overwrite", bool dryRun = false)
    {
        var url = $"api/jobs/import?mode={Uri.EscapeDataString(mode)}&dryRun={(dryRun ? "true" : "false")}";
        using var response = await _httpClient.PostAsJsonAsync(url, package);
        await EnsureSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<JobImportResult>() ?? new JobImportResult();
    }

    public async Task<LocalWindowsTasksResponse> GetLocalWindowsTasksAsync(bool includeMicrosoft = false)
    {
        var url = $"api/windows-tasks?includeMicrosoft={(includeMicrosoft ? "true" : "false")}";
        return await _httpClient.GetFromJsonAsync<LocalWindowsTasksResponse>(url) ?? new LocalWindowsTasksResponse();
    }

    public async Task<List<WindowsTaskConversion>> ConvertWindowsTasksAsync(List<WindowsTaskConvertItem> items)
    {
        using var response = await _httpClient.PostAsJsonAsync("api/windows-tasks/convert", items);
        await EnsureSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<List<WindowsTaskConversion>>() ?? new List<WindowsTaskConversion>();
    }

    public async Task<List<WindowsTaskConversion>> ConvertLocalWindowsTasksAsync(List<string> paths)
    {
        using var response = await _httpClient.PostAsJsonAsync("api/windows-tasks/convert-local", new ConvertLocalWindowsTasksRequest { Paths = paths });
        await EnsureSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<List<WindowsTaskConversion>>() ?? new List<WindowsTaskConversion>();
    }

    public async Task<DisableWindowsTasksResponse> DisableLocalWindowsTasksAsync(List<string> paths)
    {
        using var response = await _httpClient.PostAsJsonAsync("api/windows-tasks/disable", new DisableWindowsTasksRequest { Paths = paths });
        await EnsureSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<DisableWindowsTasksResponse>() ?? new DisableWindowsTasksResponse();
    }

    public async Task<TriggerPreviewResponse> PreviewTriggerAsync(TriggerPreviewRequest request)
    {
        using var response = await _httpClient.PostAsJsonAsync("api/triggers/preview", request);
        await EnsureSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<TriggerPreviewResponse>() ?? new TriggerPreviewResponse();
    }

    public async Task InterruptJobAsync(string group, string name)
    {
        using var response = await _httpClient.PostAsync($"{BuildJobPath(group, name)}/interrupt", null);
        await EnsureSuccessAsync(response);
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var body = await response.Content.ReadAsStringAsync();
        if (string.IsNullOrWhiteSpace(body))
        {
            body = response.ReasonPhrase ?? "API 回傳錯誤。";
        }

        throw new HttpRequestException($"API 錯誤 ({(int)response.StatusCode} {response.StatusCode}): {body}");
    }

    public async Task<List<JobLogEntry>> GetJobLogsAsync(
        string group,
        string name,
        DateTime? fromUtc = null,
        DateTime? toUtc = null)
    {
        var queryParts = new List<string>();
        if (fromUtc.HasValue)
        {
            queryParts.Add($"from={Uri.EscapeDataString(fromUtc.Value.ToUniversalTime().ToString("O"))}");
        }
        if (toUtc.HasValue)
        {
            queryParts.Add($"to={Uri.EscapeDataString(toUtc.Value.ToUniversalTime().ToString("O"))}");
        }

        string path = $"{BuildJobPath(group, name)}/logs";
        if (queryParts.Count > 0)
        {
            path += "?" + string.Join("&", queryParts);
        }

        return await _httpClient.GetFromJsonAsync<List<JobLogEntry>>(path) ?? throw new HttpRequestException();
    }

    public async Task<List<JobLogEntry>> QueryLogsAsync(
        DateTime? fromUtc,
        DateTime? toUtc,
        IEnumerable<int>? eventIds = null,
        string? group = null,
        string? name = null,
        bool onlyResults = true,
        int limit = 200,
        int offset = 0,
        CancellationToken cancellationToken = default)
    {
        var queryParts = new List<string>
        {
            $"onlyResults={(onlyResults ? "true" : "false")}",
            $"limit={limit}",
            $"offset={offset}"
        };

        if (fromUtc.HasValue)
        {
            queryParts.Add($"fromUtc={Uri.EscapeDataString(fromUtc.Value.ToUniversalTime().ToString("O"))}");
        }
        if (toUtc.HasValue)
        {
            queryParts.Add($"toUtc={Uri.EscapeDataString(toUtc.Value.ToUniversalTime().ToString("O"))}");
        }
        if (eventIds != null)
        {
            var idList = eventIds.Distinct().ToList();
            if (idList.Count > 0)
            {
                queryParts.Add($"eventIds={Uri.EscapeDataString(string.Join(",", idList))}");
            }
        }
        if (!string.IsNullOrWhiteSpace(group))
        {
            queryParts.Add($"group={Uri.EscapeDataString(group.Trim())}");
        }
        if (!string.IsNullOrWhiteSpace(name))
        {
            queryParts.Add($"name={Uri.EscapeDataString(name.Trim())}");
        }

        string path = "api/logs?" + string.Join("&", queryParts);
        using var response = await _httpClient.GetAsync(path, cancellationToken);
        await EnsureSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<List<JobLogEntry>>(cancellationToken: cancellationToken)
            ?? throw new HttpRequestException();
    }

    public async Task<JobLogOutputDto> GetJobLogOutputStrictAsync(string group, string name, long logId)
    {
        using var response = await _httpClient.GetAsync($"{BuildJobPath(group, name)}/logs/{logId}/output");
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return new JobLogOutputDto();
        }

        await EnsureSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<JobLogOutputDto>() ?? new JobLogOutputDto();
    }

    public async Task<JobLogOutputDto?> GetJobLogOutputAsync(string group, string name, long logId)
    {
        try
        {
            return await GetJobLogOutputStrictAsync(group, name, logId);
        }
        catch
        {
            return null;
        }
    }

    public async Task<List<AuditLogEntry>> GetAuditLogsAsync(DateTime? fromUtc = null, DateTime? toUtc = null)
    {
        var queryParts = new List<string>();
        if (fromUtc.HasValue)
        {
            queryParts.Add($"from={Uri.EscapeDataString(fromUtc.Value.ToUniversalTime().ToString("O"))}");
        }

        if (toUtc.HasValue)
        {
            queryParts.Add($"to={Uri.EscapeDataString(toUtc.Value.ToUniversalTime().ToString("O"))}");
        }

        string path = queryParts.Count > 0
            ? "api/jobs/auditlogs?" + string.Join("&", queryParts)
            : "api/jobs/auditlogs";
        using var response = await _httpClient.GetAsync(path);
        await EnsureSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<List<AuditLogEntry>>() ?? new List<AuditLogEntry>();
    }

    public async Task<UpcomingScheduleResponse> GetUpcomingScheduleAsync(int hours = 24, CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient.GetAsync($"api/schedule/upcoming?hours={hours}", cancellationToken);
        await EnsureSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<UpcomingScheduleResponse>(cancellationToken: cancellationToken)
            ?? new UpcomingScheduleResponse();
    }

    internal async Task UpdateInstanceAsync(InstanceUpdate update)
    {
        using var response = await _httpClient.PutAsJsonAsync("api/admin/instance", update);
        await EnsureSuccessAsync(response);
        var instance = await response.Content.ReadFromJsonAsync<InstanceInfo>();
        if (instance == null || string.IsNullOrWhiteSpace(instance.EffectiveDisplayName)
            || !Core.Constants.InstanceColors.Palette.ContainsKey(instance.AccentColor ?? ""))
            throw new HttpRequestException("無法取得 API 識別資料。");
        SetInstance(instance);
    }

    public async Task<SystemStatusDto> GetSystemStatusAsync(CancellationToken cancellationToken = default)
    {
        var revision = _revision;
        using var response = await _httpClient.GetAsync("api/admin/status", cancellationToken);
        await EnsureSuccessAsync(response);
        var status = await response.Content.ReadFromJsonAsync<SystemStatusDto>(cancellationToken: cancellationToken)
            ?? new SystemStatusDto();
        if (revision == _revision)
            SetInstance(!string.IsNullOrWhiteSpace(status.EffectiveDisplayName)
                && Core.Constants.InstanceColors.Palette.ContainsKey(status.AccentColor ?? "")
                ? new InstanceInfo(status.InstanceId, status.DisplayName, status.AccentColor!, status.EffectiveDisplayName)
                : null);
        if (!string.IsNullOrWhiteSpace(status.ExecutablePath) && LocalApiUrlHelper.IsLoopbackAddress(BaseUrl))
        {
            ReportedExecutablePath = status.ExecutablePath.Trim();
            ReportedExecutablePathChanged?.Invoke(ReportedExecutablePath);
        }
        return status;
    }

    internal string? ReportedExecutablePath { get; private set; }
    internal event Action<string>? ReportedExecutablePathChanged;

    public async Task BackupDatabaseAsync(CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient.PostAsync("api/admin/backup", null, cancellationToken);
        await EnsureSuccessAsync(response);
    }

    private static string BuildJobPath(string group, string name)
    {
        return $"api/jobs/{Uri.EscapeDataString(group)}/{Uri.EscapeDataString(name)}";
    }

    public void Dispose()
    {
        _revision++;
        _httpClient.Dispose();
    }
}
