using System.IO;
using System.Runtime.CompilerServices;
using Scheduler.Ui.Services;

namespace Scheduler.Tests;

internal static class TestSettings
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        // Must run before App.Connections or any view model captures the default store.
        var folder = Directory.CreateTempSubdirectory("Quartz-TestSettings-");
        UiSettingsStore.Default = new UiSettingsStore(Path.Combine(folder.FullName, "ui-settings.json"));
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { folder.Delete(recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        };
    }
}
