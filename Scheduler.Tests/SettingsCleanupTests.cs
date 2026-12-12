using Scheduler.Ui.Services;
using Xunit;

namespace Scheduler.Tests;

public sealed class SettingsCleanupTests
{
    [Fact]
    public void c5b_SettingsStartClean()
    {
        var store = UiSettingsStore.Default;
        Assert.NotEqual(UiSettingsStore.GetDefaultFilePath(), store.FilePath, StringComparer.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(Path.GetDirectoryName(store.FilePath)));
        store.Update(data => data.ShowAdvancedSettings = true);
        Assert.True(File.Exists(store.FilePath));
    }
}
