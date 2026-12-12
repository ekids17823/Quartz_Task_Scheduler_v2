using Scheduler.Api.Services;
using Xunit;

namespace Scheduler.Tests;

public sealed class TrayDisplayTests
{
    [Fact]
    public void n4_Titles_KeepFirstPortAndTrimOnlyTooltip()
    {
        string name = new string('資', 117) + "😀" + new string('料', 44);
        var titles = TrayApplicationService.Titles(["http://[::]:65535", "http://localhost:5297"], name);
        Assert.Equal(new string('資', 117) + " · :65535", titles.Tooltip);
        Assert.Equal($"{name} — Quartz Task Scheduler API :65535", titles.ConsoleTitle);
        Assert.Equal("報表 · :5296", TrayApplicationService.Titles(["http://localhost:5296"], "報表").Tooltip);
    }

    [Theory]
    [InlineData(96, 16)]
    [InlineData(120, 20)]
    [InlineData(144, 24)]
    [InlineData(192, 32)]
    public void n4_TrayIcon_UsesDpiAndAccent(int dpi, int size)
    {
        Assert.Equal(size, TrayApplicationService.TraySize((uint)dpi));
        foreach (var pair in Scheduler.Core.Constants.InstanceColors.Palette)
        {
            using var icon = TrayApplicationService.CreateIcon(size, pair.Key);
            using var bitmap = icon.ToBitmap();
            Assert.Equal(size, bitmap.Width);
            Assert.Equal(System.Drawing.ColorTranslator.FromHtml(pair.Value).ToArgb(),
                bitmap.GetPixel(size * 3 / 4, size * 3 / 4).ToArgb());
        }
    }
}
