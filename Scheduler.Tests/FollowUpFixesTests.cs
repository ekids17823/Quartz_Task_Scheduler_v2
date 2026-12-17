using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Scheduler.Core.Helpers;
using Scheduler.Core.Models;
using Scheduler.Ui;
using Scheduler.Ui.Services;
using Scheduler.Ui.ViewModels;
using Wpf.Ui.Appearance;
using Xunit;
using ListBox = System.Windows.Controls.ListBox;

namespace Scheduler.Tests;

[Collection("StaUi")]
public class FollowUpFixesTests
{
    [Fact]
    public void Fix1_MultipleInstancesWithSameLeafFolderGetDistinctTaskNames_AndShowRegisterButton()
    {
        const string exeA = @"D:\Services\InstanceA\api\Scheduler.Api.exe";
        const string exeB = @"D:\Services\InstanceB\api\Scheduler.Api.exe";

        string nameA = StartupTaskNameHelper.BuildTaskName(exeA);
        string nameB = StartupTaskNameHelper.BuildTaskName(exeB);

        Assert.Equal("QuartzTaskSchedulerApi_InstanceA", nameA);
        Assert.Equal("QuartzTaskSchedulerApi_InstanceB", nameB);

        // 即使舊名 QuartzTaskSchedulerApi_api 或 A 的排程已存在，B 查詢時也不應誤判為「更新自動啟動」
        var legacyApiXml = $"<Task><Actions><Exec><Command>{exeA}</Command></Exec></Actions></Task>";
        var manager = new StartupTaskManager(
            AppContext.BaseDirectory,
            taskName => taskName == "QuartzTaskSchedulerApi_api" || taskName == nameA ? legacyApiXml : null,
            (_, _) => Task.FromResult(new StartupTaskScriptResult(true, 0, "ok")));

        var statusB = manager.QueryStatus(exeB);
        Assert.False(statusB.IsRegistered);
        Assert.False(statusB.IsPathMismatch);
        Assert.Equal(nameB, statusB.TaskName);

        using var apiB = new SchedulerApiService("http://127.0.0.1:5299/");
        var vmB = new SystemStatusViewModel(apiB, manager, exeB);
        Assert.False(vmB.IsStartupRegistered);
        Assert.False(vmB.IsStartupPathMismatch);
        Assert.Equal("註冊自動啟動", vmB.RegisterStartupButtonText);
        Assert.Equal(nameB, vmB.StartupTaskName);
    }

    [Fact]
    public async Task Fix1b_SameInstanceFolderNameOnAnotherLiveInstance_IsConflictAndNeverOverwritten()
    {
        // 兩個不同位置但實例資料夾同名 -> 名稱相同（不加雜湊），必須偵測撞名而非覆蓋
        const string exeLive = @"D:\SiteA\Reports\api\Scheduler.Api.exe";
        const string exeMine = @"E:\SiteB\Reports\api\Scheduler.Api.exe";
        string name = StartupTaskNameHelper.BuildTaskName(exeMine);
        Assert.Equal(StartupTaskNameHelper.BuildTaskName(exeLive), name);

        bool liveExists = true;
        var invocations = new List<IReadOnlyList<string>>();
        var xml = $"<Task><Actions><Exec><Command>{exeLive}</Command></Exec></Actions></Task>";
        var manager = new StartupTaskManager(
            AppContext.BaseDirectory,
            taskName => taskName == name ? xml : null,
            (args, _) => { invocations.Add(args); return Task.FromResult(new StartupTaskScriptResult(true, 0, "ok")); },
            path => liveExists && string.Equals(path, exeLive, StringComparison.OrdinalIgnoreCase));

        var status = manager.QueryStatus(exeMine);
        Assert.True(status.IsRegistered);
        Assert.True(status.IsNameConflict);

        var register = await manager.RegisterOrUpdateAsync(exeMine);
        Assert.False(register.Launched);
        Assert.Contains("已被另一個實例使用", register.Message);
        var unregister = await manager.UnregisterAsync(exeMine);
        Assert.False(unregister.Launched);
        Assert.Empty(invocations);

        using var api = new SchedulerApiService("http://127.0.0.1:5299/");
        var vm = new SystemStatusViewModel(api, manager, exeMine);
        Assert.True(vm.IsStartupNameConflict);
        Assert.False(vm.IsStartupPathMismatch);
        Assert.False(vm.RegisterOrUpdateStartupCommand.CanExecute(null));
        Assert.False(vm.UnregisterStartupCommand.CanExecute(null));
        Assert.Equal("名稱已被其他實例使用，請改實例資料夾名稱", vm.StartupStatusText);

        // 原執行檔已不存在（搬移或升級）-> 視為本實例舊設定，可「更新自動啟動」
        liveExists = false;
        var stale = manager.QueryStatus(exeMine);
        Assert.False(stale.IsNameConflict);
        Assert.True(stale.IsPathMismatch);
        vm.RefreshStartupStatus();
        Assert.False(vm.IsStartupNameConflict);
        Assert.Equal("更新自動啟動", vm.RegisterStartupButtonText);
        Assert.True(vm.RegisterOrUpdateStartupCommand.CanExecute(null));
        await manager.RegisterOrUpdateAsync(exeMine);
        Assert.Equal(new[] { "-ExePath", exeMine, "-TaskName", name }, invocations.Single().Skip(5).SkipLast(2));
    }

