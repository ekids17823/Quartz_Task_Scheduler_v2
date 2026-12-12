using System.Drawing;
using System.Drawing.Drawing2D;
using Scheduler.Core.Constants;

namespace Scheduler.Api.Services;

internal static class ClockIcon
{
    public static Bitmap Draw(int size, string? accent)
    {
        var bitmap = new Bitmap(size, size);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.ScaleTransform(size / 16f, size / 16f);
        using var face = new SolidBrush(ColorTranslator.FromHtml("#365FE1"));
        using var arc = new SolidBrush(ColorTranslator.FromHtml("#60E6DA"));
        g.FillEllipse(face, .5f, .5f, 15, 15);
        g.FillPie(arc, .5f, .5f, 15, 15, -90, 90);
        g.FillEllipse(face, 3, 3, 10, 10);
        using var hands = new Pen(Color.White, 1.8f)
        {
            StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round
        };
        g.DrawLines(hands, new PointF[] { new(8, 4.75f), new(8, 8), new(5.25f, 9.75f) });
        if (accent != null)
        {
            using var badge = new SolidBrush(ColorTranslator.FromHtml(InstanceColors.Palette[accent]));
            // Offset the outer edge towards the dial to preserve a full white pixel at 16 px.
            g.FillEllipse(Brushes.White, 7.65f, 7.65f, 8.35f, 8.35f);
            g.FillEllipse(badge, 9, 9, 6, 6);
        }
        return bitmap;
    }
}
