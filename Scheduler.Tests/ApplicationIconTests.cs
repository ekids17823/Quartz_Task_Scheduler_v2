using System.Xml.Linq;
using Scheduler.Api.Services;
using Xunit;

namespace Scheduler.Tests;

public sealed class ApplicationIconTests
{
    [Fact]
    public void F7_ApiTrayIconLoader_ReturnsEmbeddedCustomIcon()
    {
        using var icon = TrayApplicationService.LoadTrayIcon(logger: null, out var ownsIcon);
        Assert.NotNull(icon);
        Assert.True(ownsIcon);
        Assert.NotEqual(System.Drawing.SystemIcons.Application.Handle, icon.Handle);
        Assert.True(icon.Width > 0 && icon.Height > 0);
    }

    [Fact]
    public void F7_CsprojApplicationIconPaths_Exist()
    {
        var repoRoot = FindRepoRoot();
        foreach (var relProj in new[] { @"Scheduler.Ui\Scheduler.Ui.csproj", @"Scheduler.Api\Scheduler.Api.csproj" })
        {
            var projPath = Path.Combine(repoRoot, relProj);
            var doc = XDocument.Load(projPath);
            var appIcon = doc.Descendants("ApplicationIcon").FirstOrDefault()?.Value;
            Assert.False(string.IsNullOrWhiteSpace(appIcon));

            var resolved = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(projPath)!, appIcon!));
            Assert.True(File.Exists(resolved), $"找不到 ApplicationIcon 指向檔案：{resolved}");
        }
    }

    [Fact]
    public void F7_GeneratedIcoFiles_ContainAll8SizesWithPng256()
    {
        var repoRoot = FindRepoRoot();
        var iconsDir = Path.Combine(repoRoot, "assets", "icons");
        Assert.True(File.Exists(Path.Combine(iconsDir, "scheduler-ui.svg")));
        Assert.True(File.Exists(Path.Combine(iconsDir, "scheduler-api.svg")));
        Assert.True(File.Exists(Path.Combine(iconsDir, "preview.png")));
        Assert.True(File.Exists(Path.Combine(iconsDir, "README.md")));

        var expectedSizes = new[] { 16, 20, 24, 32, 40, 48, 64, 256 };
        foreach (var icoName in new[] { "scheduler-ui.ico", "scheduler-api.ico" })
        {
            var bytes = File.ReadAllBytes(Path.Combine(iconsDir, icoName));
            using var ms = new MemoryStream(bytes);
            using var br = new BinaryReader(ms);

            ushort reserved = br.ReadUInt16();
            ushort type = br.ReadUInt16();
            ushort count = br.ReadUInt16();
            Assert.Equal((ushort)0, reserved);
            Assert.Equal((ushort)1, type);
            Assert.Equal((ushort)8, count);

            var sizes = new List<int>();
            uint pngOffset = 0;
            uint pngLen = 0;
            for (int i = 0; i < count; i++)
            {
                int w = br.ReadByte();
                int h = br.ReadByte();
                if (w == 0) w = 256;
                if (h == 0) h = 256;
                Assert.Equal(w, h);
                sizes.Add(w);

                br.ReadByte(); // ColorCount
                br.ReadByte(); // Reserved
                br.ReadUInt16(); // Planes
                br.ReadUInt16(); // BitCount
                uint dataLen = br.ReadUInt32();
                uint dataOffset = br.ReadUInt32();
                if (w == 256)
                {
                    pngLen = dataLen;
                    pngOffset = dataOffset;
                }
            }

            Assert.Equal(expectedSizes, sizes);
            Assert.True(pngLen > 8);
            // 256 px 應採 PNG 壓縮（89 50 4E 47 0D 0A 1A 0A）
            Assert.Equal(0x89, bytes[pngOffset]);
            Assert.Equal(0x50, bytes[pngOffset + 1]);
            Assert.Equal(0x4E, bytes[pngOffset + 2]);
            Assert.Equal(0x47, bytes[pngOffset + 3]);
        }
    }

    [Fact]
    public void n2_Clock_HasSeparatedBlueBadgeAt16px()
    {
        var dir = Path.Combine(FindRepoRoot(), "assets", "icons");
        using var api = new System.Drawing.Icon(Path.Combine(dir, "scheduler-api.ico"), 16, 16);
        using var pixels = api.ToBitmap();
        Assert.Equal(16, pixels.Width);
        Assert.True(pixels.GetPixel(8, 11).R > 210);
        Assert.True(pixels.GetPixel(11, 8).R > 210);
        var blue = Scheduler.Core.Constants.InstanceColors.Palette["藍"];
        Assert.Equal(System.Drawing.ColorTranslator.FromHtml(blue).ToArgb(), pixels.GetPixel(11, 11).ToArgb());
        Assert.True(pixels.GetPixel(11, 11).G - pixels.GetPixel(4, 6).G > 40);
        var svg = XElement.Load(Path.Combine(dir, "scheduler-api.svg"));
        Assert.Equal(blue, (string?)Assert.Single(svg.Elements(), e => (string?)e.Attribute("id") == "accent").Attribute("fill"));
    }

    [Fact]
    public void n2_Palette_ContrastsAgainstBothTaskbars()
    {
        var palette = Scheduler.Core.Constants.InstanceColors.Palette;
        Assert.Equal(new[] { "藍", "綠", "紫", "紅", "橘", "青灰" }, palette.Keys.ToArray());
        var colors = palette.Values.Select(System.Drawing.ColorTranslator.FromHtml).ToArray();
        Assert.Equal(6, colors.Select(c => c.ToArgb()).Distinct().Count());

        foreach (var background in new[] { System.Drawing.Color.White, System.Drawing.Color.FromArgb(32,32,32) })
        foreach (var color in colors)
        {
            var a = Luminance(color) + 0.05;
            var b = Luminance(background) + 0.05;
            Assert.True(Math.Max(a, b) / Math.Min(a, b) >= 3);
        }

        static double Luminance(System.Drawing.Color c)
        {
            static double Linear(double v) =>
                v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);

            return 0.2126 * Linear(c.R / 255d) + 0.7152 * Linear(c.G / 255d) + 0.0722 * Linear(c.B / 255d);
        }
    }

    [Fact]
    public void n8_Manuals_MatchConnectionAndAccentLabels()
    {
        var root = FindRepoRoot();
        foreach (var prefix in new[] { "01", "03", "09" })
        {
            var text = File.ReadAllText(Directory.GetFiles(Path.Combine(root, "docs"), prefix + "_*.md").Single());
            Assert.Contains("連線 ▾", text);
            Assert.Contains("識別", text);
            Assert.Contains("Scheduler.Ui.exe --api", text);
        }
        var icons = File.ReadAllText(Path.Combine(root, "assets", "icons", "README.md"));
        Assert.Contains(string.Join("、", Scheduler.Core.Constants.InstanceColors.Palette.Keys), icons);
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
        throw new DirectoryNotFoundException("找不到 QuartzTaskScheduler.slnx");
    }
}
