using Microsoft.Data.Sqlite;

namespace Scheduler.Tests;

internal static class FixtureCleanup
{
    internal static void DeleteDatabaseDirectory(string path)
    {
        // WebApplicationFactory 停止後，SQLite 集區及主機日誌仍可能短暫持有檔案。
        for (int attempt = 0; ; attempt++)
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(path, recursive: true);
                return;
            }
            catch (IOException) when (attempt < 40 && Directory.Exists(path))
            {
                Thread.Sleep(50);
            }
        }
    }
}
