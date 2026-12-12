using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Scheduler.Core.Models;
using Scheduler.Ui.ViewModels;

namespace Scheduler.Ui.Controls;

/// <summary>
/// 在單一虛擬化時間軸列中以 Canvas 自繪觸發時間點、小於 4px 合併色塊與現在時間線。
/// </summary>
public sealed class TimelineRowCanvas : Canvas
{
    internal const int TimeAxisDivisions = 6;

    public static readonly DependencyProperty OccurrencesProperty = DependencyProperty.Register(
        nameof(Occurrences),
        typeof(IReadOnlyList<UpcomingOccurrenceDto>),
        typeof(TimelineRowCanvas),
        new PropertyMetadata(null, OnVisualDataChanged));

    public static readonly DependencyProperty WindowStartUtcProperty = DependencyProperty.Register(
        nameof(WindowStartUtc),
        typeof(DateTime),
        typeof(TimelineRowCanvas),
        new PropertyMetadata(DateTime.UtcNow, OnVisualDataChanged));

    public static readonly DependencyProperty WindowEndUtcProperty = DependencyProperty.Register(
        nameof(WindowEndUtc),
        typeof(DateTime),
        typeof(TimelineRowCanvas),
        new PropertyMetadata(DateTime.UtcNow.AddHours(24), OnVisualDataChanged));

    public static readonly DependencyProperty CurrentUtcProperty = DependencyProperty.Register(
        nameof(CurrentUtc),
        typeof(DateTime),
        typeof(TimelineRowCanvas),
        new PropertyMetadata(DateTime.UtcNow, OnVisualDataChanged));

    public IReadOnlyList<UpcomingOccurrenceDto>? Occurrences
    {
        get => (IReadOnlyList<UpcomingOccurrenceDto>?)GetValue(OccurrencesProperty);
        set => SetValue(OccurrencesProperty, value);
    }

    public DateTime WindowStartUtc
    {
        get => (DateTime)GetValue(WindowStartUtcProperty);
        set => SetValue(WindowStartUtcProperty, value);
    }

    public DateTime WindowEndUtc
    {
        get => (DateTime)GetValue(WindowEndUtcProperty);
        set => SetValue(WindowEndUtcProperty, value);
    }

    public DateTime CurrentUtc
    {
        get => (DateTime)GetValue(CurrentUtcProperty);
        set => SetValue(CurrentUtcProperty, value);
    }

    public TimelineRowCanvas()
    {
        Background = Brushes.Transparent;
        ClipToBounds = true;
        SizeChanged += (_, _) => Redraw();
    }

    private static void OnVisualDataChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TimelineRowCanvas canvas)
        {
            canvas.Redraw();
        }
    }

    public void Redraw()
    {
        Children.Clear();
        double width = ActualWidth;
        double height = ActualHeight > 0 ? ActualHeight : 28;
        if (width <= 2 || WindowEndUtc <= WindowStartUtc)
        {
            return;
        }

        // 等分格線
        for (int i = 1; i < TimeAxisDivisions; i++)
        {
            double x = width * i / TimeAxisDivisions;
            var line = new Line
            {
                X1 = x,
                Y1 = 0,
                X2 = x,
                Y2 = height,
                StrokeThickness = 1,
                IsHitTestVisible = false
            };
            line.SetResourceReference(Shape.StrokeProperty, "TimelineGridBrush");
            Children.Add(line);
        }

        // 觸發點與合併色塊
        if (Occurrences != null && Occurrences.Count > 0)
        {
            var segments = TimelineViewModel.BuildVisualSegments(
                Occurrences,
                WindowStartUtc,
                WindowEndUtc,
                width);

            double centerY = height / 2.0;
            foreach (var seg in segments)
            {
                if (!seg.IsMerged)
                {
                    var dot = new Ellipse
                    {
                        Width = 8,
                        Height = 8,
                        ToolTip = seg.ToolTipText
                    };
                    dot.SetResourceReference(Shape.FillProperty, "TimelinePointBrush");
                    SetLeft(dot, Math.Clamp(seg.StartX - 4, 0, Math.Max(0, width - 8)));
                    SetTop(dot, centerY - 4);
                    Children.Add(dot);
                }
                else
                {
                    double blockWidth = Math.Max(6, seg.EndX - seg.StartX + 4);
                    var bar = new Rectangle
                    {
                        Width = Math.Min(blockWidth, width),
                        Height = 12,
                        RadiusX = 3,
                        RadiusY = 3,
                        ToolTip = seg.ToolTipText
                    };
                    bar.SetResourceReference(Shape.FillProperty, "TimelineMergedBrush");
                    SetLeft(bar, Math.Clamp(seg.StartX - 2, 0, Math.Max(0, width - bar.Width)));
                    SetTop(bar, centerY - 6);
                    Children.Add(bar);
                }
            }
        }

        // 現在時間垂直線
        AddNowLine(this, WindowStartUtc, WindowEndUtc, CurrentUtc, width, height);
    }

    internal static void AddNowLine(Canvas canvas, DateTime startUtc, DateTime endUtc, DateTime nowUtc, double width, double height)
    {
        if (endUtc <= startUtc || nowUtc < startUtc || nowUtc > endUtc)
        {
            return;
        }

        double ratio = (nowUtc - startUtc).Ticks / (double)(endUtc - startUtc).Ticks;
        double x = Math.Clamp(ratio, 0, 1) * width;
        var line = new Line
        {
            X1 = x,
            Y1 = 0,
            X2 = x,
            Y2 = height,
            StrokeThickness = 1.5,
            IsHitTestVisible = false
        };
        line.SetResourceReference(Shape.StrokeProperty, "TimelineNowBrush");
        canvas.Children.Add(line);
    }
}

