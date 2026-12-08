using System.Text.RegularExpressions;

namespace Scheduler.Core.Helpers;

/// <summary>
/// 解析並比對視為成功的結束代碼規則（如 "0"、"0-7"、"0,1,3010"）。
/// </summary>
public static partial class ExitCodeMatcher
{
    [GeneratedRegex(@"^\s*(-?\d+)\s*(?:-\s*(-?\d+))?\s*$")]
    private static partial Regex SegmentRegex();

    public static bool TryParse(string? rule, out List<(int Start, int End)> ranges, out string? error)
    {
        ranges = new List<(int Start, int End)>();
        error = null;

        if (string.IsNullOrWhiteSpace(rule))
        {
            ranges.Add((0, 0));
            return true;
        }

        var parts = rule.Split(',');
        foreach (var rawPart in parts)
        {
            var part = rawPart.Trim();
            if (string.IsNullOrEmpty(part))
            {
                error = $"成功結束代碼格式無效：「{rule}」包含空白區段。";
                return false;
            }

            var match = SegmentRegex().Match(part);
            if (!match.Success)
            {
                error = $"成功結束代碼格式無效：「{part}」，請使用整數或區間（例如 0、0-7、0,1,3010）。";
                return false;
            }

            if (!int.TryParse(match.Groups[1].Value, out int start))
            {
                error = $"成功結束代碼數值超出範圍：「{part}」。";
                return false;
            }

            int end = start;
            if (match.Groups[2].Success)
            {
                if (!int.TryParse(match.Groups[2].Value, out end))
                {
                    error = $"成功結束代碼數值超出範圍：「{part}」。";
                    return false;
                }

                if (end < start)
                {
                    error = $"成功結束代碼區間無效：「{part}」，結束值不可小於起始值。";
                    return false;
                }
            }

            ranges.Add((start, end));
        }

        return true;
    }

    public static bool IsSuccess(int exitCode, string? rule)
    {
        if (!TryParse(rule, out var ranges, out _))
        {
            return exitCode == 0;
        }

        foreach (var (start, end) in ranges)
        {
            if (exitCode >= start && exitCode <= end)
            {
                return true;
            }
        }

        return false;
    }
}