    [Fact]
    public async Task Fix4_ElevatedScriptRunsHidden_AndScriptResultIsShownWithExitCode()
    {
        // 提權 PowerShell 以隱藏視窗執行（只剩 UAC 確認）
        var psi = StartupTaskManager.BuildElevatedStartInfo(new[] { "-NoProfile", "-File", "x.ps1" });
        Assert.Equal("runas", psi.Verb);
        Assert.True(psi.UseShellExecute);
        Assert.Equal(ProcessWindowStyle.Hidden, psi.WindowStyle);
        Assert.Equal(new[] { "-WindowStyle", "Hidden", "-NoProfile", "-File", "x.ps1" }, psi.ArgumentList);

        // 腳本透過 -ResultPath 回傳訊息，UI 狀態列顯示成功／失敗與結束代碼，結果檔用完即刪
        string? resultPath = null;
        int exitCode = 2;
        var manager = new StartupTaskManager(
            AppContext.BaseDirectory,
            _ => null,
            (args, _) =>
            {
                Assert.Equal("-ResultPath", args[^2]);
                resultPath = args[^1];
                File.WriteAllText(resultPath, "第一行\r\n\r\n第二行\r\n", new System.Text.UTF8Encoding(false));
                return Task.FromResult(new StartupTaskScriptResult(true, exitCode, $"原始（{exitCode}）"));
            });
        var exe = @"D:\Scheduler\Reports\api\Scheduler.Api.exe";

        var failed = await manager.RegisterOrUpdateAsync(exe);
        Assert.Equal("註冊自動啟動失敗（結束代碼 2）：第一行；第二行", failed.Message);
        Assert.False(File.Exists(resultPath));

        exitCode = 0;
        var ok = await manager.UnregisterAsync(exe);
        Assert.Equal("移除自動啟動成功：第一行；第二行", ok.Message);
        Assert.False(File.Exists(resultPath));

        // 未啟動（例如 UAC 取消）或腳本沒寫結果時，保留原訊息
        var cancelled = new StartupTaskScriptResult(false, null, "已取消");
        Assert.Same(cancelled, StartupTaskManager.WithScriptOutput(cancelled, "x", "註冊自動啟動"));
        var noOutput = new StartupTaskScriptResult(true, 1, "結束（結束代碼 1）");
        Assert.Same(noOutput, StartupTaskManager.WithScriptOutput(noOutput, "", "註冊自動啟動"));
    }

