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
}
