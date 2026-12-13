using System.IO;
using Microsoft.Data.Sqlite;
using Scheduler.Ui.Services;
using Xunit;

namespace Scheduler.Tests;

public sealed partial class UiWindowConstructionTests
{
    [EnduranceFact("QUARTZ_D1")]
    public async Task d1_UpgradeCopyTwice()
    {
        var root = Directory.CreateTempSubdirectory("Quartz-D1-");
        try
        {
            var server = new EnduranceServer(root, 15296);
            var path = Path.Combine(root.FullName, "15296", "quartz.db");
            using var copy = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = path, Pooling = false }.ToString());
            copy.Open();
            using (var source = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = Path.GetFullPath("../../../../Scheduler.Api/quartz.db", AppContext.BaseDirectory),
                Mode = SqliteOpenMode.ReadOnly, Pooling = false
            }.ToString()))
            {
                source.Open();
                source.BackupDatabase(copy);
            }

            using var sql = copy.CreateCommand();
            List<(string Group, string Name, bool Disabled, string Type, long? Next)> Snapshot()
            {
                sql.CommandText = """
                    SELECT j.job_group,j.job_name,json_extract(CAST(j.job_data AS TEXT),'$.IsDisabled'),
                           t.trigger_type,t.next_fire_time
                    FROM qrtz_job_details j LEFT JOIN qrtz_triggers t USING(sched_name,job_group,job_name)
                    WHERE t.next_fire_time IS NOT NULL AND j.job_class_name LIKE 'Scheduler.Core.Jobs.ProcessRunnerJob,%'
                    ORDER BY 1,2,4,5
                    """;
                using var reader = sql.ExecuteReader();
                var rows = new List<(string,string,bool,string,long?)>();
                while (reader.Read())
                    rows.Add((reader.GetString(0),reader.GetString(1),bool.TryParse(reader[2].ToString(), out var disabled) && disabled,
                        reader[3].ToString()!, reader.IsDBNull(4) ? null : reader.GetInt64(4)));
                return rows;
            }

            var before = Snapshot();
            sql.CommandText = """
                SELECT job_group,job_name,CAST(job_data AS TEXT) FROM qrtz_job_details
                WHERE job_class_name LIKE 'Scheduler.Core.Jobs.ProcessRunnerJob,%'
                """;
            var jobs = new HashSet<(string Group,string Name,bool Disabled)>();
            var definitions = new Dictionary<(string,string),Scheduler.Core.Models.TriggerDto[]>();
            using (var reader = sql.ExecuteReader())
            {
                while (reader.Read())
                {
                    using var data = System.Text.Json.JsonDocument.Parse(reader.GetString(2));
                    var map = data.RootElement;
                    jobs.Add((reader.GetString(0),reader.GetString(1),bool.Parse(map.GetProperty("IsDisabled").GetString()!)));
                    definitions.Add((reader.GetString(0),reader.GetString(1)),
                        System.Text.Json.JsonSerializer.Deserialize<Scheduler.Core.Models.TriggerDto[]>(map.GetProperty("OriginalTriggers").GetString()!)!);
                }
            }
            Assert.NotEmpty(jobs);
            // Never execute the original commands, even for overdue or startup triggers.
            sql.CommandText = """
                UPDATE qrtz_job_details SET job_data=CAST(json_set(CAST(job_data AS TEXT),
                  '$.FileName',$cmd,'$.Arguments','/d /c exit 0','$.WorkingDirectory','','$.IsHidden','True') AS BLOB)
                WHERE job_class_name LIKE 'Scheduler.Core.Jobs.ProcessRunnerJob,%'
                """;
            sql.Parameters.AddWithValue("$cmd", Path.Combine(Environment.SystemDirectory,"cmd.exe"));
            Assert.Equal(jobs.Count, sql.ExecuteNonQuery());
            Assert.Equal(0, server.Count("""
                SELECT count(*) FROM qrtz_triggers WHERE job_data IS NOT NULL AND
                EXISTS (SELECT 1 FROM json_each(CAST(job_data AS TEXT)) WHERE lower(key) IN ('filename','arguments','workingdirectory'))
                """));
            var starts = server.Count("SELECT count(*) FROM JobExecutionLogs WHERE EventId=129");
            var now = DateTime.UtcNow.Ticks;
            using var api = new SchedulerApiService(server.Url);
            for (int pass = 1; pass <= 2; pass++)
            {
                try
                {
                    await server.StartAsync();
                    await Task.Delay(4000);
                    var previous = api.Instance;
                    await api.RefreshInstanceAsync();
                    Assert.NotNull(api.Instance);
                    Assert.NotEqual(Guid.Empty, api.Instance.InstanceId);
                    if (pass == 2) Assert.True(previous == api.Instance);
                    var actual = await api.GetAllJobsAsync();
                    Assert.Equal(jobs.Count, actual.Count);
                    Assert.True(jobs.SetEquals(actual.Select(j => (j.JobGroup,j.JobName,j.State == "已停用"))));
                    var after = Snapshot();
                    foreach (var job in actual)
                    {
                        var original = definitions[(job.JobGroup,job.JobName)];
                        Assert.True(original.Select(t => (t.TriggerName,t.TriggerGroup,t.TriggerType))
                            .SequenceEqual(job.Triggers.Select(t => (t.TriggerName,t.TriggerGroup,t.TriggerType))));
                    }
                    Assert.True(before.Select(t => (t.Group,t.Name,t.Type)).SequenceEqual(after.Select(t => (t.Group,t.Name,t.Type))));
                    var changed = before.Zip(after).Where(p => p.First.Next != p.Second.Next).ToList();
                    Assert.All(changed, p => Assert.True(!p.First.Disabled && p.First.Next < now && p.Second.Next >= now));
                    Assert.True(server.Count("SELECT count(*) FROM SchemaMigrations") > 0);
                    Assert.True(server.Count("SELECT count(*) FROM JobRunSummary") > 0);
                    Assert.Contains(actual, j => j.LastRunResult != null);
                    using var http = new System.Net.Http.HttpClient { BaseAddress = new Uri(server.Url) };
                    sql.CommandText = "SELECT FireTimeUtc FROM JobExecutionLogs ORDER BY Id LIMIT 1";
                    var date = DateTime.Parse((string)sql.ExecuteScalar()!).Date;
                    var logs = await http.GetStringAsync($"api/logs?onlyResults=false&fromUtc={date:yyyy-MM-dd}&toUtc={date.AddDays(2):yyyy-MM-dd}");
                    Assert.True(logs.Length > 2);
                    var runs = server.Count("SELECT count(*) FROM JobExecutionLogs WHERE EventId=129") - starts;
                    Console.WriteLine($"pass={pass} jobs={jobs.Count} disabled={jobs.Count(j=>j.Disabled)} definitions={definitions.Values.Sum(a=>a.Length)} pending={before.Count} advanced={changed.Count} starts={runs}");
                    Assert.InRange(runs,0,before.Count);
                }
                finally { server.Stop(); }
            }
        }
        finally { root.Delete(true); }
    }
}
