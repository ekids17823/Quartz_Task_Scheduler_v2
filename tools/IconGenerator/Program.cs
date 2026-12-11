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
    private static readonly int[] PreviewSizes = [16, 32, 48, 256];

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
        var badgeSvg = variant == AppIconVariant.Ui
            ? """
              <!-- UI 徽章：鮮綠播放鍵 -->
              <circle cx="192" cy="192" r="48" fill="#10B981" stroke="#FFFFFF" stroke-width="10"/>
              <circle cx="192" cy="192" r="53" fill="none" stroke="#0F172A" stroke-width="3"/>
              <polygon points="179,170 179,214 215,192" fill="#FFFFFF" stroke="#FFFFFF" stroke-width="4" stroke-linejoin="round"/>
            """
            : """
              <!-- API 徽章：琥珀橘齒輪 -->
              <circle cx="192" cy="192" r="48" fill="#F59E0B" stroke="#FFFFFF" stroke-width="10"/>
              <circle cx="192" cy="192" r="53" fill="none" stroke="#0F172A" stroke-width="3"/>
              <g transform="translate(192,192)" fill="#FFFFFF">
                <rect x="-6" y="-29" width="12" height="58" rx="3"/>
                <rect x="-6" y="-29" width="12" height="58" rx="3" transform="rotate(60)"/>
                <rect x="-6" y="-29" width="12" height="58" rx="3" transform="rotate(120)"/>
                <circle cx="0" cy="0" r="19"/>
                <circle cx="0" cy="0" r="8" fill="#F59E0B"/>
              </g>
            """;

        return $"""
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 256 256" width="256" height="256">
              <defs>
                <linearGradient id="bgGrad" x1="0%" y1="0%" x2="100%" y2="100%">
                  <stop offset="0%" stop-color="#2563EB"/>
                  <stop offset="100%" stop-color="#1E3A8A"/>
                </linearGradient>
              </defs>
              <!-- 主底板：高對比深藍圓角徽章 + 淺/深背景皆清晰之外框 -->
              <rect x="14" y="14" width="228" height="228" rx="52" fill="url(#bgGrad)" stroke="#0F172A" stroke-width="8"/>
              <rect x="20" y="20" width="216" height="216" rx="46" fill="none" stroke="#93C5FD" stroke-opacity="0.45" stroke-width="4"/>
              <!-- 時鐘外環 -->
              <circle cx="122" cy="122" r="70" fill="#1E40AF" stroke="#FFFFFF" stroke-width="18"/>
              <!-- 指針 -->
              <line x1="122" y1="122" x2="122" y2="78" stroke="#FFFFFF" stroke-width="18" stroke-linecap="round"/>
              <line x1="122" y1="122" x2="156" y2="138" stroke="#93C5FD" stroke-width="16" stroke-linecap="round"/>
              <circle cx="122" cy="122" r="11" fill="#FFFFFF"/>
            {badgeSvg}
            </svg>
            """;
    }

    private static Bitmap RenderIconBitmap(AppIconVariant variant, int size)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.Clear(Color.Transparent);

        float s = size / 256f;
        bool isSmall = size <= 24;

        // 1. 圓角徽章底板
        float pad = isSmall ? 8f * s : 14f * s;
        float rectSize = size - pad * 2f;
        float radius = isSmall ? 48f * s : 52f * s;

        using (var bgPath = CreateRoundedRect(pad, pad, rectSize, rectSize, radius))
        using (var grad = new LinearGradientBrush(
            new PointF(0, 0),
            new PointF(size, size),
            Color.FromArgb(255, 37, 99, 235),
            Color.FromArgb(255, 30, 58, 138)))
        using (var outerPen = new Pen(Color.FromArgb(255, 15, 23, 42), Math.Max(1f, (isSmall ? 12f : 8f) * s)))
        {
            g.FillPath(grad, bgPath);
            g.DrawPath(outerPen, bgPath);
        }

        // 內層淡亮框線（強化深色工作列辨識）
        if (!isSmall)
        {
            using var innerPath = CreateRoundedRect(20f * s, 20f * s, 216f * s, 216f * s, 46f * s);
            using var innerPen = new Pen(Color.FromArgb(115, 147, 197, 253), Math.Max(1f, 4f * s));
            g.DrawPath(innerPen, innerPath);
        }

        // 2. 時鐘錶盤
        float cx = (isSmall ? 116f : 122f) * s;
        float cy = (isSmall ? 116f : 122f) * s;
        float r = (isSmall ? 76f : 70f) * s;
        float ringWidth = Math.Max(1.6f, (isSmall ? 24f : 18f) * s);

        using (var dialBrush = new SolidBrush(Color.FromArgb(255, 30, 64, 175)))
        using (var ringPen = new Pen(Color.White, ringWidth))
        {
            g.FillEllipse(dialBrush, cx - r, cy - r, r * 2f, r * 2f);
            g.DrawEllipse(ringPen, cx - r, cy - r, r * 2f, r * 2f);
        }

        // 3. 時鐘指針
        float handWidth = Math.Max(1.5f, (isSmall ? 22f : 18f) * s);
        float minHandWidth = Math.Max(1.4f, (isSmall ? 20f : 16f) * s);
        using (var hourPen = new Pen(Color.White, handWidth) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        using (var minPen = new Pen(Color.FromArgb(255, 147, 197, 253), minHandWidth) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            g.DrawLine(hourPen, cx, cy, cx, cy - (isSmall ? 44f : 44f) * s);
            g.DrawLine(minPen, cx, cy, cx + (isSmall ? 34f : 34f) * s, cy + 16f * s);
        }

        float centerDotR = Math.Max(1.2f, 11f * s);
        g.FillEllipse(Brushes.White, cx - centerDotR, cy - centerDotR, centerDotR * 2f, centerDotR * 2f);

        // 4. 右下角區分徽章（UI=綠色播放 / API=琥珀橘齒輪）
        float bx = (isSmall ? 188f : 192f) * s;
        float by = (isSmall ? 188f : 192f) * s;
        float br = (isSmall ? 56f : 48f) * s;

        Color badgeFill = variant == AppIconVariant.Ui
            ? Color.FromArgb(255, 16, 185, 129)
            : Color.FromArgb(255, 245, 158, 11);

        using (var darkRimPen = new Pen(Color.FromArgb(255, 15, 23, 42), Math.Max(1f, (isSmall ? 10f : 14f) * s)))
        using (var whiteRimPen = new Pen(Color.White, Math.Max(1.2f, (isSmall ? 14f : 10f) * s)))
        using (var badgeBrush = new SolidBrush(badgeFill))
        {
            g.DrawEllipse(darkRimPen, bx - br, by - br, br * 2f, br * 2f);
            g.FillEllipse(badgeBrush, bx - br, by - br, br * 2f, br * 2f);
            g.DrawEllipse(whiteRimPen, bx - br, by - br, br * 2f, br * 2f);
        }

        if (variant == AppIconVariant.Ui)
        {
            var tri = new[]
            {
                new PointF(bx - 13f * s, by - 22f * s),
                new PointF(bx - 13f * s, by + 22f * s),
                new PointF(bx + 23f * s, by)
            };
            using var triPen = new Pen(Color.White, Math.Max(1f, 4f * s)) { LineJoin = LineJoin.Round };
            g.FillPolygon(Brushes.White, tri);
            g.DrawPolygon(triPen, tri);
        }
        else
        {
            // 琥珀橘齒輪標記
            var saved = g.Save();
            g.TranslateTransform(bx, by);
            for (int deg = 0; deg < 180; deg += 60)
            {
                g.RotateTransform(deg);
                g.FillRectangle(Brushes.White, -6f * s, -29f * s, 12f * s, 58f * s);
                g.RotateTransform(-deg);
            }
            float gearR = 19f * s;
            float holeR = 8f * s;
            g.FillEllipse(Brushes.White, -gearR, -gearR, gearR * 2f, gearR * 2f);
            using var holeBrush = new SolidBrush(badgeFill);
            g.FillEllipse(holeBrush, -holeR, -holeR, holeR * 2f, holeR * 2f);
            g.Restore(saved);
        }

        return bmp;
    }

    private static GraphicsPath CreateRoundedRect(float x, float y, float w, float h, float r)
    {
        var d = r * 2f;
        var path = new GraphicsPath();
        path.AddArc(x, y, d, d, 180, 90);
        path.AddArc(x + w - d, y, d, d, 270, 90);
        path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        path.AddArc(x, y + h - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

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
        const int height = 620;
        using var canvas = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(canvas);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.FromArgb(255, 240, 242, 245));

        // 左半白底、右半深灰 (#202020)
        g.FillRectangle(Brushes.White, 20, 20, 600, 580);
        using (var darkBrush = new SolidBrush(Color.FromArgb(255, 32, 32, 32)))
        {
            g.FillRectangle(darkBrush, 640, 20, 600, 580);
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
