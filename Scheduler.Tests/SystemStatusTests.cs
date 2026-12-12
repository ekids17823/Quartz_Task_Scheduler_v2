using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Quartz;
using Scheduler.Api.Controllers;
using Scheduler.Core.Constants;
using Scheduler.Core.Models;
using Scheduler.Core.Services;
using Scheduler.Ui.Services;
using Scheduler.Ui.ViewModels;
using Xunit;

namespace Scheduler.Tests;

[Collection("ApiIntegration")]
public sealed class SystemStatusTests
{
    private readonly HttpClient _client;
    private readonly IServiceProvider _services;

    public SystemStatusTests(JobsApiIntegrationFixture fixture)
    {
        _client = fixture.Client;
        _services = fixture.Services;
    }

    [Fact]
    public async Task n3_Instance_PersistsAndAudits()
    {
        const string path = "/api/admin/instance";
        var db = _services.GetRequiredService<ISchedulerDatabase>();
        var initial = (await _client.GetFromJsonAsync<InstanceInfo>(path))!;
        Assert.NotEqual(Guid.Empty, initial.InstanceId);
        Assert.Equal("", initial.DisplayName);
        Assert.Equal("藍", initial.AccentColor);
        Assert.Equal(new DirectoryInfo(Path.GetDirectoryName(db.DbPath)!).Name, initial.EffectiveDisplayName);
        try
        {
            var response = await _client.PutAsJsonAsync(path, new InstanceUpdate("  日報  ", "紫"));
            response.EnsureSuccessStatusCode();
            var expected = new InstanceInfo(initial.InstanceId, "日報", "紫", "日報");
            Assert.Equal(expected, new Scheduler.Api.Services.InstanceStore(db, new AuditLogService(db)).Current);
            var status = await _client.GetFromJsonAsync<SystemStatusDto>("/api/admin/status");
            Assert.Equal(expected.EffectiveDisplayName, status!.EffectiveDisplayName);
            using var conn = db.CreateConnection();
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Description FROM AuditLogs WHERE EventId=410";
            using var rows = cmd.ExecuteReader();
            Assert.True(rows.Read());
            Assert.Equal("名稱「」→「日報」，識別色「藍」→「紫」", rows.GetString(0));
            Assert.False(rows.Read());
        }
        finally { (await _client.PutAsJsonAsync(path, new InstanceUpdate("  ", "藍"))).EnsureSuccessStatusCode(); }
    }

