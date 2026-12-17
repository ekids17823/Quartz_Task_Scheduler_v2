using Scheduler.Core.Constants;
using Scheduler.Core.Models;
using Scheduler.Core.Services;

namespace Scheduler.Api.Services;

public sealed class InstanceStore
{
    private readonly ISchedulerDatabase _database;
    private readonly AuditLogService _audit;
    private readonly string _folder;
    private readonly SemaphoreSlim _writes = new(1);
    private volatile InstanceInfo _current;
    public InstanceInfo Current => _current;

    public InstanceStore(ISchedulerDatabase database, AuditLogService audit)
    {
        _database = database;
        _audit = audit;
        // 預設顯示名稱與自動啟動工作名稱同規則：略過 api、publish、bin 等泛用資料夾，取實例資料夾名稱
        _folder = Scheduler.Core.Helpers.StartupTaskNameHelper.ResolveReadableLabel(database.DbPath);
        using var connection = database.CreateConnection();
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS ApiInstance (
                Id INTEGER PRIMARY KEY CHECK(Id = 1),
                InstanceId TEXT NOT NULL, DisplayName TEXT NOT NULL, AccentColor TEXT NOT NULL);
            INSERT OR IGNORE INTO ApiInstance VALUES (1, $id, '', $color);
            SELECT InstanceId, DisplayName, AccentColor FROM ApiInstance WHERE Id = 1;
            """;
        cmd.Parameters.AddWithValue("$id", Guid.NewGuid().ToString());
        cmd.Parameters.AddWithValue("$color", InstanceColors.Default);
        using var reader = cmd.ExecuteReader();
        reader.Read();
        _current = Create(reader.GetGuid(0), reader.GetString(1), reader.GetString(2));
    }

    private InstanceInfo Create(Guid id, string name, string color) =>
        new(id, name, color, name.Length == 0 ? _folder : name);

    public async Task<InstanceInfo> UpdateAsync(InstanceUpdate update)
    {
        await _writes.WaitAsync();
        try
        {
            var old = Current;
            var next = Create(old.InstanceId, update.DisplayName.Trim(), update.AccentColor);
            if (next == old) return old;

            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();
            using var transaction = connection.BeginTransaction();
            using var cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = "UPDATE ApiInstance SET DisplayName=$name, AccentColor=$color WHERE Id=1";
            cmd.Parameters.AddWithValue("$name", next.DisplayName);
            cmd.Parameters.AddWithValue("$color", next.AccentColor);
            await cmd.ExecuteNonQueryAsync();
            await _audit.InsertAsync(connection, transaction, SchedulerEventIds.InstanceUpdated, "API", "",
                $"名稱「{old.DisplayName}」→「{next.DisplayName}」，識別色「{old.AccentColor}」→「{next.AccentColor}」");
            transaction.Commit();
            return _current = next;
        }
        finally { _writes.Release(); }
    }
}