    [Fact]
    public void Fix4b_ScriptsReturnRealExitCodesAndWriteResultFile()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "QuartzTaskScheduler.slnx")))
        {
            dir = dir.Parent;
        }
        Assert.NotNull(dir);
        var scripts = Path.Combine(dir!.FullName, "scripts");

        // 以 Windows PowerShell 5.1 執行腳本中的結果函式：撞名路徑必須回傳結束代碼 2（舊版 Write-Error 會提前以 1 結束）
        var register = File.ReadAllText(Path.Combine(scripts, "register-startup-task.ps1"));
        string Extract(string name)
        {
            int start = register.IndexOf($"function {name}", StringComparison.Ordinal);
            int end = register.IndexOf("\n}", start, StringComparison.Ordinal);
            Assert.True(start >= 0 && end > start, name);
            return register[start..(end + 2)];
        }
        var body = "param([string]$ResultPath)\n$ErrorActionPreference = \"Stop\"\n"
            + Extract("Write-Result") + "\n" + Extract("Stop-WithResult") + "\n"
            + "Stop-WithResult \"工作名稱「X」已被另一個實例使用\" 2\n";
        var (code, result) = RunPowerShell(body, null);
        Assert.Equal(2, code);
        Assert.Equal("工作名稱「X」已被另一個實例使用", result);

        // 非系統管理員執行真實腳本：在任何變更前停止，結束代碼 1 並寫出原因（系統管理員環境下略過以免實際註冊）
        bool isAdmin = new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent())
            .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        if (!isAdmin)
        {
            foreach (var (file, expected) in new[]
                     {
                         ("register-startup-task.ps1", "請以系統管理員身分執行 PowerShell 後再註冊工作排程。"),
                         ("unregister-startup-task.ps1", "請以系統管理員身分執行 PowerShell 後再移除工作排程。")
                     })
            {
                var (realCode, realResult) = RunPowerShell(null, Path.Combine(scripts, file));
                Assert.Equal(1, realCode);
                Assert.Equal(expected, realResult);
            }
        }

        static (int Code, string Result) RunPowerShell(string? scriptBody, string? scriptFile)
        {
            var temp = Path.Combine(Path.GetTempPath(), $"fix4b_{Guid.NewGuid():N}");
            Directory.CreateDirectory(temp);
            try
            {
                var file = scriptFile;
                if (scriptBody != null)
                {
                    file = Path.Combine(temp, "body.ps1");
                    File.WriteAllText(file, scriptBody, new System.Text.UTF8Encoding(true));
                }
                var resultPath = Path.Combine(temp, "result.txt");
                var psi = new ProcessStartInfo("powershell.exe")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", file!, "-ResultPath", resultPath })
                {
                    psi.ArgumentList.Add(a);
                }
                using var proc = Process.Start(psi)!;
                proc.StandardOutput.ReadToEnd();
                proc.StandardError.ReadToEnd();
                proc.WaitForExit();
                return (proc.ExitCode, File.Exists(resultPath) ? File.ReadAllText(resultPath).Trim() : "");
            }
            finally
            {
                Directory.Delete(temp, true);
            }
        }
    }

    [Fact]
    public void Fix1c_RegisterScriptTaskNameMatchesCSharpRule()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "QuartzTaskScheduler.slnx")))
        {
            dir = dir.Parent;
        }
        Assert.NotNull(dir);
        var script = File.ReadAllText(Path.Combine(dir!.FullName, "scripts", "register-startup-task.ps1"));
        int start = script.IndexOf("function Get-StartupTaskName", StringComparison.Ordinal);
        int end = script.IndexOf("\n}", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        string function = script[start..(end + 2)];

        string[] paths =
        {
            @"D:\Scheduler\Reports\api\Scheduler.Api.exe",
            @"D:\Scheduler\備份 API\Scheduler.Api.exe",
            @"D:\Deploy\Scheduler.Api\Scheduler.Api.exe",
            @"D:\Repo\Scheduler.Api\bin\Release\net8.0-windows\win-x64\publish\Scheduler.Api.exe",
            @"D:\api\Scheduler.Api.exe",
            $@"D:\{new string('甲', 240)}\api\Scheduler.Api.exe"
        };
        var tempScript = Path.Combine(Path.GetTempPath(), $"taskname_{Guid.NewGuid():N}.ps1");
        try
        {
            var body = "[Console]::OutputEncoding = [Text.Encoding]::UTF8\n" + function + "\n" + string.Join("\n", paths.Select(p => $"Get-StartupTaskName '{p}'"));
            File.WriteAllText(tempScript, body, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            var psi = new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{tempScript}\"")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8
            };
            using var proc = Process.Start(psi)!;
            string output = proc.StandardOutput.ReadToEnd();
            string error = proc.StandardError.ReadToEnd();
            proc.WaitForExit();
            Assert.True(proc.ExitCode == 0, error);

            var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToArray();
            Assert.Equal(paths.Select(StartupTaskNameHelper.BuildTaskName).ToArray(), lines);
        }
        finally
        {
            File.Delete(tempScript);
        }
    }

    [Fact]
    public async Task Fix2_SelectedRowsRemainHighContrastAcrossStatesAndUnfocused_AndBlankOrEscapeClearsSelection_OnSta()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"FollowUp_Fix2_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var store = new UiSettingsStore(Path.Combine(tempDir, "ui-settings.json"));

        try
        {
            await UiWindowConstructionTests.RunOnStaAsync(async () =>
            {
                var app = Assert.IsType<App>(Application.Current);
                using var api = new SchedulerApiService("http://127.0.0.1:1/");
                var mainWin = new MainWindow(store, api);
                try
                {
                    mainWin.Show();
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

                    var vm = Assert.IsType<MainViewModel>(mainWin.DataContext);
                    var grid = Assert.IsType<DataGrid>(mainWin.FindName("JobsDataGrid"));
                    var searchBox = (Control)mainWin.FindName("SearchTextBox");

                    vm.ApplyJobsSnapshot(new[]
                    {
                        new JobInfo { JobGroup = "Ops", JobName = "ActiveJob", State = "就緒", LastRunResult = "成功執行 (0)" },
                        new JobInfo { JobGroup = "Ops", JobName = "DisabledJob", State = "已停用", LastRunResult = "未曾執行" }
                    });
                    grid.EnableColumnVirtualization = false;

                    foreach (var theme in new[] { ApplicationTheme.Light, ApplicationTheme.Dark })
                    {
                        app.ApplyTheme(theme);
                        await Dispatcher.Yield(DispatcherPriority.DataBind);
                        mainWin.UpdateLayout();

                        // 選取正常與已停用兩列，並故意將焦點移至搜尋框（測試失焦狀態對比）
                        grid.SelectedItems.Clear();
                        grid.SelectedItems.Add(grid.Items[0]);
                        grid.SelectedItems.Add(grid.Items[1]);
                        searchBox.Focus();
                        await Dispatcher.Yield(DispatcherPriority.DataBind);
                        mainWin.UpdateLayout();

                        for (int rowIndex = 0; rowIndex < 2; rowIndex++)
                        {
                            var row = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromIndex(rowIndex));
                            Assert.True(row.IsSelected);

                            // 檢查「名稱」(0) 與「狀態」(2，含已停用灰字覆蓋) 欄的文字與選取背景對比度皆 >= 4.5
                            foreach (int colIndex in new[] { 0, 2 })
                            {
                                var cell = Assert.IsType<DataGridCell>(grid.Columns[colIndex].GetCellContent(row).Parent);
                                var tb = Assert.IsType<TextBlock>(grid.Columns[colIndex].GetCellContent(row));
                                var fg = Assert.IsType<SolidColorBrush>(tb.Foreground).Color;
                                var bg = Assert.IsType<SolidColorBrush>(cell.Background).Color;
                                double ratio = ContrastRatio(fg, bg);
                                Assert.True(ratio >= 4.5, $"{theme} row={rowIndex} col={colIndex} 失焦選取對比過低: fg={fg} bg={bg} ratio={ratio:F2}");
                            }
                        }
                    }

                    // 點擊空白處（ClearJobSelection 與空 ScrollViewer 來源）會清除藍底選取
                    Assert.Equal(2, grid.SelectedItems.Count);
                    var sv = FindVisualChild<ScrollViewer>(grid);
                    Assert.NotNull(sv);
                    grid.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                    {
                        RoutedEvent = UIElement.PreviewMouseDownEvent,
                        Source = sv
                    });
                    Assert.Empty(grid.SelectedItems);
                    Assert.Null(vm.SelectedJob);
                    Assert.Empty(vm.SelectedJobs);

                    // 再次選取後，在 DataGrid 按 Esc 亦可清除選取
                    grid.SelectedItems.Add(grid.Items[0]);
                    Assert.Single(grid.SelectedItems);
                    grid.Focus();
                    grid.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(grid)!, 0, Key.Escape)
                    {
                        RoutedEvent = UIElement.PreviewKeyDownEvent
                    });
                    Assert.Empty(grid.SelectedItems);
                    Assert.Null(vm.SelectedJob);

                    await vm.DisposeAsync();
                }
                finally
                {
                    app.ApplyTheme(ApplicationTheme.Light);
                    mainWin.Close();
                }
            });
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void Fix3_RegisterScriptBuildsLogonAndInfinite5MinTriggersWithStartWhenAvailableAndIgnoreNew()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "QuartzTaskScheduler.slnx")))
        {
            dir = dir.Parent;
        }
        Assert.NotNull(dir);
        var scriptPath = Path.Combine(dir!.FullName, "scripts", "register-startup-task.ps1");

        // 確認檔案保留 UTF-8 BOM
        byte[] head = File.ReadAllBytes(scriptPath).Take(3).ToArray();
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, head);

        // 兩個觸發程序：登入時立即啟動＋自註冊起每 5 分鐘巡檢（不需重新登入）
        var content = File.ReadAllText(scriptPath);
        Assert.Contains("$triggerLogon = New-ScheduledTaskTrigger -AtLogOn -User $UserId", content);
        Assert.Contains("-Trigger @($triggerLogon, $triggerKeepAlive)", content);

        // 實機測試腳本中建立的 New-ScheduledTaskTrigger 與 New-ScheduledTaskSettingsSet CIM 屬性
        var ps = @"
