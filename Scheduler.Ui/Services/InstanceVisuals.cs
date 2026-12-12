using System.Windows;
using System.Windows.Media;
using Scheduler.Core.Constants;

namespace Scheduler.Ui.Services;

internal static class InstanceVisuals
{
    internal static SolidColorBrush BrushFor(string accent)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(InstanceColors.Palette[accent]));
        brush.Freeze();
        return brush;
    }

    internal static DrawingImage Overlay(Brush brush)
    {
        var image = new DrawingImage(new GeometryDrawing(brush, new Pen(Brushes.White, 1.5),
            new EllipseGeometry(new Point(8, 8), 7.25, 7.25)));
        image.Freeze();
        return image;
    }
}
