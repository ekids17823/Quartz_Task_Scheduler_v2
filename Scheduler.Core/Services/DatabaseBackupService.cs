using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Scheduler.Core.Constants;

namespace Scheduler.Core.Services;

/// <summary>
/// 提供磁碟可用空間查詢介面（便於單元測試模擬空間不足情境）。
/// </summary>
public interface IDiskSpaceProvider
{
    long GetAvailableFreeBytes(string directoryPath);
}

public sealed class SystemDiskSpaceProvider : IDiskSpaceProvider
{
    public long GetAvailableFreeBytes(string directoryPath)
    {
        var fullPath = Path.GetFullPath(directoryPath);
        var root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrWhiteSpace(root))
        {
            return 0;
        }

        return new DriveInfo(root).AvailableFreeSpace;
    }
}

public sealed record DatabaseBackupOptions(
    bool Enabled,
    string Directory,
    int KeepCount,
    int TimeoutSeconds)
{
    public static DatabaseBackupOptions FromConfiguration(IConfiguration configuration, string contentRootPath)
    {
        bool enabled = bool.TryParse(configuration["DatabaseBackup:Enabled"], out var parsedEnabled)
            ? parsedEnabled
            : true;

        var rawDir = configuration["DatabaseBackup:Directory"];
        var trimmedDir = string.IsNullOrWhiteSpace(rawDir) ? "backups" : rawDir.Trim();
        var resolvedDir = Path.IsPathRooted(trimmedDir)
            ? Path.GetFullPath(trimmedDir)
            : Path.GetFullPath(Path.Combine(contentRootPath, trimmedDir));

        int keepCount = int.TryParse(configuration["DatabaseBackup:KeepCount"], out var parsedKeep) && parsedKeep > 0
            ? parsedKeep
            : 7;

        int timeoutSeconds = int.TryParse(configuration["DatabaseBackup:TimeoutSeconds"], out var parsedTimeout) && parsedTimeout > 0
            ? parsedTimeout
            : 1800;

        return new DatabaseBackupOptions(enabled, resolvedDir, keepCount, timeoutSeconds);
    }
}

/// <summary>
/// 使用 SQLite VACUUM INTO 執行線上一致快照備份，並管理保留數量與殘留暫存檔。
/// </summary>
public sealed partial class DatabaseBackupService
{
    [GeneratedRegex(@"^quartz-\d{8}-\d{6}(?:-\d{3,})?\.db$", RegexOptions.CultureInvariant)]
    private static partial Regex BackupFileRegex();

    [GeneratedRegex(@"^quartz-\d{8}-\d{6}(?:-\d{3,})?\.db\.tmp$", RegexOptions.CultureInvariant)]
    private static partial Regex TempBackupFileRegex();

    private readonly ISchedulerDatabase _database;
    private readonly IConfiguration _configuration;
    private readonly string _contentRootPath;
    private readonly IDiskSpaceProvider _diskSpaceProvider;
    private readonly ILogger<DatabaseBackupService> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly SystemJobStatusStore? _statusStore;

    public DatabaseBackupService(
        ISchedulerDatabase database,
        IConfiguration configuration,
        string contentRootPath,
        IDiskSpaceProvider diskSpaceProvider,
        ILogger<DatabaseBackupService> logger,
        TimeProvider? timeProvider = null,
        SystemJobStatusStore? statusStore = null)
    {
        _database = database;
        _configuration = configuration;
        _contentRootPath = contentRootPath;
        _diskSpaceProvider = diskSpaceProvider;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _statusStore = statusStore;
    }