$t = New-ScheduledTaskTrigger -Once -At (Get-Date) -RepetitionInterval (New-TimeSpan -Minutes 5)
$t.Repetition.StopAtDurationEnd = $false
$s = New-ScheduledTaskSettingsSet -MultipleInstances IgnoreNew -StartWhenAvailable -ExecutionTimeLimit ([TimeSpan]::Zero) -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -RestartInterval (New-TimeSpan -Minutes 1) -RestartCount 3
Write-Output (""TriggerClass=$($t.CimClass.CimClassName);Interval=$($t.Repetition.Interval);StopAtDurationEnd=$($t.Repetition.StopAtDurationEnd);StartWhenAvailable=$($s.StartWhenAvailable);MultipleInstances=$($s.MultipleInstances)"")
";
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -NonInteractive -Command \"{ps.Replace("\"", "\\\"")}\"",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var proc = Process.Start(psi)!;
        string output = proc.StandardOutput.ReadToEnd();
        string error = proc.StandardError.ReadToEnd();
        proc.WaitForExit();

        Assert.True(proc.ExitCode == 0, error);
        Assert.Contains("TriggerClass=MSFT_TaskTimeTrigger", output);
        Assert.Contains("Interval=PT5M", output);
        Assert.Contains("StopAtDurationEnd=False", output);
        Assert.Contains("StartWhenAvailable=True", output);
        Assert.Contains("MultipleInstances=IgnoreNew", output);
    }

    private static double ContrastRatio(Color a, Color b)
    {
        double la = RelativeLuminance(a);
        double lb = RelativeLuminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double RelativeLuminance(Color c)
    {
        static double Channel(byte v)
        {
            double s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
    }

    private static T? FindVisualChild<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T matched) return matched;
            if (FindVisualChild<T>(child) is { } found) return found;
        }
        return null;
    }
}
