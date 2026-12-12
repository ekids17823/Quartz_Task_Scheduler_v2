using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Scheduler.Api.Controllers;
using Scheduler.Api.Services;
using Scheduler.Core.Models;
using Scheduler.Ui.Services;
using Scheduler.Ui.ViewModels;
using Xunit;

namespace Scheduler.Tests;

[Collection("ApiIntegration")]
public sealed class WindowsTaskDisableTests
{
    private readonly HttpClient _client;

    public WindowsTaskDisableTests(JobsApiIntegrationFixture fixture)
    {
        _client = fixture.Client;
    }

    [Fact]
    public void A10_ComWindowsTaskDisabler_RejectsMicrosoftPaths_AndIsolatesFailures()
    {
        var disabler = new ComWindowsTaskDisabler(NullLogger<ComWindowsTaskDisabler>.Instance);
        string missingTask = $"\\QtsMissing_{Guid.NewGuid():N}";

        var response = disabler.DisableTasks(new[]
        {
            @"\Microsoft\Windows\Defrag\ScheduledDefrag",
            missingTask
        });

        Assert.Equal(0, response.SucceededCount);
        Assert.Equal(2, response.FailedCount);
        Assert.Equal(2, response.Results.Count);

        var msResult = response.Results[0];
        Assert.False(msResult.Success);
        Assert.Contains(@"\Microsoft\", msResult.Error);

        var missingResult = response.Results[1];
        Assert.False(missingResult.Success);
        Assert.False(string.IsNullOrWhiteSpace(missingResult.Error));
    }

    [Fact]
    public async Task A10_DisableEndpoint_ValidatesInput_IsolatesErrors_AndWritesNoAuditLogs()
    {
        var auditsBefore = await _client.GetFromJsonAsync<List<AuditLogEntry>>("/api/jobs/auditlogs?limit=200");
        int beforeCount = auditsBefore?.Count ?? 0;

        var emptyResp = await _client.PostAsJsonAsync("/api/windows-tasks/disable", new DisableWindowsTasksRequest());
        Assert.Equal(HttpStatusCode.BadRequest, emptyResp.StatusCode);

        var tooManyPaths = Enumerable.Range(1, WindowsTasksController.MaxConvertItems + 1)
            .Select(i => $"\\Task_{i}")
            .ToList();
        var overLimitResp = await _client.PostAsJsonAsync("/api/windows-tasks/disable", new DisableWindowsTasksRequest { Paths = tooManyPaths });
        Assert.Equal(HttpStatusCode.BadRequest, overLimitResp.StatusCode);

        var msOnlyResp = await _client.PostAsJsonAsync("/api/windows-tasks/disable", new DisableWindowsTasksRequest
        {
            Paths = { @"\Microsoft\Windows\SomeTask" }
        });
        msOnlyResp.EnsureSuccessStatusCode();
        var body = await msOnlyResp.Content.ReadFromJsonAsync<DisableWindowsTasksResponse>();
        Assert.NotNull(body);
        Assert.Equal(0, body!.SucceededCount);
        Assert.Equal(1, body.FailedCount);

        var fakeController = new WindowsTasksController(
            new FakeSource(),
            new FakeDisabler());
        var actionResult = fakeController.DisableLocalTasks(new DisableWindowsTasksRequest
        {
            Paths = { @"\App\JobOk", @"\App\JobDenied" }
        });
        var okObj = Assert.IsType<OkObjectResult>(actionResult.Result);
        var fakeBody = Assert.IsType<DisableWindowsTasksResponse>(okObj.Value);
        Assert.Equal(1, fakeBody.SucceededCount);
        Assert.Equal(1, fakeBody.FailedCount);
        Assert.True(fakeBody.Results[0].Success);
        Assert.False(fakeBody.Results[1].Success);
        Assert.Contains("權限", fakeBody.Results[1].Error);

        var auditsAfter = await _client.GetFromJsonAsync<List<AuditLogEntry>>("/api/jobs/auditlogs?limit=200");
        Assert.Equal(beforeCount, auditsAfter?.Count ?? 0);
    }

    [Fact]
    public async Task A10_WindowsImportViewModel_CallsDisableOnlyForImportedLocalJobsWhenChecked()
    {
        var calledPaths = new List<List<string>>();
        var handler = new StubHandler(async req =>
        {
            string url = req.RequestUri!.PathAndQuery;
            if (url.StartsWith("/api/jobs/import", StringComparison.OrdinalIgnoreCase))
            {
                return JsonOk(new JobImportResult
                {
                    ImportedCount = 1,
                    SkippedCount = 1,
                    FailedCount = 0,
                    ImportedJobs = { "Ops/TaskOne" },
                    Details =
                    {
                        new JobImportDetail { JobKey = "Ops/TaskOne", Action = "新增" },
                        new JobImportDetail { JobKey = "Ops/TaskOne", Action = "略過" }
                    }
                });
            }

            if (url.StartsWith("/api/windows-tasks/disable", StringComparison.OrdinalIgnoreCase))
            {
                var bodyJson = await req.Content!.ReadAsStringAsync();
                var parsed = JsonSerializer.Deserialize<DisableWindowsTasksRequest>(bodyJson, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                calledPaths.Add(parsed?.Paths ?? new List<string>());
                return JsonOk(new DisableWindowsTasksResponse
                {
                    SucceededCount = 1,
                    FailedCount = 0,
                    Results = { new DisableWindowsTaskItemResult { Path = @"\Ops\TaskOne", Success = true } }
                });
            }

            return JsonOk(new { });
        });

        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:5196/") };
        using var api = new SchedulerApiService(http);

        var notifiedMessages = new List<string>();
        var vm = new WindowsImportViewModel(api)
        {
            ShowMessageHandler = (msg, _) => notifiedMessages.Add(msg)
        };

        void SeedTwoPreviewItems()
        {
            vm.PreviewItems.Clear();
            vm.PreviewItems.Add(CreateSelectedPreviewItem(@"\Ops\TaskOne", "Ops", "TaskOne"));
            vm.PreviewItems.Add(CreateSelectedPreviewItem(@"\Ops\TaskSkipped", "Ops", "TaskOne"));
        }

        // 1. 預設不勾選：絕不呼叫 /disable
        Assert.False(vm.DisableOriginalWindowsTasks);
        Assert.True(vm.IsLocalSourceTabSelected);
        SeedTwoPreviewItems();
        await vm.ExecuteImportCommand.ExecuteAsync(null);
        Assert.Empty(calledPaths);
        Assert.DoesNotContain("停用結果", notifiedMessages.Last());

        // 2. 切到 XML 分頁即使勾選也不呼叫 /disable
        vm.SelectedSourceTabIndex = 1;
        Assert.False(vm.IsLocalSourceTabSelected);
        vm.DisableOriginalWindowsTasks = true;
        SeedTwoPreviewItems();
        await vm.ExecuteImportCommand.ExecuteAsync(null);
        Assert.Empty(calledPaths);

        // 3. 本機分頁 + 勾選：僅針對真正匯入成功的項目 (\Ops\TaskOne) 呼叫 /disable，並顯示兩段結果
        vm.SelectedSourceTabIndex = 0;
        Assert.True(vm.IsLocalSourceTabSelected);
        SeedTwoPreviewItems();
        await vm.ExecuteImportCommand.ExecuteAsync(null);

        var disableBatch = Assert.Single(calledPaths);
        Assert.Equal(new[] { @"\Ops\TaskOne" }, disableBatch);
        Assert.Equal("TaskOne", vm.SingleImportedJob?.JobName);
        string summary = notifiedMessages.Last();
        Assert.Contains("匯入結果：成功 1 筆，略過 1 筆，失敗 0 筆", summary);
        Assert.Contains("停用結果：成功 1 筆，失敗 0 筆", summary);
    }

    [Fact]
    [Trait("Category", "Local")]
    public void A10_ComWindowsTaskDisabler_LocalTask_OnlyChangesEnabledElement()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string taskName = $"QtsA10Test_{Guid.NewGuid():N}";
        string taskPath = "\\" + taskName;

        try
        {
            RunPowerShell($@"
$action = New-ScheduledTaskAction -Execute 'cmd.exe' -Argument '/c exit 0'
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
Register-ScheduledTask -TaskName '{taskName}' -Action $action -Settings $settings -Force | Out-Null
");

            string beforeXml = ExportTaskXml(taskName);
            Assert.False(string.IsNullOrWhiteSpace(beforeXml));

            var disabler = new ComWindowsTaskDisabler(NullLogger<ComWindowsTaskDisabler>.Instance);
            var disableResult = disabler.DisableTasks(new[] { taskPath });

            Assert.Equal(1, disableResult.SucceededCount);
            Assert.Equal(0, disableResult.FailedCount);
            Assert.True(disableResult.Results[0].Success);

            string afterXml = ExportTaskXml(taskName);
            Assert.Equal("false", ExtractEnabledValue(afterXml), ignoreCase: true);

            // 移除 <Settings>/<Enabled> 節點後兩份 XML 結構與內容必須完全一致
            Assert.Equal(NormalizeXmlWithoutEnabled(beforeXml), NormalizeXmlWithoutEnabled(afterXml));
        }
        finally
        {
            RunPowerShell($@"
if (Get-ScheduledTask -TaskName '{taskName}' -ErrorAction SilentlyContinue) {{
    Unregister-ScheduledTask -TaskName '{taskName}' -Confirm:$false
}}
");
        }
    }

    private static string ExportTaskXml(string taskName)
    {
        return RunPowerShell($"Export-ScheduledTask -TaskName '{taskName}'");
    }

    private static string? ExtractEnabledValue(string xml)
    {
        var doc = XDocument.Parse(xml);
        return doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Enabled")?.Value;
    }

    private static string NormalizeXmlWithoutEnabled(string xml)
    {
        var doc = XDocument.Parse(xml);
        foreach (var node in doc.Descendants().Where(e => e.Name.LocalName == "Enabled").ToList())
        {
            node.Remove();
        }
        return doc.ToString(SaveOptions.DisableFormatting);
    }

    private static string RunPowerShell(string script)
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes("$ErrorActionPreference='Stop'; " + script));
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -NonInteractive -EncodedCommand {encoded}",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        using var proc = Process.Start(psi)!;
        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit(15000);
        if (proc.ExitCode != 0)
        {
            throw new InvalidOperationException($"PowerShell failed (exit={proc.ExitCode}): {stderr}");
        }
        return stdout;
    }

    private static WindowsImportPreviewItemViewModel CreateSelectedPreviewItem(string sourcePath, string group, string name)
    {
        var conversion = new WindowsTaskConversion
        {
            SourcePath = sourcePath,
            Status = "Full",
            Request = new ScheduleRequest
            {
                JobGroup = group,
                JobName = name,
                FileName = "cmd.exe",
                Arguments = "/c echo ok",
                IsHidden = true
            }
        };
        var item = new WindowsImportPreviewItemViewModel(conversion);
        item.IsSelected = true;
        return item;
    }

    private static HttpResponseMessage JsonOk<T>(T value)
    {
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json")
        };
    }

    private sealed class FakeSource : IWindowsTaskSource
    {
        public LocalWindowsTasksResponse ListTasks(bool includeMicrosoft) => new();
        public IReadOnlyList<(string Path, string? Xml, string? Error)> ReadTasksXml(IReadOnlyList<string> paths)
            => Array.Empty<(string, string?, string?)>();
    }

    private sealed class FakeDisabler : IWindowsTaskDisabler
    {
        public DisableWindowsTasksResponse DisableTasks(IReadOnlyList<string> paths)
        {
            var resp = new DisableWindowsTasksResponse();
            foreach (var p in paths)
            {
                if (p.Contains("Denied", StringComparison.OrdinalIgnoreCase))
                {
                    resp.FailedCount++;
                    resp.Results.Add(new DisableWindowsTaskItemResult { Path = p, Success = false, Error = "權限不足" });
                }
                else
                {
                    resp.SucceededCount++;
                    resp.Results.Add(new DisableWindowsTaskItemResult { Path = p, Success = true });
                }
            }
            return resp;
        }
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> _responder;
        public StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> responder) => _responder = responder;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => _responder(request);
    }
}
