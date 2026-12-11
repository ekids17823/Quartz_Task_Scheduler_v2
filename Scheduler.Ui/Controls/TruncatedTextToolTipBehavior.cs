using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Scheduler.Ui.Controls;

/// <summary>
/// 文字被截斷時自動顯示完整內容 ToolTip，未截斷時取消顯示。
/// </summary>
public static class TruncatedTextToolTipBehavior
{
    public static readonly DependencyProperty AutoToolTipWhenTruncatedProperty =
        DependencyProperty.RegisterAttached(
            "AutoToolTipWhenTruncated",
            typeof(bool),
            typeof(TruncatedTextToolTipBehavior),
            new PropertyMetadata(false, OnAutoToolTipWhenTruncatedChanged));

    public static bool GetAutoToolTipWhenTruncated(DependencyObject obj) =>
        (bool)obj.GetValue(AutoToolTipWhenTruncatedProperty);

    public static void SetAutoToolTipWhenTruncated(DependencyObject obj, bool value) =>
        obj.SetValue(AutoToolTipWhenTruncatedProperty, value);

    private static void OnAutoToolTipWhenTruncatedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock textBlock)
        {
            return;
        }

        if ((bool)e.NewValue)
        {
            textBlock.TextTrimming = TextTrimming.CharacterEllipsis;
            if (textBlock.ReadLocalValue(FrameworkElement.ToolTipProperty) == DependencyProperty.UnsetValue)
            {
                textBlock.ToolTip = string.Empty;
            }

            textBlock.ToolTipOpening += TextBlock_ToolTipOpening;
        }
        else
        {
            textBlock.ToolTipOpening -= TextBlock_ToolTipOpening;
        }
    }

    private static void TextBlock_ToolTipOpening(object sender, ToolTipEventArgs e)
    {
        if (sender is not TextBlock textBlock)
        {
            return;
        }

        if (IsTextTruncated(textBlock))
        {
            textBlock.ToolTip = textBlock.Text;
        }
        else
        {
            e.Handled = true;
        }
    }

    public static bool IsTextTruncated(TextBlock textBlock)
    {
        if (string.IsNullOrEmpty(textBlock.Text) || textBlock.ActualWidth <= 0)
        {
            return false;
        }

        double dpi = 1.0;
        try
        {
            dpi = VisualTreeHelper.GetDpi(textBlock).PixelsPerDip;
        }
        catch
        {
        }

        var typeface = new Typeface(
            textBlock.FontFamily,
            textBlock.FontStyle,
            textBlock.FontWeight,
            textBlock.FontStretch);

        var formatted = new FormattedText(
            textBlock.Text,
            CultureInfo.CurrentUICulture,
            textBlock.FlowDirection,
            typeface,
            textBlock.FontSize,
            textBlock.Foreground,
            dpi);

        return formatted.WidthIncludingTrailingWhitespace > textBlock.ActualWidth + 0.5;
    }
}
