using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
using System.Windows.Input;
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
        Loaded += (_, _) =>
        {
            _row = ItemsControl.ContainerFromElement(null, this) as ListBoxItem;
            if (_row == null) return;
            _row.GotKeyboardFocus += RowFocused;
            _row.LostKeyboardFocus += RowBlurred;
            _row.PreviewKeyDown += RowKeyDown;
            UpdateMarker();
        };
        Unloaded += (_, _) =>
        {
            _tip.IsOpen = false;
            if (_row == null) return;
            _row.GotKeyboardFocus -= RowFocused;
            _row.LostKeyboardFocus -= RowBlurred;
            _row.PreviewKeyDown -= RowKeyDown;
            _row = null;
        };
    }

    private ListBoxItem? _row;
    private readonly ToolTip _tip = new() { Placement = PlacementMode.Bottom, IsHitTestVisible = false };
    private readonly Ellipse _marker = new() { Width = 14, Height = 14, StrokeThickness = 2, IsHitTestVisible = false };
    private readonly Rectangle _focus = new() { StrokeThickness = 2, IsHitTestVisible = false };
    private string[] _hoverTips = Array.Empty<string>();
    private bool _hovering;
    private int _index = -1;
    private double[] _positions = Array.Empty<double>();

    internal DateTime? FocusedUtc => _index >= 0 ? Occurrences![_index].FireTimeUtc : null;

    internal void RestorePoint(DateTime utc)
    {
        if (Occurrences is not { Count: > 0 }) return;
        SelectPoint(Enumerable.Range(0, Occurrences.Count)
            .MinBy(i => Math.Abs((Occurrences[i].FireTimeUtc - utc).Ticks)));
    }

    internal int Nearest(double x)
    {
        int i = Array.BinarySearch(_positions, x);
        if (i >= 0) return i;
        i = ~i;
        if (i > 0 && (i == _positions.Length || x <= (_positions[i - 1] + _positions[i]) / 2))
            i--;
        return i < _positions.Length && Math.Abs(_positions[i] - x) <= 12 ? i : -1;
    }

    private void RowFocused(object sender, KeyboardFocusChangedEventArgs e) => SelectPoint(Math.Max(0, _index));
    private void RowBlurred(object sender, KeyboardFocusChangedEventArgs e) => SelectPoint(-1);

    private void RowKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None || _positions.Length == 0) return;
        switch (e.Key)
        {
            case Key.Home: SelectPoint(0); break;
            case Key.End: SelectPoint(_positions.Length - 1); break;
            case Key.Left: SelectPoint(Math.Max(0, _index - 1)); break;
            case Key.Right: SelectPoint(Math.Min(_positions.Length - 1, _index + 1)); break;
            case Key.Enter:
                if (!e.IsRepeat) OpenRequested?.Invoke(this, new RoutedEventArgs());
                break;
            default: return;
        }
        e.Handled = true;
    }

    public event RoutedEventHandler? OpenRequested;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int index = Nearest(e.GetPosition(this).X);
        if (index != _index || !_hovering) SelectPoint(index, true);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        int index = Nearest(e.GetPosition(this).X);
        if (index >= 0)
        {
            _row?.Focus();
            if (_row != null) _row.IsSelected = true;
        }
        SelectPoint(index, true);
        e.Handled = true;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hovering = false;
        if (_row?.IsKeyboardFocused != true) SelectPoint(-1);
        _tip.IsOpen = false;
    }

    private void SelectPoint(int index, bool hover = false)
    {
        _hovering = hover;
        _index = index < _positions.Length ? index : -1;
        UpdateMarker();
    }

    private void UpdateMarker()
    {
        bool focused = _row?.IsKeyboardFocused == true;
        _focus.Visibility = focused ? Visibility.Visible : Visibility.Hidden;
        _marker.Visibility = _index >= 0 ? Visibility.Visible : Visibility.Hidden;
        if (Occurrences is not { Count: > 0 })
        {
            AutomationProperties.SetName(this, string.Empty);
            if (_row != null) AutomationProperties.SetName(_row, string.Empty);
            return;
        }
        var point = Occurrences[Math.Max(0, _index)];
        var name = FormattableString.Invariant($"{point.JobGroup} {point.JobName} {point.FireTimeUtc.ToLocalTime():yyyy/MM/dd HH:mm:ss}");
        AutomationProperties.SetName(this, name);
        if (_row != null) AutomationProperties.SetName(_row, name);
        if (_index < 0)
        {
            _tip.IsOpen = false;
            return;
        }

        double x = _positions[_index];
        SetLeft(_marker, Math.Clamp(x - 7, 0, Math.Max(0, ActualWidth - 14)));
        SetTop(_marker, (ActualHeight - 14) / 2);
        _tip.PlacementTarget = this;
        _tip.PlacementRectangle = new Rect(x, 0, 1, ActualHeight);
        _tip.Content = _hovering ? _hoverTips[_index] : TimelineViewModel.PointTip(point);
        _tip.IsOpen = IsLoaded && (focused || IsMouseOver);
    }

    private static void OnVisualDataChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TimelineRowCanvas canvas)
        {
            if (e.Property == OccurrencesProperty)
            {
                canvas._index = -1;
                canvas._tip.IsOpen = false;
            }
            canvas.Redraw();
        }
    }

    public void Redraw()
    {
        Children.Clear();
        double width = ActualWidth;
        _positions = Array.Empty<double>();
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
            // RebuildProjection supplies chronological occurrences, including points within merged bars.
            _positions = new double[Occurrences.Count];
            for (int i = 0; i < Occurrences.Count; i++)
                _positions[i] = TimelineViewModel.ToCanvasX(Occurrences[i].FireTimeUtc, WindowStartUtc,
                    (WindowEndUtc - WindowStartUtc).Ticks, width);

            var segments = TimelineViewModel.BuildVisualSegments(
                Occurrences,
                WindowStartUtc,
                WindowEndUtc,
                width);

            double centerY = height / 2.0;
            _hoverTips = new string[Occurrences.Count];
            int offset = 0;
            foreach (var seg in segments)
            {
                Array.Fill(_hoverTips, seg.ToolTipText, offset, seg.Count);
                offset += seg.Count;
                if (!seg.IsMerged)
                {
                    var dot = new Ellipse
                    {
                        Width = 8,
                        Height = 8,
                        IsHitTestVisible = false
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
                        IsHitTestVisible = false
                    };
                    bar.SetResourceReference(Shape.FillProperty, "TimelineMergedBrush");
                    SetLeft(bar, Math.Clamp(seg.StartX - 2, 0, Math.Max(0, width - bar.Width)));
                    SetTop(bar, centerY - 6);
                    Children.Add(bar);
                }
            }
        }

        _focus.Width = width;
        _focus.Height = height;
        _focus.SetResourceReference(Shape.StrokeProperty, "TextFillColorPrimaryBrush");
        _marker.SetResourceReference(Shape.StrokeProperty, "TextFillColorPrimaryBrush");
        Children.Add(_focus);
        Children.Add(_marker);
        UpdateMarker();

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

        double baselineY = Math.Max(4, height - 20);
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
        var labels = new TextBlock[divisions + 1];
        for (int tick = 0; tick <= divisions; tick++)
        {
            var time = WindowStartUtc.AddTicks(duration.Ticks * tick / divisions);
            var label = new TextBlock
            {
                FontSize = 12,
                IsHitTestVisible = false,
                Text = time.ToLocalTime().ToString("MM/dd HH:mm")
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TimelineLabelBrush");
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            labels[tick] = label;
        }

        foreach (int step in new[] { 1, 2, 3, divisions })
        {
            double right = -4;
            int tick = 0;
            for (; tick <= divisions; tick += step)
            {
                var label = labels[tick];
                double w = label.DesiredSize.Width;
                double left = Math.Max(0, Math.Min(width * tick / divisions - w / 2, width - w));
                if (left < right + 4) break;
                SetLeft(label, left);
                SetTop(label, baselineY + 2);
                right = left + w;
            }
            if (tick <= divisions) continue;
            for (int i = 0; i <= divisions; i += step) Children.Add(labels[i]);
            break;
        }
    }
}
