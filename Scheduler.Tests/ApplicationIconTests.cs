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

    private static string CandidateFile(string name) =>
        Path.Combine(FindRepoRoot(), "assets", "icons", "candidates", name);

    [Theory]
    [InlineData("A")]
    [InlineData("B")]
    [InlineData("C")]
    public void n1_SvgPair_HasOneReplaceableApiBadge(string family)
    {
        XNamespace svg = "http://www.w3.org/2000/svg";
        var ui = XElement.Load(CandidateFile($"{family}-ui.svg"));
        var api = XElement.Load(CandidateFile($"{family}-api.svg"));
        foreach (var icon in new[] { ui, api })
        {
            Assert.Equal(svg + "svg", icon.Name);
            Assert.Equal("0 0 16 16", (string?)icon.Attribute("viewBox"));
            Assert.NotEmpty(icon.Elements(svg + "path"));
            Assert.All(icon.Descendants(), e =>
                Assert.Contains(e.Name.LocalName, new[] { "path", "circle", "rect" }));
        }

        Assert.DoesNotContain(ui.Descendants(), IsBadge);
        var badge = Assert.Single(api.Descendants(), IsBadge);
        Assert.Equal(svg + "circle", badge.Name);
        Assert.Equal("3", (string?)badge.Attribute("r"));
        Assert.Equal(Palette()["藍"], (string?)badge.Attribute("fill"));

        static bool IsBadge(XElement e) => (string?)e.Attribute("id") == "accent";
    }

    private static Dictionary<string, string> Palette() =>
        System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(
            File.ReadAllText(CandidateFile("palette.json")))!;

    [Fact]
    public void n1_Preview_ShowsSixAccentsOnBothBackgrounds()
    {
        var palette = Palette();
        Assert.Equal(new[] { "藍", "綠", "紫", "紅", "橘", "青灰" }, palette.Keys.ToArray());
        var colors = palette.Values.Select(System.Drawing.ColorTranslator.FromHtml).ToArray();
        Assert.Equal(6, colors.Select(c => c.ToArgb()).Distinct().Count());

        using var preview = new System.Drawing.Bitmap(CandidateFile("candidates.png"));
        Assert.Equal(1920, preview.Width);
        Assert.Equal(1320, preview.Height);
        foreach (var left in new[] { 0, 960 })
        {
            var background = preview.GetPixel(left, 0);
            Assert.Equal(left == 0 ? 0xFFFFFF : 0x202020, background.ToArgb() & 0xFFFFFF);
            for (int i = 0; i < colors.Length; i++)
            {
                var a = Luminance(colors[i]) + 0.05;
                var b = Luminance(background) + 0.05;
                Assert.True(Math.Max(a, b) / Math.Min(a, b) >= 3);

                // The badge center is one quarter of the icon width below and right of center.
                foreach (var row in new[] { 0, 440, 880 })
                foreach (var (size, y) in new[] { (16, 392), (32, 352) })
                {
                    var pixel = preview.GetPixel(left + 628 + i * 56 + size / 4, row + y + size / 4);
                    Assert.Equal(colors[i].ToArgb(), pixel.ToArgb());
                }
            }
        }

        static double Luminance(System.Drawing.Color c)
        {
            static double Linear(double v) =>
                v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);

            return 0.2126 * Linear(c.R / 255d) + 0.7152 * Linear(c.G / 255d) + 0.0722 * Linear(c.B / 255d);
        }
    }

    [Fact]
    public void n1_Preview_HasFiveSizesForEachPair()
    {
        using var preview = new System.Drawing.Bitmap(CandidateFile("candidates.png"));
        var blue = System.Drawing.ColorTranslator.FromHtml(Palette()["藍"]).ToArgb();
        // Centers of the UI samples in each panel. API is beside the large sample
        // and below each of the small ones.
        var samples = new[] { (256, 160, 222), (16, 680, 152), (24, 752, 152),
                              (32, 824, 152), (48, 896, 152) };
        foreach (var left in new[] { 0, 960 })
        foreach (var row in new[] { 0, 440, 880 })
        foreach (var (size, x, y) in samples)
        {
            var background = preview.GetPixel(left, row).ToArgb();
            var offset = size / 4;
            int ui = preview.GetPixel(left + x + offset, row + y + offset).ToArgb();
            Assert.NotEqual(background, ui);
            Assert.NotEqual(blue, ui);
            int apiX = left + x + (size == 256 ? 288 : 0);
            int apiY = row + y + (size == 256 ? 0 : 72);
            Assert.Equal(blue, preview.GetPixel(apiX + offset, apiY + offset).ToArgb());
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
        throw new DirectoryNotFoundException("找不到 QuartzTaskScheduler.slnx");
    }
}