    public async Task ExecuteBackupAsync(CancellationToken cancellationToken = default)
    {
        var options = DatabaseBackupOptions.FromConfiguration(_configuration, _contentRootPath);
        var stopwatch = Stopwatch.StartNew();
        string? tmpPath = null;

        try
        {
            Directory.CreateDirectory(options.Directory);

            long dbBytes = GetFileLength(_database.DbPath) + GetFileLength(_database.DbPath + "-wal");
            long requiredBytes = (long)Math.Ceiling(Math.Max(1L, dbBytes) * 1.2);
            long availableBytes = _diskSpaceProvider.GetAvailableFreeBytes(options.Directory);
            if (availableBytes < requiredBytes)
            {
                _logger.LogWarning(
                    "[系統資料庫備份] 可用磁碟空間不足，本次略過備份。AvailableMB={AvailableMB:F2}, RequiredMB={RequiredMB:F2}, DbSizeMB={DbSizeMB:F2}",
                    availableBytes / 1024d / 1024d,
                    requiredBytes / 1024d / 1024d,
                    dbBytes / 1024d / 1024d);
                _statusStore?.Record(
                    SystemJobs.DatabaseBackupJobName,
                    _timeProvider.GetUtcNow().UtcDateTime,
                    "略過",
                    $"可用磁碟空間不足（可用 {availableBytes / 1024d / 1024d:0.#} MB）");
                return;
            }

            int cleanedStaleTmpCount = CleanupStaleTempFiles(options.Directory);

            string finalPath = BuildUniqueBackupFilePath(options.Directory);
            tmpPath = finalPath + ".tmp";
            TryDeleteFile(tmpPath);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(options.TimeoutSeconds));

            await using (var connection = _database.CreateMaintenanceConnection(busyTimeoutSeconds: 5))
            {
                await connection.OpenAsync(timeoutCts.Token);
                await using var command = connection.CreateCommand();
                command.CommandTimeout = options.TimeoutSeconds;
                command.CommandText = $"VACUUM INTO '{tmpPath.Replace("'", "''")}';";

                using var cancelReg = timeoutCts.Token.Register(command.Cancel);
                await command.ExecuteNonQueryAsync(timeoutCts.Token);
            }

            File.Move(tmpPath, finalPath, overwrite: true);
            tmpPath = null;

            int deletedOldCount = PruneOldBackups(options.Directory, options.KeepCount);
            double backupSizeMb = GetFileLength(finalPath) / 1024d / 1024d;
            stopwatch.Stop();

            _logger.LogInformation(
                "[系統資料庫備份] 備份完成。Path={Path}, SizeMB={SizeMB:F2}, ElapsedMs={ElapsedMs}, DeletedOldFiles={DeletedOldFiles}, CleanedStaleTmp={CleanedStaleTmp}",
                finalPath,
                backupSizeMb,
                stopwatch.ElapsedMilliseconds,
                deletedOldCount,
                cleanedStaleTmpCount);
            _statusStore?.Record(
                SystemJobs.DatabaseBackupJobName,
                _timeProvider.GetUtcNow().UtcDateTime,
                "成功",
                $"{Path.GetFileName(finalPath)}，{backupSizeMb:0.#} MB");
        }
        catch (Exception ex)
        {
            if (!string.IsNullOrWhiteSpace(tmpPath))
            {
                TryDeleteFile(tmpPath);
            }

            stopwatch.Stop();
            _logger.LogError(
                ex,
                "[系統資料庫備份] 備份失敗。Directory={Directory}, ElapsedMs={ElapsedMs}",
                options.Directory,
                stopwatch.ElapsedMilliseconds);
            _statusStore?.Record(
                SystemJobs.DatabaseBackupJobName,
                _timeProvider.GetUtcNow().UtcDateTime,
                "失敗",
                ex.Message);
        }
    }

    private string BuildUniqueBackupFilePath(string directory)
    {
        var stamp = _timeProvider.GetLocalNow().ToString("yyyyMMdd-HHmmss");
        var candidate = Path.Combine(directory, $"quartz-{stamp}.db");
        if (!File.Exists(candidate) && !File.Exists(candidate + ".tmp"))
        {
            return candidate;
        }

        for (int suffix = 1; suffix <= 9999; suffix++)
        {
            var unique = Path.Combine(directory, $"quartz-{stamp}-{suffix:D3}.db");
            if (!File.Exists(unique) && !File.Exists(unique + ".tmp"))
            {
                return unique;
            }
        }

        return Path.Combine(directory, $"quartz-{stamp}-{DateTimeOffset.UtcNow.Ticks}.db");
    }

    private int CleanupStaleTempFiles(string directory)
    {
        int deleted = 0;
        var cutoffUtc = _timeProvider.GetUtcNow().UtcDateTime - TimeSpan.FromDays(1);
        foreach (var file in Directory.EnumerateFiles(directory, "quartz-*.db.tmp"))
        {
            var fileName = Path.GetFileName(file);
            if (!TempBackupFileRegex().IsMatch(fileName))
            {
                continue;
            }

            try
            {
                if (File.GetLastWriteTimeUtc(file) < cutoffUtc)
                {
                    File.Delete(file);
                    deleted++;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[系統資料庫備份] 刪除過期暫存備份檔失敗：{File}", file);
            }
        }

        return deleted;
    }

    private int PruneOldBackups(string directory, int keepCount)
    {
        var backups = Directory.EnumerateFiles(directory, "quartz-*.db")
            .Where(path => BackupFileRegex().IsMatch(Path.GetFileName(path)))
            .OrderByDescending(path => Path.GetFileName(path), StringComparer.Ordinal)
            .ToList();

        int deleted = 0;
        foreach (var oldFile in backups.Skip(keepCount))
        {
            try
            {
                File.Delete(oldFile);
                deleted++;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[系統資料庫備份] 刪除舊備份檔失敗：{File}", oldFile);
            }
        }

        return deleted;
    }

    public static int CountBackupFiles(string directory)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            {
                return 0;
            }

            return Directory.EnumerateFiles(directory, "quartz-*.db")
                .Count(path => BackupFileRegex().IsMatch(Path.GetFileName(path)));
        }
        catch
        {
            return 0;
        }
    }

    private static long GetFileLength(string path)
    {
        try
        {
            return File.Exists(path) ? new FileInfo(path).Length : 0;
        }
        catch
        {
            return 0;
        }
    }

    private void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[系統資料庫備份] 刪除暫存備份檔失敗：{File}", path);
        }
    }
}
