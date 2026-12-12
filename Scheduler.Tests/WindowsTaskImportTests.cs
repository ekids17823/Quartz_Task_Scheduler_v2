using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Quartz;
using Quartz.Spi;
using Scheduler.Api.Services;
using Scheduler.Core.Models;
using Scheduler.Core.Services;
using Scheduler.Ui.ViewModels;
using Xunit;

namespace Scheduler.Tests;

[Collection("ApiIntegration")]
public sealed class WindowsTaskImportTests
{
    private readonly JobsApiIntegrationFixture _fixture;

    public WindowsTaskImportTests(JobsApiIntegrationFixture fixture)
    {
        _fixture = fixture;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void c2a_Utf16WithoutBom(bool bigEndian)
    {
        const string xml = "<?xml version=\"1.0\" encoding=\"UTF-16\"?><Task>報表</Task>";
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, xml, new UnicodeEncoding(bigEndian, false));
            Assert.Equal(xml, WindowsImportViewModel.ReadXmlTextWithEncodingDetection(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void F6_XmlSamples_AllConvertWithExpectedStatusNotesFireTimesAndUiRoundTrip()
    {
        var sampleDir = ResolveSampleDir();
        var xmlFiles = Directory.GetFiles(sampleDir, "*.xml").OrderBy(p => p, StringComparer.Ordinal).ToList();
        Assert.True(xmlFiles.Count >= 15);

        var factory = new TriggerFactory();

        foreach (var file in xmlFiles)
        {
            var name = Path.GetFileName(file);
            var xml = File.ReadAllText(file);
            var sourcePath = $@"\公司\報表\{Path.GetFileNameWithoutExtension(file)}";
            var conv = WindowsTaskXmlConverter.Convert(sourcePath, xml);

            Assert.Equal(sourcePath, conv.SourcePath);

            switch (name)
            {
                case "01_one_time.xml":
                    Assert.Equal("Full", conv.Status);
                    Assert.NotNull(conv.Request);
                    Assert.Equal("公司\\報表", conv.Request!.JobGroup);
                    Assert.True(conv.Request.IsHidden);
                    Assert.True(conv.Request.MisfireActionFireAndProceed);
                    Assert.Equal(3600, conv.Request.MaxRunTimeSeconds);
                    Assert.Equal("DoNotStart", conv.Request.ConcurrencyRule);
                    Assert.Equal("OneTime", Assert.Single(conv.Request.Triggers).UiTabType);
                    VerifyFireTimesAndUiRoundTrip(factory, conv.Request, expectedCount: 1);
                    break;

                case "02_daily.xml":
                    Assert.Equal("Full", conv.Status);
                    Assert.Null(conv.Request!.MaxRunTimeSeconds);
                    Assert.True(conv.Request.IsHidden);
                    Assert.Equal("0 0 8 * * ?", Assert.Single(conv.Request.Triggers).CronExpression);
                    VerifyFireTimesAndUiRoundTrip(factory, conv.Request, expectedCount: 5);
                    break;

                case "03_every_3_days.xml":
                    Assert.Equal("Full", conv.Status);
                    Assert.Equal("Parallel", conv.Request!.ConcurrencyRule);
                    Assert.False(conv.Request.MisfireActionFireAndProceed);
                    Assert.Equal(3, Assert.Single(conv.Request.Triggers).DailyInterval);
                    var times3 = VerifyFireTimesAndUiRoundTrip(factory, conv.Request, expectedCount: 5);
                    Assert.Equal(TimeSpan.FromDays(3), times3[1] - times3[0]);
                    break;

                case "04_weekly_mon_wed_fri.xml":
                    Assert.Equal("Full", conv.Status);
                    Assert.Equal("0 30 7 ? * MON,WED,FRI", Assert.Single(conv.Request!.Triggers).CronExpression);
                    VerifyFireTimesAndUiRoundTrip(factory, conv.Request, expectedCount: 5);
                    break;

                case "05_biweekly.xml":
                    Assert.Equal("Full", conv.Status);
                    var bwTrigger = Assert.Single(conv.Request!.Triggers);
                    Assert.Equal(2, bwTrigger.WeeklyInterval);
                    Assert.Equal("0 0 14 ? * TUE", bwTrigger.CronExpression);
                    VerifyFireTimesAndUiRoundTrip(factory, conv.Request, expectedCount: 5);
                    break;

                case "06_monthly_days_1_15.xml":
                    Assert.Equal("Full", conv.Status);
                    Assert.Equal("0 0 6 1,15 1,4,7,10 ?", Assert.Single(conv.Request!.Triggers).CronExpression);
                    VerifyFireTimesAndUiRoundTrip(factory, conv.Request, expectedCount: 5);
                    break;

                case "07_monthly_1_and_last.xml":
                    Assert.Equal("Full", conv.Status);
                    Assert.Equal(2, conv.Request!.Triggers.Count);
                    Assert.Equal("0 0 23 1 * ?", conv.Request.Triggers[0].CronExpression);
                    Assert.Equal("0 0 23 L * ?", conv.Request.Triggers[1].CronExpression);
                    VerifyFireTimesAndUiRoundTrip(factory, conv.Request, expectedCount: 5);
                    break;

                case "08_monthly_1st_3rd_monday.xml":
                    Assert.Equal("Full", conv.Status);
                    Assert.Equal(2, conv.Request!.Triggers.Count);
                    Assert.Equal("0 0 9 ? * MON#1", conv.Request.Triggers[0].CronExpression);
                    Assert.Equal("0 0 9 ? * MON#3", conv.Request.Triggers[1].CronExpression);
                    VerifyFireTimesAndUiRoundTrip(factory, conv.Request, expectedCount: 5);
                    break;

                case "09_daily_repeat_5m_1d.xml":
                    Assert.Equal("Full", conv.Status);
                    var repTrigger = Assert.Single(conv.Request!.Triggers);
                    Assert.Equal("Interval", repTrigger.UiTabType);
                    Assert.Null(repTrigger.CronExpression);
                    Assert.Equal(5, repTrigger.RepeatInterval);
                    Assert.Equal("Minute", repTrigger.RepeatIntervalUnit);
                    var repTimes = VerifyFireTimesAndUiRoundTrip(factory, conv.Request, expectedCount: 5);
                    Assert.Equal(TimeSpan.FromMinutes(5), repTimes[1] - repTimes[0]);
                    break;

                case "10_daily_0900_30m_8h.xml":
                    Assert.Equal("Full", conv.Status);
                    var advTrigger = Assert.Single(conv.Request!.Triggers);
                    Assert.Equal("Daily", advTrigger.UiTabType);
                    Assert.Equal("0 0 9 * * ?", advTrigger.CronExpression);
                    Assert.Equal(30, advTrigger.RepeatInterval);
                    Assert.Equal(8, advTrigger.RepeatDuration);
                    Assert.Equal("Hour", advTrigger.RepeatDurationUnit);
                    VerifyFireTimesAndUiRoundTrip(factory, conv.Request, expectedCount: 5);
                    break;

                case "11_monthly_with_repeat.xml":
                    Assert.Equal("Partial", conv.Status);
                    Assert.Contains(conv.Notes, n => n.Contains("捨棄") && n.Contains("每月"));
                    var mTrigger = Assert.Single(conv.Request!.Triggers);
                    Assert.Null(mTrigger.RepeatInterval);
                    VerifyFireTimesAndUiRoundTrip(factory, conv.Request, expectedCount: 5);
                    break;

                case "12_boot_delay_1m.xml":
                    Assert.Equal("Full", conv.Status);
                    var bootTrigger = Assert.Single(conv.Request!.Triggers);
                    Assert.Equal("OnStartup", bootTrigger.UiTabType);
                    Assert.Equal(60, bootTrigger.StartupDelaySeconds);
                    VerifyUiRoundTripOnly(conv.Request);
                    break;

                case "13_idle_trigger.xml":
                    Assert.Equal("Partial", conv.Status);
                    Assert.Empty(conv.Request!.Triggers);
                    Assert.Contains(conv.Notes, n => n.Contains("IdleTrigger"));
                    break;

                case "14_multiple_exec.xml":
                    Assert.Equal("Partial", conv.Status);
                    Assert.Equal(@"C:\Tasks\first.exe", conv.Request!.FileName);
                    Assert.Contains(conv.Notes, n => n.Contains("Exec"));
                    VerifyFireTimesAndUiRoundTrip(factory, conv.Request, expectedCount: 5);
                    break;

                case "15_send_email.xml":
                    Assert.Equal("Unsupported", conv.Status);
                    Assert.Null(conv.Request);
                    Assert.Contains(conv.Notes, n => n.Contains("SendEmail"));
                    break;

                case "16_multiple_instances_queue.xml":
                    Assert.Equal("Partial", conv.Status);
                    Assert.Equal("DoNotStart", conv.Request!.ConcurrencyRule);
                    Assert.False(conv.Request.IsHidden);
                    Assert.NotNull(Assert.Single(conv.Request.Triggers).EndAt);
                    Assert.Contains(conv.Notes, n => n.Contains("Queue"));
                    VerifyFireTimesAndUiRoundTrip(factory, conv.Request, expectedCount: 5);
                    break;

                case "17_restart_on_failure.xml":
                    Assert.Equal("Partial", conv.Status);
                    Assert.Equal("StopExisting", conv.Request!.ConcurrencyRule);
                    Assert.Equal(3, conv.Request.RetryCount);
                    Assert.Equal(120, conv.Request.RetryDelaySeconds);
                    Assert.Contains(conv.Notes, n => n.Contains("UserId"));
                    Assert.Contains(conv.Notes, n => n.Contains("HighestAvailable"));
                    Assert.Contains(conv.Notes, n => n.Contains("WakeToRun"));
                    VerifyFireTimesAndUiRoundTrip(factory, conv.Request, expectedCount: 5);
                    break;

                case "18_expand_env_windir.xml":
                    Assert.Equal("Full", conv.Status);
                    Assert.DoesNotContain("%windir%", conv.Request!.FileName, StringComparison.OrdinalIgnoreCase);
                    Assert.EndsWith(@"\System32\cmd.exe", conv.Request.FileName, StringComparison.OrdinalIgnoreCase);
                    Assert.Contains(conv.Notes, n => n.Contains("環境變數展開"));
                    VerifyFireTimesAndUiRoundTrip(factory, conv.Request, expectedCount: 5);
                    break;

                case "19_malformed_xml.xml":
                    Assert.Equal("Unsupported", conv.Status);
                    Assert.Null(conv.Request);
                    Assert.Contains(conv.Notes, n => n.Contains("XML 格式錯誤"));
                    break;
            }
        }

        // 額外檢查根目錄工作與 System 群組名稱保留規則
        var rootConv = WindowsTaskXmlConverter.Convert(@"\RootJob", File.ReadAllText(Path.Combine(sampleDir, "02_daily.xml")));
        Assert.Equal("Windows 匯入", rootConv.Request!.JobGroup);
        var sysConv = WindowsTaskXmlConverter.Convert(@"\System\SysTask", File.ReadAllText(Path.Combine(sampleDir, "02_daily.xml")));
        Assert.Equal("System (匯入)", sysConv.Request!.JobGroup);
        Assert.Contains(sysConv.Notes, n => n.Contains("System (匯入)"));
    }

    [Fact]
    public async Task F6_ConvertApi_DoesNotWriteToDatabase_AndEnforcesLimits()
    {
        var sampleXml = await File.ReadAllTextAsync(Path.Combine(ResolveSampleDir(), "02_daily.xml"));
        var uniquePath = $@"\F6NoWriteGroup\F6NoWrite_{Guid.NewGuid():N}";

        var beforeJobs = await _fixture.Client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
        int beforeCount = beforeJobs!.Count;

        var resp = await _fixture.Client.PostAsJsonAsync("/api/windows-tasks/convert", new[]
        {
            new WindowsTaskConvertItem { Path = uniquePath, Xml = sampleXml }
        });
        resp.EnsureSuccessStatusCode();
        var converted = await resp.Content.ReadFromJsonAsync<List<WindowsTaskConversion>>();
        var item = Assert.Single(converted!);
        Assert.Equal("Full", item.Status);
        Assert.Empty(item.ValidationErrors);

        var afterJobs = await _fixture.Client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
        Assert.Equal(beforeCount, afterJobs!.Count);
        Assert.DoesNotContain(afterJobs, j => j.JobGroup == "F6NoWriteGroup");

        // 超過 500 筆上限回 400
        var tooMany = Enumerable.Range(1, 501)
            .Select(i => new WindowsTaskConvertItem { Path = $@"\Batch\J{i}", Xml = sampleXml })
            .ToList();
        var overCountResp = await _fixture.Client.PostAsJsonAsync("/api/windows-tasks/convert", tooMany);
        Assert.Equal(HttpStatusCode.BadRequest, overCountResp.StatusCode);

        // 超過 1 MB 上限回 400
        var bigXml = new string('A', 1024 * 1024 + 10);
        var overSizeResp = await _fixture.Client.PostAsJsonAsync("/api/windows-tasks/convert", new[]
        {
            new WindowsTaskConvertItem { Path = @"\Big\Job", Xml = bigXml }
        });
        Assert.Equal(HttpStatusCode.BadRequest, overSizeResp.StatusCode);
    }

    [Fact]
    public async Task F6_ImportConvertedJob_DisabledByDefaultAndModeRules()
    {
        var sampleXml = await File.ReadAllTextAsync(Path.Combine(ResolveSampleDir(), "02_daily.xml"));
        var jobName = $"F6Imported_{Guid.NewGuid():N}";
        var resp = await _fixture.Client.PostAsJsonAsync("/api/windows-tasks/convert", new[]
        {
            new WindowsTaskConvertItem { Path = $@"\F6ImportGroup\{jobName}", Xml = sampleXml }
        });
        resp.EnsureSuccessStatusCode();
        var conversion = Assert.Single((await resp.Content.ReadFromJsonAsync<List<WindowsTaskConversion>>())!);
        var req = conversion.Request!;

        var exportItem = ToExportItem(req, isDisabled: true);
        var pkg = new JobExportPackage { Jobs = new List<JobExportItem> { exportItem } };

        // dryRun=true 不寫入
        var dryResp = await _fixture.Client.PostAsJsonAsync("/api/jobs/import?mode=createOnly&dryRun=true", pkg);
        dryResp.EnsureSuccessStatusCode();
        var dryRes = await dryResp.Content.ReadFromJsonAsync<JobImportResult>();
        Assert.True(dryRes!.DryRun);
        Assert.Equal(1, dryRes.ImportedCount);

        var jobsAfterDry = await _fixture.Client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
        Assert.DoesNotContain(jobsAfterDry!, j => j.JobName == jobName);

        // 正式匯入且預設為停用狀態
        var realResp = await _fixture.Client.PostAsJsonAsync("/api/jobs/import?mode=createOnly&dryRun=false", pkg);
        realResp.EnsureSuccessStatusCode();
        var jobsAfterImport = await _fixture.Client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
        var importedJob = Assert.Single(jobsAfterImport!, j => j.JobName == jobName);
        Assert.Equal("已停用", importedJob.State);

        // skipExisting
        var skipResp = await _fixture.Client.PostAsJsonAsync("/api/jobs/import?mode=skipExisting", pkg);
        var skipRes = await skipResp.Content.ReadFromJsonAsync<JobImportResult>();
        Assert.Equal(1, skipRes!.SkippedCount);

        // createOnly 對已存在回失敗數 1
        var createOnlyResp = await _fixture.Client.PostAsJsonAsync("/api/jobs/import?mode=createOnly", pkg);
        var createOnlyRes = await createOnlyResp.Content.ReadFromJsonAsync<JobImportResult>();
        Assert.Equal(1, createOnlyRes!.FailedCount);
    }

    [Fact]
    public async Task F6_BackslashChineseGroupName_AllJobRoutesWork()
    {
        var group = @"公司\報表";
        var name = $"中文排程_{Guid.NewGuid():N}";
        var req = new ScheduleRequest
        {
            JobName = name,
            JobGroup = group,
            FileName = "cmd.exe",
            Arguments = "/c echo backslash-ok",
            IsHidden = true,
            Triggers = new List<TriggerDto>
            {
                new()
                {
                    TriggerName = Guid.NewGuid().ToString(),
                    TriggerGroup = "DefaultGroup",
                    RepeatInterval = 10,
                    RepeatIntervalUnit = "Minute",
                    UiTabType = "Interval"
                }
            }
        };

        (await _fixture.Client.PostAsJsonAsync("/api/jobs", req)).EnsureSuccessStatusCode();

        var encodedGroup = Uri.EscapeDataString(group);
        var encodedName = Uri.EscapeDataString(name);
        var basePath = $"/api/jobs/{encodedGroup}/{encodedName}";

        // Trigger
        (await _fixture.Client.PostAsync($"{basePath}/trigger", null)).EnsureSuccessStatusCode();

        // Logs & Output
        List<JobLogEntry>? logs = null;
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            logs = await _fixture.Client.GetFromJsonAsync<List<JobLogEntry>>($"{basePath}/logs");
            if (logs != null && logs.Any(l => l.EventId == 201))
            {
                break;
            }
            await Task.Delay(100);
        }
        var completed = Assert.Single(logs!, l => l.EventId == 201);
        Assert.True(completed.HasOutput);
        var output = await _fixture.Client.GetFromJsonAsync<JobLogOutputDto>($"{basePath}/logs/{completed.Id}/output");
        Assert.NotNull(output);
        Assert.Contains("backslash-ok", output!.StdOut);

        // Pause -> Resume -> Export -> Delete
        (await _fixture.Client.PostAsync($"{basePath}/pause", null)).EnsureSuccessStatusCode();
        (await _fixture.Client.PostAsync($"{basePath}/resume", null)).EnsureSuccessStatusCode();
        var exported = await _fixture.Client.GetFromJsonAsync<JobExportPackage>($"{basePath}/export");
        Assert.Equal(group, Assert.Single(exported!.Jobs).JobGroup);
        (await _fixture.Client.DeleteAsync(basePath)).EnsureSuccessStatusCode();

        var remaining = await _fixture.Client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
        Assert.DoesNotContain(remaining!, j => j.JobGroup == group && j.JobName == name);
    }

    private sealed class FakeWindowsTaskSource : IWindowsTaskSource
    {
        private readonly string _sampleXml;

        public FakeWindowsTaskSource(string sampleXml)
        {
            _sampleXml = sampleXml;
        }

        public LocalWindowsTasksResponse ListTasks(bool includeMicrosoft)
        {
            var resp = new LocalWindowsTasksResponse
            {
                SkippedFolders = { "\\Restricted" },
                Tasks =
                {
                    new LocalWindowsTaskSummary
                    {
                        Path = "\\公司\\FakeDaily",
                        Name = "FakeDaily",
                        State = "就緒"
                    }
                }
            };

            if (includeMicrosoft)
            {
                resp.Tasks.Add(new LocalWindowsTaskSummary
                {
                    Path = "\\Microsoft\\Windows\\Demo",
                    Name = "Demo",
                    State = "就緒"
                });
            }

            return resp;
        }

        public IReadOnlyList<(string Path, string? Xml, string? Error)> ReadTasksXml(IReadOnlyList<string> paths)
        {
            return paths.Select(p =>
                p == "\\Missing\\Task"
                    ? (p, (string?)null, (string?)"找不到工作")
                    : (p, (string?)_sampleXml, (string?)null)).ToList();
        }
    }

    [Fact]
    public async Task F6_LocalTasksApi_WithFakeSource_ListsAndConvertsWithoutWriting()
    {
        var sampleXml = await File.ReadAllTextAsync(Path.Combine(ResolveSampleDir(), "02_daily.xml"));
        string tempDir = Path.Combine(Path.GetTempPath(), "F6LocalApiTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        File.Copy(ResolveTablesSqlitePath(), Path.Combine(tempDir, "tables_sqlite.sql"));

        var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.UseContentRoot(tempDir);
                builder.UseSetting("Kestrel:Endpoints:Http:Url", "http://localhost:0");
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<IWindowsTaskSource>();
                    services.AddSingleton<IWindowsTaskSource>(new FakeWindowsTaskSource(sampleXml));
                    var eventLogDescriptors = services
                        .Where(d => d.ServiceType == typeof(Microsoft.Extensions.Logging.ILoggerProvider)
                            && d.ImplementationType?.FullName?.Contains("EventLogLoggerProvider", StringComparison.Ordinal) == true)
                        .ToList();
                    foreach (var descriptor in eventLogDescriptors)
                    {
                        services.Remove(descriptor);
                    }
                });
            });

