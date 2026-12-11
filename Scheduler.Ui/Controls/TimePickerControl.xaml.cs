using System;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Scheduler.Ui.Controls;

public partial class TimePickerControl : UserControl
{
    public static readonly DependencyProperty TimeProperty =
        DependencyProperty.Register(
            nameof(Time),
            typeof(string),
            typeof(TimePickerControl),
            new FrameworkPropertyMetadata("00:00:00", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnTimeChanged));

    public static readonly DependencyProperty IsValidProperty =
        DependencyProperty.Register(
            nameof(IsValid),
            typeof(bool),
            typeof(TimePickerControl),
            new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public string Time
    {
        get => (string)GetValue(TimeProperty);
        set => SetValue(TimeProperty, value);
    }

    public bool IsValid
    {
        get => (bool)GetValue(IsValidProperty);
        set => SetValue(IsValidProperty, value);
    }

    private bool _isUpdatingInternally;

    public TimePickerControl()
    {
        InitializeComponent();
        UpdateUiFromTime(Time);
    }

    private static void OnTimeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TimePickerControl control && !control._isUpdatingInternally)
        {
            control.UpdateUiFromTime(e.NewValue as string);
        }
    }

    private void UpdateUiFromTime(string? timeString)
    {
        _isUpdatingInternally = true;
        try
        {
            if (TryParseFlexibleTime(timeString, out var ts))
            {
                TimeTextBox.Text = FormatDisplay(ts);
                IsValid = true;
            }
            else
            {
                IsValid = false;
            }
        }
        finally
        {
            _isUpdatingInternally = false;
        }
    }

    public static string FormatDisplay(TimeSpan time)
    {
        var h24 = ((time.Hours % 24) + 24) % 24;
        var amPm = h24 < 12 ? "上午" : "下午";
        int h12 = h24 % 12;
        if (h12 == 0) h12 = 12;
        return $"{amPm} {h12:D2}:{time.Minutes:D2}:{time.Seconds:D2}";
    }

    public static bool TryParseFlexibleTime(string? input, out TimeSpan result)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        var text = input.Trim();
        bool? isPm = null;

        if (text.StartsWith("上午", StringComparison.Ordinal))
        {
            isPm = false;
            text = text[2..].Trim();
        }
        else if (text.StartsWith("下午", StringComparison.Ordinal))
        {
            isPm = true;
            text = text[2..].Trim();
        }
        else if (text.StartsWith("AM", StringComparison.OrdinalIgnoreCase))
        {
            isPm = false;
            text = text[2..].Trim();
        }
        else if (text.StartsWith("PM", StringComparison.OrdinalIgnoreCase))
        {
            isPm = true;
            text = text[2..].Trim();
        }
        else if (text.EndsWith("AM", StringComparison.OrdinalIgnoreCase))
        {
            isPm = false;
            text = text[..^2].Trim();
        }
        else if (text.EndsWith("PM", StringComparison.OrdinalIgnoreCase))
        {
            isPm = true;
            text = text[..^2].Trim();
        }

        int hour;
        int minute;
        int second = 0;

        // 緊湊數字格式：0930 / 930 / 093015
        if (Regex.IsMatch(text, @"^\d{3,6}$"))
        {
            if (text.Length == 3)
            {
                hour = int.Parse(text[..1], CultureInfo.InvariantCulture);
                minute = int.Parse(text[1..], CultureInfo.InvariantCulture);
            }
            else if (text.Length == 4)
            {
                hour = int.Parse(text[..2], CultureInfo.InvariantCulture);
                minute = int.Parse(text[2..], CultureInfo.InvariantCulture);
            }
            else if (text.Length == 6)
            {
                hour = int.Parse(text[..2], CultureInfo.InvariantCulture);
                minute = int.Parse(text[2..4], CultureInfo.InvariantCulture);
                second = int.Parse(text[4..6], CultureInfo.InvariantCulture);
            }
            else
            {
                return false;
            }
        }
        else
        {
            var m = Regex.Match(text, @"^(\d{1,2}):(\d{1,2})(?::(\d{1,2}))?$");
            if (!m.Success)
            {
                return false;
            }

            hour = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            minute = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            if (m.Groups[3].Success)
            {
                second = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            }
        }

        if (minute < 0 || minute > 59 || second < 0 || second > 59)
        {
            return false;
        }

        if (isPm.HasValue)
        {
            if (hour < 1 || hour > 12)
            {
                return false;
            }

            if (isPm.Value)
            {
                if (hour < 12) hour += 12;
            }
            else
            {
                if (hour == 12) hour = 0;
            }
        }
        else
        {
            if (hour < 0 || hour > 23)
            {
                return false;
            }
        }

        result = new TimeSpan(hour, minute, second);
        return true;
    }

    private void TimeTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isUpdatingInternally)
        {
            return;
        }

        if (TryParseFlexibleTime(TimeTextBox.Text, out var ts))
        {
            _isUpdatingInternally = true;
            try
            {
                IsValid = true;
                Time = ts.ToString(@"hh\:mm\:ss");
            }
            finally
            {
                _isUpdatingInternally = false;
            }
        }
        else
        {
            IsValid = false;
        }
    }

    private void TimeTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingInternally)
        {
            return;
        }

        if (TryParseFlexibleTime(TimeTextBox.Text, out var ts))
        {
            _isUpdatingInternally = true;
            try
            {
                IsValid = true;
                Time = ts.ToString(@"hh\:mm\:ss");
                TimeTextBox.Text = FormatDisplay(ts);
            }
            finally
            {
                _isUpdatingInternally = false;
            }
        }
        else
        {
            IsValid = false;
        }
    }

    public void AdjustAtCaret(int delta)
    {
        if (!TryParseFlexibleTime(TimeTextBox.Text, out var ts))
        {
            if (!TryParseFlexibleTime(Time, out ts))
            {
                return;
            }
        }

        int caret = TimeTextBox.CaretIndex;
        var text = TimeTextBox.Text ?? string.Empty;

        int firstColon = text.IndexOf(':');
        int secondColon = firstColon >= 0 ? text.IndexOf(':', firstColon + 1) : -1;

        bool hasAmPmPrefix = text.StartsWith("上午", StringComparison.Ordinal) || text.StartsWith("下午", StringComparison.Ordinal);
        TimeSpan updated;
        int segmentStart;
        int segmentLength;

        if (hasAmPmPrefix && caret <= 2)
        {
            updated = ts.Hours < 12 ? ts.Add(TimeSpan.FromHours(12)) : ts.Subtract(TimeSpan.FromHours(12));
            segmentStart = 0;
            segmentLength = 2;
        }
        else if (firstColon < 0)
        {
            if (caret <= 2)
            {
                updated = ShiftTimeSpan(ts, TimeSpan.FromHours(delta));
                segmentStart = 3;
            }
            else
            {
                updated = ShiftTimeSpan(ts, TimeSpan.FromMinutes(delta));
                segmentStart = 6;
            }
            segmentLength = 2;
        }
        else if (caret <= firstColon)
        {
            updated = ShiftTimeSpan(ts, TimeSpan.FromHours(delta));
            segmentStart = hasAmPmPrefix ? 3 : 0;
            segmentLength = 2;
        }
        else if (secondColon >= 0 && caret <= secondColon)
        {
            updated = ShiftTimeSpan(ts, TimeSpan.FromMinutes(delta));
            segmentStart = hasAmPmPrefix ? 6 : 3;
            segmentLength = 2;
        }
        else if (secondColon >= 0)
        {
            updated = ShiftTimeSpan(ts, TimeSpan.FromSeconds(delta));
            segmentStart = hasAmPmPrefix ? 9 : 6;
            segmentLength = 2;
        }
        else
        {
            updated = ShiftTimeSpan(ts, TimeSpan.FromMinutes(delta));
            segmentStart = hasAmPmPrefix ? 6 : 3;
            segmentLength = 2;
        }

        _isUpdatingInternally = true;
        try
        {
            IsValid = true;
            Time = updated.ToString(@"hh\:mm\:ss");
            var formatted = FormatDisplay(updated);
            TimeTextBox.Text = formatted;
            TimeTextBox.CaretIndex = Math.Min(formatted.Length, segmentStart + segmentLength);
            if (segmentStart + segmentLength <= formatted.Length)
            {
                TimeTextBox.Select(segmentStart, segmentLength);
            }
        }
        finally
        {
            _isUpdatingInternally = false;
        }
    }

    private static TimeSpan ShiftTimeSpan(TimeSpan ts, TimeSpan delta)
    {
        var totalSeconds = ((int)(ts + delta).TotalSeconds % 86400 + 86400) % 86400;
        return TimeSpan.FromSeconds(totalSeconds);
    }

    private void UpButton_Click(object sender, RoutedEventArgs e) => AdjustAtCaret(1);
    private void DownButton_Click(object sender, RoutedEventArgs e) => AdjustAtCaret(-1);

    private void TimeTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Up)
        {
            AdjustAtCaret(1);
            e.Handled = true;
        }
        else if (e.Key == Key.Down)
        {
            AdjustAtCaret(-1);
            e.Handled = true;
        }
    }
}
