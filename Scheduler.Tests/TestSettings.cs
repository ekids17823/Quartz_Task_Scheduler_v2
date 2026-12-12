using System.Runtime.CompilerServices;
using Scheduler.Ui.Services;
using Xunit.Sdk;

[assembly: Scheduler.Tests.CleanTestSettings]

namespace Scheduler.Tests;

internal static class TestSettings
{
    internal static readonly string Folder = Path.Combine(Path.GetTempPath(), $"Quartz-TestSettings-{Guid.NewGuid():N}");

    [ModuleInitializer]
    internal static void Initialize()
    {
        // App.Connections 會保存此 store；第一次寫入才由 store 建立目錄。
        UiSettingsStore.Default = new UiSettingsStore(Path.Combine(Folder, "ui-settings.json"));
    }
}

// 測試組件已停用平行執行。不要依賴 testhost 一定會引發 ProcessExit。
internal sealed class CleanTestSettingsAttribute : BeforeAfterTestAttribute
{
    public override void After(System.Reflection.MethodInfo methodUnderTest)
    {
        if (Directory.Exists(TestSettings.Folder))
            Directory.Delete(TestSettings.Folder, recursive: true);
    }
}