        try
        {
            var client = factory.CreateClient();
            var listDefault = await client.GetFromJsonAsync<LocalWindowsTasksResponse>("/api/windows-tasks?includeMicrosoft=false");
            Assert.NotNull(listDefault);
            Assert.Single(listDefault!.Tasks);
            Assert.Equal("\\公司\\FakeDaily", listDefault.Tasks[0].Path);
            Assert.Contains("\\Restricted", listDefault.SkippedFolders);

            var listAll = await client.GetFromJsonAsync<LocalWindowsTasksResponse>("/api/windows-tasks?includeMicrosoft=true");
            Assert.Equal(2, listAll!.Tasks.Count);

            var convertResp = await client.PostAsJsonAsync("/api/windows-tasks/convert-local", new ConvertLocalWindowsTasksRequest
            {
                Paths = new List<string> { "\\公司\\FakeDaily", "\\Missing\\Task" }
            });
            convertResp.EnsureSuccessStatusCode();
            var converted = await convertResp.Content.ReadFromJsonAsync<List<WindowsTaskConversion>>();
            Assert.NotNull(converted);
            Assert.Equal(2, converted.Count);
            Assert.Equal("Full", converted[0].Status);
            Assert.NotNull(converted[0].Request);
            Assert.Equal("公司", converted[0].Request!.JobGroup);
            Assert.Equal("FakeDaily", converted[0].Request!.JobName);
            Assert.Equal("Unsupported", converted[1].Status);

            // 確認沒有寫入任何排程到系統資料庫
            var jobs = await client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
            Assert.Empty(jobs!);
        }
        finally
        {
            try
            {
                var schedulerFactory = factory.Services.GetService<ISchedulerFactory>();
                if (schedulerFactory != null)
                {
                    var scheduler = await schedulerFactory.GetScheduler();
                    if (!scheduler.IsShutdown)
                    {
                        await scheduler.Shutdown(waitForJobsToComplete: false);
                    }
                }
            }
            catch
            {
            }

            await factory.DisposeAsync();
            Quartz.Logging.LogContext.SetCurrentLogProvider(NullLoggerFactory.Instance);
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    [Trait("Category", "Local")]
    public void F6_ComWindowsTaskSource_ReadsLocalTasksReadOnly()
    {
        var source = new ComWindowsTaskSource();
        var listed = source.ListTasks(includeMicrosoft: false);
        Assert.NotNull(listed);
        Assert.DoesNotContain(listed.Tasks, t =>
            t.Path.StartsWith("\\Microsoft\\", StringComparison.OrdinalIgnoreCase)
            || string.Equals(t.Path, "\\Microsoft", StringComparison.OrdinalIgnoreCase));

        if (listed.Tasks.Count > 0)
        {
            var first = listed.Tasks[0];
            var read = source.ReadTasksXml(new[] { first.Path });
            var item = Assert.Single(read);
            Assert.Null(item.Error);
            Assert.False(string.IsNullOrWhiteSpace(item.Xml));
        }
    }

    [Fact]
    public void F6_WindowsImportViewModel_EditPreviewMarksModifiedAndCancelDoesNotMutate()
    {
        var vm = new WindowsImportViewModel(new Scheduler.Ui.Services.SchedulerApiService());
        Assert.Equal("停用", vm.SelectedPostImportState);
        Assert.True(vm.IsDisabledAfterImport);

        var unsupported = new WindowsImportPreviewItemViewModel(new WindowsTaskConversion
        {
            SourcePath = "\\Bad\\Task",
            Status = "Unsupported",
            Notes = { "動作：找不到" }
        });
        Assert.False(unsupported.CanSelect);
        unsupported.IsSelected = true;
        Assert.False(unsupported.IsSelected);

        var withValidationErr = new WindowsImportPreviewItemViewModel(new WindowsTaskConversion
        {
            SourcePath = "\\Invalid\\Task",
            Status = "Full",
            Request = new ScheduleRequest { JobName = "T", JobGroup = "G", FileName = "cmd.exe" },
            ValidationErrors = { "模擬驗證失敗" }
        });
        Assert.True(withValidationErr.CanSelect);
        Assert.False(withValidationErr.IsSelected);

        var validConv = WindowsTaskXmlConverter.Convert(@"\公司\EditableTask", File.ReadAllText(Path.Combine(ResolveSampleDir(), "02_daily.xml")));
        var previewItem = new WindowsImportPreviewItemViewModel(validConv);
        Assert.True(previewItem.IsSelected);
        Assert.False(previewItem.IsModified);

        // 模擬開啟匯入前編輯後按取消（Clone 後修改不應影響原請求）
        var clonedForCancel = WindowsImportViewModel.CloneRequest(previewItem.Request!);
        clonedForCancel.JobName = "ChangedButCancelled";
        Assert.Equal("EditableTask", previewItem.NameDisplay);
        Assert.False(previewItem.IsModified);

        // 模擬按確定更新預覽並標記已修改
        var edited = WindowsImportViewModel.CloneRequest(previewItem.Request!);
        edited.JobName = "EditedTaskName";
        edited.JobGroup = "CustomGroup";
        previewItem.ApplyEdit(edited, Array.Empty<string>());
        Assert.True(previewItem.IsModified);
        Assert.Equal("已修改", previewItem.ModifiedText);
        Assert.Equal("EditedTaskName", previewItem.NameDisplay);
        Assert.Equal("CustomGroup", previewItem.GroupDisplay);

        // 驗證 UTF-16 與 UTF-8 XML 讀取偵測
        var utf16Text = WindowsImportViewModel.ReadXmlTextWithEncodingDetection(Path.Combine(ResolveSampleDir(), "02_daily.xml"));
        var utf8Text = WindowsImportViewModel.ReadXmlTextWithEncodingDetection(Path.Combine(ResolveSampleDir(), "18_expand_env_windir.xml"));
        Assert.Contains("ScheduleByDay", utf16Text);
        Assert.Contains("%windir%", utf8Text);
    }

    private static string ResolveTablesSqlitePath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "Scheduler.Api", "tables_sqlite.sql");
            if (File.Exists(candidate))
            {
                return candidate;
            }
            dir = dir.Parent;
        }
        throw new FileNotFoundException("找不到 Scheduler.Api/tables_sqlite.sql");
    }

    private static List<DateTimeOffset> VerifyFireTimesAndUiRoundTrip(TriggerFactory factory, ScheduleRequest req, int expectedCount)
    {
        VerifyUiRoundTripOnly(req);

        var allTimes = new List<DateTimeOffset>();
        var baseNow = new DateTimeOffset(2029, 12, 31, 0, 0, 0, TimeSpan.FromHours(8));

        foreach (var dto in req.Triggers)
        {
            var built = factory.BuildForCreate(new JobKey(req.JobName, req.JobGroup), dto, req.MisfireActionFireAndProceed, now: baseNow);
            Assert.NotNull(built);
            var operable = Assert.IsAssignableFrom<IOperableTrigger>(built);
            var times = TriggerUtils.ComputeFireTimes(operable, null, expectedCount);
            Assert.Equal(expectedCount, times.Count);
            allTimes.AddRange(times);
        }

        return allTimes.OrderBy(t => t).Take(expectedCount).ToList();
    }

    private static void VerifyUiRoundTripOnly(ScheduleRequest req)
    {
        foreach (var dto in req.Triggers)
        {
            var vm = new EditTriggerViewModel(dto);
            var roundTripped = vm.ToDto();
            Assert.Equal(dto.UiTabType, roundTripped.UiTabType);
            Assert.Equal(dto.CronExpression, roundTripped.CronExpression);
            Assert.Equal(dto.DailyInterval, roundTripped.DailyInterval);
            Assert.Equal(dto.WeeklyInterval, roundTripped.WeeklyInterval);
            Assert.Equal(dto.RepeatInterval, roundTripped.RepeatInterval);
            Assert.Equal(dto.RepeatIntervalUnit, roundTripped.RepeatIntervalUnit);
            Assert.Equal(dto.RepeatDuration, roundTripped.RepeatDuration);
            Assert.Equal(dto.RepeatDurationUnit, roundTripped.RepeatDurationUnit);
            Assert.Equal(dto.StartupDelaySeconds, roundTripped.StartupDelaySeconds);
            Assert.Equal(dto.StartAt, roundTripped.StartAt);
            Assert.Equal(dto.EndAt, roundTripped.EndAt);
        }
    }

    private static JobExportItem ToExportItem(ScheduleRequest req, bool isDisabled)
    {
        return new JobExportItem
        {
            JobName = req.JobName,
            JobGroup = req.JobGroup,
            Description = req.Description,
            FileName = req.FileName,
            Arguments = req.Arguments,
            WorkingDirectory = req.WorkingDirectory,
            MaxRunTimeSeconds = req.MaxRunTimeSeconds,
            MisfireActionFireAndProceed = req.MisfireActionFireAndProceed,
            MisfireGraceMinutes = req.MisfireGraceMinutes,
            RetryCount = req.RetryCount,
            RetryDelaySeconds = req.RetryDelaySeconds,
            ConcurrencyRule = req.ConcurrencyRule,
            IsHidden = req.IsHidden,
            MaxOutputKB = req.MaxOutputKB,
            OutputEncoding = req.OutputEncoding,
            SuccessExitCodes = req.SuccessExitCodes,
            Author = req.Author,
            Triggers = req.Triggers,
            IsDisabled = isDisabled
        };
    }

    private static string ResolveSampleDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "Scheduler.Tests", "TestData", "WindowsTasks");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("找不到 Scheduler.Tests/TestData/WindowsTasks");
    }

    [Fact]
    public void M5_PrincipalUserId_SameAsApiAccount_IsNotDropped_DifferentAccountIsDropped()
    {
        string BuildXml(string userId) => $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <Triggers>
                <CalendarTrigger>
                  <StartBoundary>2030-01-01T08:00:00</StartBoundary>
                  <ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay>
                </CalendarTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{userId}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                </Principal>
              </Principals>
              <Actions Context="Author"><Exec><Command>C:\Tasks\daily.exe</Command></Exec></Actions>
            </Task>
            """;

        var currentSid = System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
        var currentName = $"{Environment.UserDomainName}\\{Environment.UserName}";

        foreach (var sameAccount in new[] { currentSid, currentName, currentName.ToUpperInvariant() })
        {
            var conv = WindowsTaskXmlConverter.Convert(@"\M5\Same", BuildXml(sameAccount));
            Assert.Equal("Full", conv.Status);
            Assert.DoesNotContain(conv.Notes, n => n.Contains("指定執行帳號"));
        }

        var other = WindowsTaskXmlConverter.Convert(@"\M5\Other", BuildXml(@"DEMO\SomeoneElse"));
        Assert.Equal("Partial", other.Status);
        Assert.Contains(other.Notes, n => n.Contains("指定執行帳號"));
    }
}
