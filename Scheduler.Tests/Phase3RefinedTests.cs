using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Scheduler.Core.Models;
using Scheduler.Ui;
using Scheduler.Ui.Services;
using Scheduler.Ui.ViewModels;
using Xunit;

namespace Scheduler.Tests;

[Collection("StaUi")]
public class Phase3RefinedTests
{
    private static readonly Regex LegacyParenthesizedMnemonicRegex = new(@"\([A-Z]\)", RegexOptions.Compiled);

    [Fact]
    public void CoreA_AddJobAlwaysExpanded_AndEditTriggerUsesDedicatedPreference_OnSta()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"Phase3_CoreA_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var store = new UiSettingsStore(Path.Combine(tempDir, "ui-settings.json"));

        try
        {
            UiWindowConstructionTests.RunOnSta(() =>
            {
                var jobVm = new AddJobViewModel(null, null, store);
                var jobWin = new AddJobWindow(jobVm, store);
                var trigVm1 = new EditTriggerViewModel(null, null, store);
                var trigWin = new EditTriggerWindow(trigVm1);

                try
                {
                    jobWin.ApplyTemplate();
                    trigWin.ApplyTemplate();

                    // AddJobWindow 不再提供全域顯示進階設定開關，「設定」分頁區塊永遠展開
                    Assert.Null(jobWin.FindName("ShowAdvancedSettingsCheckBox"));
                    var advJobPanel = Assert.IsType<StackPanel>(jobWin.FindName("AdvancedJobSettingsPanel"));
                    Assert.Equal(Visibility.Visible, advJobPanel.Visibility);

                    // EditTriggerWindow 使用獨立的 ShowTriggerAdvancedSettings，與 ShowAdvancedSettings 分離
                    Assert.False(trigVm1.ShowAdvancedSettings);
                    trigVm1.ShowAdvancedSettings = true;

                    var loaded = store.Load();
                    Assert.True(loaded.ShowTriggerAdvancedSettings);
                    Assert.False(loaded.ShowAdvancedSettings);

                    var trigVm2 = new EditTriggerViewModel(null, null, store);
                    Assert.True(trigVm2.ShowAdvancedSettings);
                }
                finally
                {
                    jobWin.Close();
                    trigWin.Close();
                }
            });
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public async Task Item06_MnemonicsUseWpfAccessKeyAndHaveNoLegacyBracketsOrCollisions_OnSta()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"Phase3_06_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var store = new UiSettingsStore(Path.Combine(tempDir, "ui-settings.json"));

        try
        {
            await UiWindowConstructionTests.RunOnStaAsync(async () =>
            {
                var trigWin = new EditTriggerWindow(new EditTriggerViewModel(null, null, store));
                var jobWin = new AddJobWindow(new AddJobViewModel(null, null, store), store);
                var mainWin = new MainWindow(store);

                try
                {
                    var trigVm = Assert.IsType<EditTriggerViewModel>(trigWin.DataContext);
                    trigVm.ShowAdvancedSettings = true;
                    trigWin.Show();
                    await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    trigWin.UpdateLayout();

                    var source = PresentationSource.FromVisual(trigWin);
                    Assert.NotNull(source);

                    var advBox = Assert.IsType<GroupBox>(trigWin.FindName("AdvancedTriggerGroupBox"));
                    Assert.Equal(Visibility.Visible, advBox.Visibility);

                    // 檢查 AccessKey 確實已在 EditTriggerWindow 的 PresentationSource 註冊（標準 _X 助記鍵）
                    Assert.True(AccessKeyManager.IsKeyRegistered(source, "N"));
                    Assert.True(AccessKeyManager.IsKeyRegistered(source, "I"));
                    Assert.True(AccessKeyManager.IsKeyRegistered(source, "D"));
                    Assert.True(AccessKeyManager.IsKeyRegistered(source, "W"));
                    Assert.True(AccessKeyManager.IsKeyRegistered(source, "M"));
                    Assert.True(AccessKeyManager.IsKeyRegistered(source, "A"));
                    Assert.True(AccessKeyManager.IsKeyRegistered(source, "S"));
                    Assert.True(AccessKeyManager.IsKeyRegistered(source, "X"));
                    Assert.True(AccessKeyManager.IsKeyRegistered(source, "P"));

                    // 「持續時間(_U)」在 IsRepeating 為 true（啟用）時註冊助記鍵
                    trigVm.IsRepeating = true;
                    trigWin.UpdateLayout();
                    Assert.True(AccessKeyManager.IsKeyRegistered(source, "U"));

                    // 切換到每月面板後，「月份(_H)」成為可見並完成註冊
                    trigVm.IsOneTime = false;
                    trigVm.IsMonthly = true;
                    trigWin.UpdateLayout();
                    Assert.True(AccessKeyManager.IsKeyRegistered(source, "H"));

                    // 實際觸發助記鍵 "W" 應能切換「每週(_W)」單選鈕
                    var weeklyRadio = Assert.IsType<RadioButton>(trigWin.FindName("WeeklyRadio"));
                    var accessText = FindVisualChildren<AccessText>(weeklyRadio).Single();
                    Assert.Equal('W', accessText.AccessKey);
                    AccessKeyManager.ProcessKey(source, "W", false);
                    trigWin.UpdateLayout();
                    Assert.True(trigVm.IsWeekly);

                    // 週複選框已移除 (U)~(R) 假括號
                    var sundayBox = Assert.IsType<CheckBox>(trigWin.FindName("SundayBox"));
                    Assert.Equal("星期日", sundayBox.Content?.ToString());

                    // MainWindow 右鍵選單改用標準 _X 且無 (X) 殘留、無同層字母衝突；工具列下拉註冊 _I / _V
                    mainWin.Show();
                    mainWin.UpdateLayout();
                    var mainSource = PresentationSource.FromVisual(mainWin);
                    Assert.NotNull(mainSource);
                    Assert.True(AccessKeyManager.IsKeyRegistered(mainSource, "I"));
                    Assert.True(AccessKeyManager.IsKeyRegistered(mainSource, "V"));

                    var grid = Assert.IsType<DataGrid>(mainWin.FindName("JobsDataGrid"));
                    var setter = grid.RowStyle.Setters.OfType<Setter>()
                        .First(s => s.Property == FrameworkElement.ContextMenuProperty);
                    var menu = Assert.IsType<ContextMenu>(setter.Value);
                    var headers = menu.Items.OfType<MenuItem>().Select(m => m.Header?.ToString() ?? string.Empty).ToList();
                    Assert.All(headers, h => Assert.DoesNotMatch(LegacyParenthesizedMnemonicRegex, h));
                    var mnemonicLetters = headers.Select(ExtractAccessKey).ToList();
                    Assert.All(mnemonicLetters, ch => Assert.NotNull(ch));
                    Assert.Equal(mnemonicLetters.Count, mnemonicLetters.Distinct(StringComparer.OrdinalIgnoreCase).Count());

                    // AddJobWindow 隱藏視窗勾選與「觸發程序」按鈕皆已註冊助記鍵且無假括號
                    jobWin.Show();
                    jobWin.UpdateLayout();
                    var jobSource = PresentationSource.FromVisual(jobWin);
                    Assert.NotNull(jobSource);
                    Assert.True(AccessKeyManager.IsKeyRegistered(jobSource, "I"));
                    var isHiddenBox = Assert.IsType<CheckBox>(jobWin.FindName("IsHiddenCheckBox"));
                    Assert.Contains("(_I)", isHiddenBox.Content?.ToString() ?? string.Empty);

                    if (mainWin.DataContext is MainViewModel mvm)
                    {
                        await mvm.DisposeAsync();
                    }
                }
                finally
                {
                    trigWin.Close();
                    jobWin.Close();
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
    public void Item08_HiddenOutputHintShowsWhenNotHiddenAndNavigatesToGeneralTab_OnSta()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"Phase3_08_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var store = new UiSettingsStore(Path.Combine(tempDir, "ui-settings.json"));

        try
        {
            UiWindowConstructionTests.RunOnSta(() =>
            {
                var vm = new AddJobViewModel(null, null, store);
                var win = new AddJobWindow(vm, store);
                try
                {
                    Assert.False(vm.IsHidden);
                    Assert.True(vm.ShowHiddenOutputHint);

                    vm.SelectedTabIndex = 3; // 設定分頁
                    win.Show();
                    win.UpdateLayout();

                    var hintBanner = Assert.IsType<Border>(win.FindName("HiddenOutputHintBanner"));
                    var goBtn = Assert.IsType<Wpf.Ui.Controls.Button>(win.FindName("GoToGeneralTabButton"));
                    var maxOutputBox = Assert.IsType<TextBox>(win.FindName("MaxOutputKBInput"));

                    Assert.Equal(Visibility.Visible, hintBanner.Visibility);
                    Assert.False(maxOutputBox.IsEnabled);

                    // 點擊「前往一般設定」切回一般分頁（Tab 0）
                    goBtn.Command.Execute(goBtn.CommandParameter);
                    Assert.Equal(0, vm.SelectedTabIndex);

                    // 勾選隱藏後，提示隱藏且輸出欄解除反灰
                    vm.IsHidden = true;
                    win.UpdateLayout();
                    Assert.False(vm.ShowHiddenOutputHint);
                    Assert.Equal(Visibility.Collapsed, hintBanner.Visibility);
                    Assert.True(maxOutputBox.IsEnabled);
                }
                finally
                {
                    win.MarkSavedAndClosing();
                    win.Close();
                }
            });
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void Item09_EditTrigger_RemovesFakeDropdown_ValidatesRealTimeAndStopsAutoFillingDay1_OnSta()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"Phase3_09_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var store = new UiSettingsStore(Path.Combine(tempDir, "ui-settings.json"));

        try
        {
            // ViewModel 狀態與即時 CanSave 測試
            var vm = new EditTriggerViewModel(null, null, store);
            Assert.True(vm.CanSave);
            Assert.Equal(string.Empty, vm.InlineValidationMessage);

            // 每週未勾選星期 -> 即時 CanSave=false 且停用原因為空（每週適用進階重複）
            vm.IsOneTime = false;
            vm.IsWeekly = true;
            Assert.False(vm.CanSave);
            Assert.NotEmpty(vm.InlineValidationMessage);
            Assert.Equal(string.Empty, vm.AdvancedRepeatDisabledReason);

            vm.WeekMon = true;
            Assert.True(vm.CanSave);
            Assert.Equal(string.Empty, vm.InlineValidationMessage);

            // 每月不選日期 -> MonthlyDaysText 應為空（不得偷補 "1"）且 CanSave=false
            vm.IsWeekly = false;
            vm.IsMonthly = true;
            vm.IsMonthlyModeDays = true;
            Assert.NotEmpty(vm.AdvancedRepeatDisabledReason); // 每月停用進階重複須說明原因

            vm.MonthDaysList.First(d => d.Value == "1").IsSelected = false;
            Assert.Equal(string.Empty, vm.MonthlyDaysText);
            Assert.Equal("未選擇", vm.MonthDaysSummary);
            Assert.False(vm.CanSave);
            Assert.NotEmpty(vm.InlineValidationMessage);

            vm.MonthDaysList.First(d => d.Value == "15").IsSelected = true;
            Assert.Equal("15", vm.MonthlyDaysText);
            Assert.True(vm.CanSave);

            // 取消全選月份 -> CanSave=false
            foreach (var m in vm.MonthsList) m.IsSelected = false;
            Assert.False(vm.CanSave);
            Assert.NotEmpty(vm.InlineValidationMessage);
            vm.MonthsList[0].IsSelected = true;
            Assert.True(vm.CanSave);

            // UI 驗證：移除假「依排程執行」下拉選單，提示字與「確定」停用狀態正確綁定
            UiWindowConstructionTests.RunOnSta(() =>
            {
                var uiVm = new EditTriggerViewModel(null, null, store);
                var win = new EditTriggerWindow(uiVm);
                try
                {
                    win.Show();
                    win.UpdateLayout();

                    var saveBtn = Assert.IsType<Wpf.Ui.Controls.Button>(win.FindName("SaveButton"));
                    var validationText = Assert.IsType<TextBlock>(win.FindName("InlineValidationText"));
                    var advReasonText = Assert.IsType<TextBlock>(win.FindName("AdvancedRepeatReasonText"));

                    // 不應存在只有「依排程執行」的 ComboBox
                    var combos = FindVisualChildren<ComboBox>(win).ToList();
                    Assert.DoesNotContain(combos, c =>
                        c.Items.OfType<ComboBoxItem>().Any(i => string.Equals(i.Content?.ToString(), "依排程執行", StringComparison.Ordinal)));

                    uiVm.IsOneTime = false;
                    uiVm.IsMonthly = true;
                    uiVm.IsMonthlyModeDays = true;
                    uiVm.MonthDaysList[0].IsSelected = false;
                    uiVm.ShowAdvancedSettings = true;
                    win.UpdateLayout();

                    Assert.False(saveBtn.IsEnabled);
                    Assert.Equal(Visibility.Visible, validationText.Visibility);
                    Assert.Equal(Visibility.Visible, advReasonText.Visibility);
                }
                finally
                {
                    win.Close();
                }
            });
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    private static string? ExtractAccessKey(string header)
    {
        var idx = header.IndexOf('_');
        if (idx >= 0 && idx + 1 < header.Length)
        {
            return header.Substring(idx + 1, 1);
        }
        return null;
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T matched)
            {
                yield return matched;
            }
            foreach (var grandChild in FindVisualChildren<T>(child))
            {
                yield return grandChild;
            }
        }
    }
}
