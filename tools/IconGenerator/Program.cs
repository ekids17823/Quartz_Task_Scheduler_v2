using Scheduler.Api.Services;
using Scheduler.Core.Constants;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text;

namespace IconGenerator;

internal enum AppIconVariant
{
    Ui,
    Api
}

internal static class Program
{
    private static readonly int[] IconSizes = [16, 20, 24, 32, 40, 48, 64, 256];
    private static readonly int[] PreviewSizes = [16, 24, 32, 48, 256];

    public static int Main(string[] args)
    {
        var outputDir = args.Length > 0
            ? Path.GetFullPath(args[0])
            : Path.GetFullPath(Path.Combine(FindRepoRoot(), "assets", "icons"));

        Directory.CreateDirectory(outputDir);

        File.WriteAllText(
            Path.Combine(outputDir, "scheduler-ui.svg"),
            BuildSvg(AppIconVariant.Ui),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        File.WriteAllText(
            Path.Combine(outputDir, "scheduler-api.svg"),
            BuildSvg(AppIconVariant.Api),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        GenerateIco(Path.Combine(outputDir, "scheduler-ui.ico"), AppIconVariant.Ui);
        GenerateIco(Path.Combine(outputDir, "scheduler-api.ico"), AppIconVariant.Api);
        GeneratePreviewImage(Path.Combine(outputDir, "preview.png"));

        Console.WriteLine($"Generated UI/API SVG, ICO (8 sizes), and preview.png in: {outputDir}");
        return 0;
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
        return Directory.GetCurrentDirectory();
    }

    private static string BuildSvg(AppIconVariant variant)
    {
        var body = """
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 16 16" width="256" height="256">
              <circle cx="8" cy="8" r="7.5" fill="#365FE1"/>
              <path d="M8 .5A7.5 7.5 0 0 1 15.5 8H13A5 5 0 0 0 8 3Z" fill="#60E6DA"/>
              <path d="M8 4.75V8L5.25 9.75" fill="none" stroke="white" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"/>
            """;
        var badge = variant == AppIconVariant.Api ? $"""
              <circle cx="11.825" cy="11.825" r="4.175" fill="#FFFFFF"/>
              <circle id="accent" cx="12" cy="12" r="3" fill="{InstanceColors.Palette[InstanceColors.Default]}"/>
            """ : "";
        return (body + "\n" + badge + "\n</svg>\n").ReplaceLineEndings("\n");
    }

    private static Bitmap RenderIconBitmap(AppIconVariant variant, int size) =>
        ClockIcon.Draw(size, variant == AppIconVariant.Api ? InstanceColors.Default : null);

    private static void GenerateIco(string filePath, AppIconVariant variant)
    {
        var frameImages = new List<(int Size, byte[] Data)>(IconSizes.Length);
        foreach (int size in IconSizes)
        {
            using var bmp = RenderIconBitmap(variant, size);
            byte[] payload = size >= 256 ? EncodePng(bmp) : EncodeBmpDib(bmp);
            frameImages.Add((size, payload));
        }

        using var fs = File.Create(filePath);
        using var bw = new BinaryWriter(fs);

        // ICONDIR header
        bw.Write((ushort)0); // Reserved
        bw.Write((ushort)1); // Type: 1 = ICON
        bw.Write((ushort)frameImages.Count);

        int offset = 6 + (16 * frameImages.Count);
        foreach (var (size, data) in frameImages)
        {
            byte dim = size >= 256 ? (byte)0 : (byte)size;
            bw.Write(dim); // Width
            bw.Write(dim); // Height
            bw.Write((byte)0); // ColorCount
            bw.Write((byte)0); // Reserved
            bw.Write((ushort)1); // Planes
            bw.Write((ushort)32); // BitCount
            bw.Write((uint)data.Length);
            bw.Write((uint)offset);
            offset += data.Length;
        }

        foreach (var (_, data) in frameImages)
        {
            bw.Write(data);
        }
    }

    private static byte[] EncodePng(Bitmap bmp)
    {
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    private static byte[] EncodeBmpDib(Bitmap bmp)
    {
        int w = bmp.Width;
        int h = bmp.Height;
        int andRowBytes = ((w + 31) / 32) * 4;
        int xorBytes = w * h * 4;
        int andBytes = andRowBytes * h;

        using var ms = new MemoryStream(40 + xorBytes + andBytes);
        using var bw = new BinaryWriter(ms);

        // BITMAPINFOHEADER
        bw.Write((uint)40);
        bw.Write(w);
        bw.Write(h * 2); // XOR + AND height
        bw.Write((ushort)1);
        bw.Write((ushort)32);
        bw.Write((uint)0); // BI_RGB
        bw.Write((uint)(xorBytes + andBytes));
        bw.Write(0);
        bw.Write(0);
        bw.Write((uint)0);
        bw.Write((uint)0);

        // Bottom-up BGRA pixels
        for (int y = h - 1; y >= 0; y--)
        {
            for (int x = 0; x < w; x++)
            {
                var c = bmp.GetPixel(x, y);
                bw.Write(c.B);
                bw.Write(c.G);
                bw.Write(c.R);
                bw.Write(c.A);
            }
        }

        // Bottom-up 1bpp AND mask (alpha == 0 => transparent bit = 1)
        for (int y = h - 1; y >= 0; y--)
        {
            var row = new byte[andRowBytes];
            for (int x = 0; x < w; x++)
            {
                if (bmp.GetPixel(x, y).A < 128)
                {
                    row[x / 8] |= (byte)(0x80 >> (x % 8));
                }
            }
            bw.Write(row);
        }

        return ms.ToArray();
    }

    private static void GeneratePreviewImage(string filePath)
    {
        const int width = 1260;
        const int height = 680;
        using var canvas = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(canvas);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.FromArgb(255, 240, 242, 245));

        // 左半白底、右半深灰 (#202020)
        g.FillRectangle(Brushes.White, 20, 20, 600, 640);
        using (var darkBrush = new SolidBrush(Color.FromArgb(255, 32, 32, 32)))
        {
            g.FillRectangle(darkBrush, 640, 20, 600, 640);
        }

        using var font = new Font("Segoe UI", 12, FontStyle.Bold);
        using var lightTextBrush = new SolidBrush(Color.FromArgb(255, 30, 41, 59));
        using var darkTextBrush = new SolidBrush(Color.FromArgb(255, 226, 232, 240));

        g.DrawString("UI / API Icons on Light (#FFFFFF)", font, lightTextBrush, 40, 34);
        g.DrawString("UI / API Icons on Dark (#202020)", font, darkTextBrush, 660, 34);

        DrawPreviewColumn(g, AppIconVariant.Ui, 40, 75, lightTextBrush, "UI");
        DrawPreviewColumn(g, AppIconVariant.Api, 330, 75, lightTextBrush, "API");
        DrawPreviewColumn(g, AppIconVariant.Ui, 660, 75, darkTextBrush, "UI");
        DrawPreviewColumn(g, AppIconVariant.Api, 950, 75, darkTextBrush, "API");

        canvas.Save(filePath, ImageFormat.Png);
    }

    private static void DrawPreviewColumn(Graphics g, AppIconVariant variant, int x, int startY, Brush textBrush, string label)
    {
        using var smallFont = new Font("Segoe UI", 10, FontStyle.Regular);
        int y = startY;
        foreach (int size in PreviewSizes)
        {
            using var iconBmp = RenderIconBitmap(variant, size);
            g.DrawString($"{label} {size}px", smallFont, textBrush, x, y);
            g.DrawImage(iconBmp, x, y + 22, size, size);
            y += size + 36;
        }
    }
}