    [Theory]
    [InlineData("a\n", "藍", "DisplayName")]
    [InlineData("12345678901234567890123456789012345678901", "藍", "DisplayName")]
    [InlineData("", "黃", "AccentColor")]
    public async Task n3_PutInstance_RejectsInvalidFields(string name, string color, string field)
    {
        var response = await _client.PutAsJsonAsync("/api/admin/instance", new InstanceUpdate(name, color));
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(field, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A13_GetAdminStatus_ReturnsVersionDbSizesJobsAndUpdatesSystemJobStatus()
    {
        var status = await _client.GetFromJsonAsync<SystemStatusDto>("/api/admin/status");
        Assert.NotNull(status);
        Assert.StartsWith("2026.12.12", status!.ApiVersion, StringComparison.Ordinal);
        Assert.True(status.ProcessId > 0);
        Assert.True(status.WorkingSetMB > 0);
        Assert.True(File.Exists(status.Database.Path));
        Assert.True(status.Database.FreeDiskMB > 0);

        var cleanup = Assert.Single(status.SystemJobs, x => x.Name == SystemJobs.LogCleanupJobName);
        var backup = Assert.Single(status.SystemJobs, x => x.Name == SystemJobs.DatabaseBackupJobName);
        Assert.Equal("每天 03:00", cleanup.Schedule);
        Assert.Equal("每天 03:30", backup.Schedule);
        Assert.NotNull(backup.BackupDirectory);

        var store = _services.GetRequiredService<SystemJobStatusStore>();
        store.Record(SystemJobs.LogCleanupJobName, DateTime.UtcNow, "成功", "刪除 12 筆，耗時 0.3 秒");
        store.Record(SystemJobs.DatabaseBackupJobName, DateTime.UtcNow, "成功", "quartz-20261212-033000.db，5.2 MB");

        var updated = await _client.GetFromJsonAsync<SystemStatusDto>("/api/admin/status");
        Assert.NotNull(updated);
        var updatedCleanup = Assert.Single(updated!.SystemJobs, x => x.Name == SystemJobs.LogCleanupJobName);
        var updatedBackup = Assert.Single(updated.SystemJobs, x => x.Name == SystemJobs.DatabaseBackupJobName);
        Assert.Equal("成功", updatedCleanup.LastResult);
        Assert.Contains("刪除 12 筆", updatedCleanup.LastMessage);
        Assert.Equal("成功", updatedBackup.LastResult);
        Assert.Contains("5.2 MB", updatedBackup.LastMessage);
    }

    [Fact]
    public async Task A13_GetAdminStatus_ReadsDatabaseSizeViaFileInfoWithoutOpeningConnection()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"A13_NoConn_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string dbPath = Path.Combine(tempDir, "quartz.db");
            await File.WriteAllBytesAsync(dbPath, new byte[2 * 1024 * 1024]); // 2.0 MB
            await File.WriteAllBytesAsync(dbPath + "-wal", new byte[1024 * 1024]); // 1.0 MB

            var schedulerFactory = _services.GetRequiredService<ISchedulerFactory>();
            var triggerFactory = _services.GetRequiredService<ITriggerFactory>();
            var auditService = _services.GetRequiredService<IAuditLogService>();
            var config = new ConfigurationBuilder().Build();
            var env = new TestHostEnvironment(tempDir);
            var throwingDb = new ThrowingConnectionDatabase(dbPath);
            var disk = new FixedDiskProvider(512L * 1024 * 1024);

            var controller = new AdminController(
                schedulerFactory,
                triggerFactory,
                auditService,
                throwingDb,
                disk,
                config,
                env,
                new SystemJobStatusStore(),
                new ApiRuntimeInfo(DateTime.UtcNow.AddMinutes(-5)),
                NullLogger<AdminController>.Instance);

            var result = await controller.GetStatus();
            var ok = Assert.IsType<OkObjectResult>(result.Result);
            var dto = Assert.IsType<SystemStatusDto>(ok.Value);

            Assert.Equal(2.0, dto.Database.SizeMB);
            Assert.Equal(1.0, dto.Database.WalSizeMB);
            Assert.Equal(512.0, dto.Database.FreeDiskMB);
            Assert.All(dto.SystemJobs, sj => Assert.Equal(SystemJobStatusStore.NotRunYetText, sj.LastResult));
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    private sealed class ThrowingConnectionDatabase : ISchedulerDatabase
    {
        public ThrowingConnectionDatabase(string dbPath) => DbPath = dbPath;
        public string DbPath { get; }
        public string ConnectionString => string.Empty;
        public SqliteConnection CreateConnection() => throw new InvalidOperationException("Must not open SQLite connection");
        public SqliteConnection CreateMaintenanceConnection(int busyTimeoutSeconds) => throw new InvalidOperationException("Must not open SQLite connection");
    }

    private sealed class FixedDiskProvider : IDiskSpaceProvider
    {
        private readonly long _bytes;
        public FixedDiskProvider(long bytes) => _bytes = bytes;
        public long GetAvailableFreeBytes(string directoryPath) => _bytes;
    }

    private sealed class TestHostEnvironment : IHostEnvironment
    {
        public TestHostEnvironment(string contentRootPath)
        {
            ContentRootPath = contentRootPath;
            ContentRootFileProvider = new NullFileProvider();
        }
        public string EnvironmentName { get; set; } = "Testing";
        public string ApplicationName { get; set; } = "Scheduler.Api";
        public string ContentRootPath { get; set; }
        public IFileProvider ContentRootFileProvider { get; set; }
    }

    [Fact]
    public void A9_ParseTaskXml_ExtractsCommandWithNamespaceAndDetectsPathMismatch()
    {
        const string xml = """
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <Actions Context="Author">
                <Exec>
                  <Command>"C:\Deploy\Old\Scheduler.Api.exe"</Command>
                  <WorkingDirectory>C:\Deploy\Old</WorkingDirectory>
                </Exec>
              </Actions>
            </Task>
            """;

        var mismatch = StartupTaskManager.ParseTaskXml(xml, @"C:\Deploy\New\Scheduler.Api.exe");
        Assert.True(mismatch.IsRegistered);
        Assert.Equal(@"C:\Deploy\Old\Scheduler.Api.exe", mismatch.RegisteredExePath);
        Assert.True(mismatch.IsPathMismatch);

        var sameIgnoreCase = StartupTaskManager.ParseTaskXml(xml, @"c:\deploy\old\scheduler.api.exe");
        Assert.True(sameIgnoreCase.IsRegistered);
        Assert.False(sameIgnoreCase.IsPathMismatch);
    }

    [Fact]
    public async Task A9_SystemStatusViewModel_StartupButtons_SwitchTextAndDisableWhenRemoteOrMissingExe()
    {
        var fakeService = new FakeStartupTaskService();
        using var localApi = new SchedulerApiService("http://127.0.0.1:5196/");

        var vm = new SystemStatusViewModel(localApi, fakeService, @"C:\App\api\Scheduler.Api.exe");
        Assert.Equal("未註冊", vm.StartupStatusText);
        Assert.Equal("註冊自動啟動", vm.RegisterStartupButtonText);
        Assert.True(vm.RegisterOrUpdateStartupCommand.CanExecute(null));
        Assert.False(vm.UnregisterStartupCommand.CanExecute(null));

        // 註冊後回報路徑不同 -> 按鈕改為「更新自動啟動」
        fakeService.NextQueryResult = new StartupTaskQueryResult(true, @"C:\Other\Scheduler.Api.exe", true);
        await vm.RegisterOrUpdateStartupCommand.ExecuteAsync(null);
        Assert.Equal("更新自動啟動", vm.RegisterStartupButtonText);
        Assert.True(vm.UnregisterStartupCommand.CanExecute(null));
        Assert.Contains("結束代碼 0", vm.StatusMessage);

        // 移除後恢復未註冊
        fakeService.NextQueryResult = new StartupTaskQueryResult(false, string.Empty, false);
        await vm.UnregisterStartupCommand.ExecuteAsync(null);
        Assert.Equal("未註冊", vm.StartupStatusText);
        Assert.False(vm.UnregisterStartupCommand.CanExecute(null));

        // 遠端 API 或找不到 exe -> 停用全部自動啟動按鈕
        using var remoteApi = new SchedulerApiService("http://192.168.1.50:5196/");
        var remoteVm = new SystemStatusViewModel(remoteApi, fakeService, @"C:\App\api\Scheduler.Api.exe");
        Assert.False(remoteVm.RegisterOrUpdateStartupCommand.CanExecute(null));
        Assert.False(remoteVm.UnregisterStartupCommand.CanExecute(null));

        var noExeVm = new SystemStatusViewModel(localApi, fakeService, "");
        Assert.False(noExeVm.RegisterOrUpdateStartupCommand.CanExecute(null));
    }

    [Fact]
    public void m4_TaskNamesUseApiFolderAndSanitizeInvalidCharacters()
    {
        Assert.Equal("QuartzTaskSchedulerApi_報表API",
            StartupTaskManager.BuildTaskName(@"D:\Scheduler\報表API\Scheduler.Api.exe"));
        Assert.Equal("QuartzTaskSchedulerApi_備份_API",
            StartupTaskManager.BuildTaskName(@"D:\Scheduler\備份 API\Scheduler.Api.exe"));
        Assert.Equal("QuartzTaskSchedulerApi_A__________B", StartupTaskManager.FormatTaskName("A\\/:*?\"<>| B"));
        Assert.Equal(200, StartupTaskManager.FormatTaskName(new string('甲', 240)).Length);
    }

    [Fact]
    public async Task m4_OnlyMatchingLegacyIsMigratedAndScriptsReceiveExactTaskName()
    {
        const string apiPath = @"D:\Scheduler\報表API\Scheduler.Api.exe";
        const string newName = "QuartzTaskSchedulerApi_報表API";
        const string legacyName = "QuartzTaskSchedulerApi";
        string legacyPath = @"D:\Scheduler\備份API\Scheduler.Api.exe";
        string? scopedXml = null;
        var queries = new List<string>();
        var invocations = new List<IReadOnlyList<string>>();
        var manager = new StartupTaskManager(AppContext.BaseDirectory,
            name =>
            {
                queries.Add(name);
                return name == newName ? scopedXml : TaskXml(legacyPath);
            },
            (args, _) =>
            {
                invocations.Add(args);
                return Task.FromResult(new StartupTaskScriptResult(true, 0, "ok"));
            });

        var different = manager.QueryStatus(apiPath);
        Assert.Equal(new[] { newName, legacyName }, queries);
        Assert.False(different.IsRegistered);
        Assert.Equal(string.Empty, different.RegisteredExePath);
        await manager.RegisterOrUpdateAsync(apiPath);
        Assert.Equal(new[] { "-ExePath", apiPath, "-TaskName", newName }, invocations[0].Skip(5));

        legacyPath = apiPath.ToLowerInvariant();
        var matching = manager.QueryStatus(apiPath);
        Assert.True(matching.IsRegistered);
        Assert.True(matching.IsLegacy);
        Assert.Equal(legacyName, matching.TaskName);
        await manager.RegisterOrUpdateAsync(apiPath);
        Assert.Equal(new[] { "-ExePath", apiPath, "-TaskName", newName, "-MigrateLegacy" }, invocations[1].Skip(5));
        await manager.UnregisterAsync(apiPath);
        Assert.Equal(new[] { "-TaskName", legacyName, "-ExpectedExePath", apiPath }, invocations[2].Skip(5));

        scopedXml = TaskXml(apiPath);
        queries.Clear();
        await manager.UnregisterAsync(apiPath);
        Assert.Equal(new[] { newName }, queries);
        Assert.Equal(new[] { "-TaskName", newName }, invocations[3].Skip(5));

        static string TaskXml(string path) => $"<Task><Actions><Exec><Command>{path}</Command></Exec></Actions></Task>";
    }

    [Fact]
    public void A9_UiOutputDirectory_ContainsStartupScripts()
    {
        string uiDir = Path.GetDirectoryName(typeof(Scheduler.Ui.SystemStatusWindow).Assembly.Location)!;
        Assert.True(File.Exists(Path.Combine(uiDir, "scripts", StartupTaskManager.RegisterScriptFileName)));
        Assert.True(File.Exists(Path.Combine(uiDir, "scripts", StartupTaskManager.UnregisterScriptFileName)));
    }

    [Theory]
    [InlineData(StartupTaskManager.RegisterScriptFileName)]
    [InlineData(StartupTaskManager.UnregisterScriptFileName)]
    public void m7_StartupScripts_HaveUtf8BomAndParseInWindowsPowerShell(string scriptFileName)
    {
        string uiDir = Path.GetDirectoryName(typeof(Scheduler.Ui.SystemStatusWindow).Assembly.Location)!;
        string scriptPath = Path.Combine(uiDir, "scripts", scriptFileName);

        // UI 以 Windows PowerShell 5.1（powershell.exe）執行腳本；沒有 BOM 的 UTF-8 會被當成系統 ANSI 字碼頁讀取
        byte[] head = File.ReadAllBytes(scriptPath).Take(3).ToArray();
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, head);

        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = "powershell.exe",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-Command");
        psi.ArgumentList.Add("$e=$null; $t=$null; [void][System.Management.Automation.Language.Parser]::ParseFile($env:M7_SCRIPT,[ref]$t,[ref]$e); $e.Count; $e | ForEach-Object { $_.Message }");
        psi.Environment["M7_SCRIPT"] = scriptPath;

        using var process = System.Diagnostics.Process.Start(psi)!;
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit(30000);
        string firstLine = output.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? string.Empty;
        Assert.True(firstLine == "0", $"{scriptFileName} 在 Windows PowerShell 解析失敗：{output}");
    }

    private sealed class FakeStartupTaskService : IStartupTaskService
    {
        public StartupTaskQueryResult NextQueryResult { get; set; } = new(false, string.Empty, false);

        public StartupTaskQueryResult QueryStatus(string? currentApiExePath) => NextQueryResult;

        public Task<StartupTaskScriptResult> RegisterOrUpdateAsync(string apiExePath)
            => Task.FromResult(new StartupTaskScriptResult(true, 0, "註冊自動啟動成功（結束代碼 0）。"));

        public Task<StartupTaskScriptResult> UnregisterAsync(string apiExePath)
            => Task.FromResult(new StartupTaskScriptResult(true, 0, "移除自動啟動成功（結束代碼 0）。"));
    }
}
