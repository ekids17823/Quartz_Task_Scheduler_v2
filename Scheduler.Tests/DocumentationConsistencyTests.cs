using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace Scheduler.Tests;

/// <summary>
/// 驗證 F-8 文件同步更新與產品專案套件版本未變更的一致性測試。
/// </summary>
public class DocumentationConsistencyTests
{
    [Theory]
    [InlineData("01_前端使用者操作手冊.md")]
    [InlineData("09_版本更新說明.md")]
    public void d9_SummaryExamples(string file)
    {
        var text = File.ReadAllText(Path.Combine(FindRepoRoot(), "docs", file));
        foreach (var (fields, label) in new[]
        {
            ("? * MON-FRI", "星期一至星期五"), ("? * 2-6", "星期一至星期五"),
            ("? * MON,WED,FRI", "星期一、星期三、星期五"), ("? * 1-7", "每天"),
            ("1 JAN-MAR ?", "一月至三月")
        })
        {
            var dto = new Scheduler.Core.Models.TriggerDto { CronExpression = $"0 30 7 {fields}" };
            Assert.Contains(label, dto.HumanDescription);
            Assert.Contains($"「{label}」", text);
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "QuartzTaskScheduler.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("找不到包含 QuartzTaskScheduler.slnx 的專案根目錄。");
    }

    [Fact]
    public void d_Round8TimelineAndTimeFormats()
    {
        var docs = Path.Combine(FindRepoRoot(), "docs");
        var manual = File.ReadAllText(Path.Combine(docs, "01_前端使用者操作手冊.md"));
        var notes = File.ReadAllText(Path.Combine(docs, "09_版本更新說明.md"));
        var start = notes.IndexOf("**第 8 輪", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var section = notes[start..notes.IndexOf("**第 7 輪", start, StringComparison.Ordinal)];
        Assert.Contains("U-18", section);
        Assert.Contains("U-22", section);
        Assert.Contains("既有紀錄文字", section);
        Assert.Contains("14:05:00", manual);
        var timeline = manual[manual.IndexOf("## 17. 未來排程時間軸", StringComparison.Ordinal)..];
        foreach (var term in new[] { "滑鼠", "12 px", "雙擊", "←／→", "Home", "End", "Enter" })
        {
            Assert.Contains(term, timeline);
            Assert.Contains(term, section);
        }
        foreach (var term in new[] { "24 小時制", "yyyy/MM/dd HH:mm:ss", "秒數不為 0", "0930", "上午 9:30", "下午 2:05" })
        {
            Assert.Contains(term, manual);
            Assert.Contains(term, section);
        }
    }

    [Fact]
    public void u22_NoMeridiemFormats()
    {
        var root = FindRepoRoot();
        foreach (var project in Directory.EnumerateDirectories(root, "Scheduler.*"))
        {
            if (Path.GetFileName(project) == "Scheduler.Tests") continue;
            var sources = Directory.EnumerateFiles(project, "*", SearchOption.AllDirectories)
                .Where(path => Path.GetExtension(path) is ".cs" or ".xaml")
                .Where(path => !path.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"));
            foreach (var file in sources)
                Assert.False(Regex.IsMatch(File.ReadAllText(file), @"(?<![a-zA-Z])tt(?![a-zA-Z])|tt[hH]|[hHms]tt\b"), file);
        }
    }

    [Fact]
    public void u23_ManualsAndRound6NotesDescribeThemeAndStatusIcons()
    {
        var root = FindRepoRoot();
        var notes = File.ReadAllText(Path.Combine(root, "docs", "09_版本更新說明.md"));
        var start = notes.IndexOf("### 第 6 輪 UI 改善", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var section = notes[start..].Split("\n### ", 2)[0];
        foreach (var id in new[] { "U-23a", "U-23b", "U-23c" })
            Assert.Contains(id, section);

        foreach (var text in new[] { section, File.ReadAllText(Path.Combine(root, "USER_MANUAL.md")),
            File.ReadAllText(Path.Combine(root, "docs", "01_前端使用者操作手冊.md")) })
        {
            foreach (var term in new[] { "跟隨 Windows 的應用程式模式", "淺色", "深色", "已開啟", "選取", "勾號", "驚嘆號" })
                Assert.Contains(term, text);
        }
    }

    [Fact]
    public void u1_u21_Round5ManualsAndReleaseNotesMatchUi()
    {
        var root = FindRepoRoot();
        var notes = File.ReadAllText(Path.Combine(root, "docs", "09_版本更新說明.md"));
        var start = notes.IndexOf("### 第 5 輪 UI 改善", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var section = notes[start..].Split("\n### ", 2)[0];
        var documented = Regex.Matches(section, @"U-(\d+)\b")
            .Select(match => int.Parse(match.Groups[1].Value)).Order().ToArray();
        Assert.Equal(Enumerable.Range(1, 21).Where(id => id != 18).ToArray(), documented);

        foreach (var path in new[] { "docs/01_前端使用者操作手冊.md", "USER_MANUAL.md" })
        {
            var manual = File.ReadAllText(Path.Combine(root, path));
            foreach (var label in new[] { "更多", "建立排程", "儲存變更", "預覽中…",
                "執行限制", "補跑與重試", "輸出與結果", "已選 9 · 將匯入 0 · 略過 9" })
                Assert.Contains(label, manual);
            Assert.DoesNotContain("儲存設定", manual);
        }
    }

    [Fact]
    public void F8_ReleaseNotesAndUpdatedDocs_ExistWithExpectedSectionsAndNoDeprecatedClaims()
    {
        var root = FindRepoRoot();

        // 1. 驗證 docs/09_版本更新說明.md 存在且七個規定章節齊全
        var releaseNotesPath = Path.Combine(root, "docs", "09_版本更新說明.md");
        Assert.True(File.Exists(releaseNotesPath), "docs/09_版本更新說明.md 必須存在。");
        var releaseNotes = File.ReadAllText(releaseNotesPath);

        string[] requiredHeadings =
        {
            "## 1. 更新總覽",
            "## 2. 行為變更",
            "## 3. 新功能操作說明",
            "## 4. 設定檔變更",
            "## 5. API 變更",
            "## 6. 升級步驟",
            "## 7. 目前不支援的項目"
        };
        foreach (var heading in requiredHeadings)
        {
            Assert.Contains(heading, releaseNotes);
        }

        // 2. 總覽表需涵蓋 06 R-01..R-22 / N-01..N-16 / MG / RT、07 B-1..B-9 / m-1..m-4、08 F-0..F-8
        for (int r = 1; r <= 22; r++)
        {
            Assert.Contains($"R-{r:D2}", releaseNotes);
        }
        for (int n = 1; n <= 16; n++)
        {
            Assert.Contains($"N-{n:D2}", releaseNotes);
        }
        Assert.Contains("MG", releaseNotes);
        Assert.Contains("RT", releaseNotes);
        for (int b = 1; b <= 9; b++)
        {
            Assert.Contains($"B-{b}", releaseNotes);
        }
        for (int m = 1; m <= 4; m++)
        {
            Assert.Contains($"m-{m}", releaseNotes);
        }
        for (int f = 0; f <= 8; f++)
        {
            Assert.Contains($"F-{f}", releaseNotes);
        }

        // 3. appsettings.json 與 API 端點需與程式碼現況一致出現於文件
        string[] expectedConfigAndRoutes =
        {
            "DefaultMaxCapturedKB",
            "MaxFileSizeMB",
            "MaxTotalSizeMB",
            "MisfireThresholdSeconds",
            "DatabaseBackup",
            "KeepCount",
            "/api/triggers/preview",
            "/api/admin/rebuild-triggers",
            "/api/admin/backup",
            "/api/windows-tasks",
            "convert-local",
            "/output"
        };
        foreach (var token in expectedConfigAndRoutes)
        {
            Assert.Contains(token, releaseNotes);
        }

        // 4. 驗證 00～04、09、README.md 與 USER_MANUAL.md 皆具備各自的版本日期且不含警語或過時敘述
        string[] updatedDocPaths =
        {
            Path.Combine(root, "docs", "00_交接文件入口.md"),
            Path.Combine(root, "docs", "01_前端使用者操作手冊.md"),
            Path.Combine(root, "docs", "02_後端開發實作說明.md"),
            Path.Combine(root, "docs", "03_部署維運與測試手冊.md"),
            Path.Combine(root, "docs", "04_關鍵字索引.md"),
            releaseNotesPath,
            Path.Combine(root, "README.md"),
            Path.Combine(root, "USER_MANUAL.md")
        };

        foreach (var docPath in updatedDocPaths)
        {
            Assert.True(File.Exists(docPath), $"文件不存在：{docPath}");
            var content = File.ReadAllText(docPath);
            var version = Path.GetFileName(docPath) is "01_前端使用者操作手冊.md" or "09_版本更新說明.md"
                ? "2026-12-13" : "2026-12-12";
            Assert.Contains($"文件版本：{version}", content);
            Assert.DoesNotContain("注意：", content);
            Assert.DoesNotContain("⚠️", content);
            Assert.DoesNotContain("🚨", content);
            Assert.DoesNotContain("7 日強制過濾防護機制", content);
            Assert.False(Regex.IsMatch(content, @"\b(325|329)\b"), $"文件 {Path.GetFileName(docPath)} 包含錯誤的 EventId 325/329。");
        }

        // 5. 抽驗各目標文件核心補充內容
        var doc01 = File.ReadAllText(Path.Combine(root, "docs", "01_前端使用者操作手冊.md"));
        Assert.Contains("Export-ScheduledTask", doc01);
        Assert.Contains("API 啟動時", doc01);
        Assert.Contains("匯入前檢視", doc01);

        var doc02 = File.ReadAllText(Path.Combine(root, "docs", "02_後端開發實作說明.md"));
        Assert.Contains("SystemJobs", doc02);
        Assert.Contains("JobDataMapExtensions", doc02);
        Assert.Contains("JobRunSummary", doc02);
        Assert.Contains("JobExecutionOutputs", doc02);
        Assert.Contains("Channel", doc02);

        var doc03 = File.ReadAllText(Path.Combine(root, "docs", "03_部署維運與測試手冊.md"));
        Assert.Contains("DefaultMaxCapturedKB", doc03);
        Assert.Contains("DatabaseBackup", doc03);
        Assert.Contains("seed-stress-data.ps1", doc03);
    }

    [Fact]
    public void D1_Batch11DocsAndReleaseNotes_ContainExpectedSectionsAndNoAlertWords()
    {
        var root = FindRepoRoot();
        var releaseNotes = File.ReadAllText(Path.Combine(root, "docs", "09_版本更新說明.md"));
        string[] requiredTokens09 =
        {
            "略過已存在",
            "Path.GetDirectoryName(FileName)",
            "RedirectStandardInput",
            "顯示進階設定",
            "/rename",
            "/api/logs",
            "/api/admin/status",
            "/api/windows-tasks/disable",
            "/api/schedule/upcoming",
            "ApiExePath"
        };
        foreach (var token in requiredTokens09)
        {
            Assert.Contains(token, releaseNotes);
        }

        var doc01 = File.ReadAllText(Path.Combine(root, "docs", "01_前端使用者操作手冊.md"));
        Assert.Contains("隱藏模式下程式無法讀取鍵盤輸入", doc01);
        Assert.Contains("執行紀錄查詢", doc01);
        Assert.Contains("系統狀態", doc01);
        Assert.Contains("未來排程時間軸", doc01);

        var doc02 = File.ReadAllText(Path.Combine(root, "docs", "02_後端開發實作說明.md"));
        Assert.Contains("JobRenameService", doc02);
        Assert.Contains("JobChangeDescriber", doc02);
        Assert.Contains("UpcomingScheduleService", doc02);
        Assert.Contains("ComWindowsTaskDisabler", doc02);
    }

    [Fact]
    public void F8_ProductProjects_PackageReferencesUnchanged()
    {
        var root = FindRepoRoot();

        AssertPackageSet(
            Path.Combine(root, "Scheduler.Core", "Scheduler.Core.csproj"),
            ("Microsoft.Data.Sqlite", "10.0.16"),
            ("Microsoft.Extensions.Configuration.Abstractions", "10.0.5"),
            ("Quartz", "3.16.1"));

        AssertPackageSet(
            Path.Combine(root, "Scheduler.Api", "Scheduler.Api.csproj"),
            ("Microsoft.AspNetCore.OpenApi", "8.0.25"),
            ("Microsoft.Data.Sqlite", "10.0.16"),
            ("Quartz.AspNetCore", "3.16.1"),
            ("Quartz.Serialization.Json", "3.16.1"),
            ("Swashbuckle.AspNetCore", "6.6.2"));

        AssertPackageSet(
            Path.Combine(root, "Scheduler.Ui", "Scheduler.Ui.csproj"),
            ("CommunityToolkit.Mvvm", "8.4.1"),
            ("WPF-UI", "4.2.0"));
    }

    private static void AssertPackageSet(string csprojPath, params (string Id, string Version)[] expected)
    {
        var doc = XDocument.Load(csprojPath);
        var actual = doc.Descendants("PackageReference")
            .Select(e => (
                Id: (string?)e.Attribute("Include") ?? string.Empty,
                Version: (string?)e.Attribute("Version") ?? string.Empty))
            .OrderBy(x => x.Id, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var orderedExpected = expected
            .OrderBy(x => x.Id, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        Assert.Equal(orderedExpected, actual);
    }
}