/// <summary>
/// 在時間軸上方繪製「每 15 分鐘執行數」長條圖與每個時段排程 ToolTip。
/// </summary>
public sealed class TimelineHistogramCanvas : Canvas
{

    public static readonly DependencyProperty BucketsProperty = DependencyProperty.Register(
        nameof(Buckets),
        typeof(IReadOnlyList<TimelineBucket15m>),
        typeof(TimelineHistogramCanvas),
        new PropertyMetadata(null, OnBucketsChanged));

    public static readonly DependencyProperty WindowStartUtcProperty = DependencyProperty.Register(
        nameof(WindowStartUtc),
        typeof(DateTime),
        typeof(TimelineHistogramCanvas),
        new PropertyMetadata(DateTime.UtcNow, OnBucketsChanged));

    public static readonly DependencyProperty WindowEndUtcProperty = DependencyProperty.Register(
        nameof(WindowEndUtc),
        typeof(DateTime),
        typeof(TimelineHistogramCanvas),
        new PropertyMetadata(DateTime.UtcNow.AddHours(24), OnBucketsChanged));

    public static readonly DependencyProperty CurrentUtcProperty = DependencyProperty.Register(
        nameof(CurrentUtc),
        typeof(DateTime),
        typeof(TimelineHistogramCanvas),
        new PropertyMetadata(DateTime.UtcNow, OnBucketsChanged));

    public IReadOnlyList<TimelineBucket15m>? Buckets
    {
        get => (IReadOnlyList<TimelineBucket15m>?)GetValue(BucketsProperty);
        set => SetValue(BucketsProperty, value);
    }

    public DateTime WindowStartUtc
    {
        get => (DateTime)GetValue(WindowStartUtcProperty);
        set => SetValue(WindowStartUtcProperty, value);
    }

    public DateTime WindowEndUtc
    {
        get => (DateTime)GetValue(WindowEndUtcProperty);
        set => SetValue(WindowEndUtcProperty, value);
    }

    public DateTime CurrentUtc
    {
        get => (DateTime)GetValue(CurrentUtcProperty);
        set => SetValue(CurrentUtcProperty, value);
    }

    public TimelineHistogramCanvas()
    {
        Background = Brushes.Transparent;
        ClipToBounds = true;
        SizeChanged += (_, _) => Redraw();
    }

    private static void OnBucketsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TimelineHistogramCanvas canvas)
        {
            canvas.Redraw();
        }
    }

    public void Redraw()
    {
        Children.Clear();
        double width = ActualWidth;
        double height = ActualHeight > 0 ? ActualHeight : 54;
        if (width <= 2 || WindowEndUtc <= WindowStartUtc)
        {
            return;
        }

        double baselineY = Math.Max(4, height - 18);
        var line = new Line
        {
            X1 = 0,
            Y1 = baselineY,
            X2 = width,
            Y2 = baselineY,
            StrokeThickness = 1,
            IsHitTestVisible = false
        };
        line.SetResourceReference(Shape.StrokeProperty, "TimelineAxisBrush");
        Children.Add(line);

        var list = Buckets;
        if (list != null && list.Count > 0)
        {
            double stepW = width / list.Count;
            double barW = stepW >= 2 ? stepW - 1 : stepW;
            double maxBarH = Math.Max(4, baselineY - 4);

            foreach (var bucket in list)
            {
                if (bucket.Count <= 0)
                {
                    continue;
                }

                double x = bucket.BucketIndex * stepW;
                double barH = Math.Max(3, bucket.Ratio * maxBarH);
                var rect = new Rectangle
                {
                    Width = barW,
                    Height = barH,
                    ToolTip = bucket.ToolTipText
                };
                rect.SetResourceReference(Shape.FillProperty, "TimelineBarBrush");
                SetLeft(rect, x);
                SetTop(rect, baselineY - barH);
                Children.Add(rect);
            }
        }

        TimelineRowCanvas.AddNowLine(this, WindowStartUtc, WindowEndUtc, CurrentUtc, width, baselineY);

        // Align local date/time labels with the same grid as the job rows.
        const int divisions = TimelineRowCanvas.TimeAxisDivisions;
        TimeSpan duration = WindowEndUtc - WindowStartUtc;
        for (int tick = 0; tick <= divisions; tick++)
        {
            var time = WindowStartUtc.AddTicks(duration.Ticks * tick / divisions);
            var label = new TextBlock
            {
                FontSize = 10,
                IsHitTestVisible = false,
                Text = time.ToLocalTime().ToString("MM/dd HH:mm")
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TimelineLabelBrush");
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double labelWidth = label.DesiredSize.Width;
            if (width / divisions < labelWidth * 1.5)
            {
                break;
            }

            double x = width * tick / divisions;
            SetLeft(label, Math.Clamp(x - labelWidth / 2, 0, width - labelWidth));
            SetTop(label, baselineY + 2);
            Children.Add(label);
        }
    }
}
