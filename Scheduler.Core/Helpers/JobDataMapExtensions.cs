using System.Globalization;
using Quartz;

namespace Scheduler.Core.Helpers;

/// <summary>
/// 提供安全讀取 Quartz <see cref="JobDataMap"/> 的擴充方法，避免缺鍵拋出 <see cref="KeyNotFoundException"/> 或型別轉換例外。
/// </summary>
public static class JobDataMapExtensions
{
    public static string? GetStringOrDefault(this JobDataMap? map, string key, string? defaultValue = null)
    {
        if (map == null || !map.ContainsKey(key))
        {
            return defaultValue;
        }

        try
        {
            var raw = map.Get(key);
            return raw == null ? defaultValue : Convert.ToString(raw, CultureInfo.InvariantCulture);
        }
        catch
        {
            return defaultValue;
        }
    }

    public static string GetNonEmptyStringOrDefault(this JobDataMap? map, string key, string defaultValue)
    {
        var value = map.GetStringOrDefault(key);
        return string.IsNullOrWhiteSpace(value) ? defaultValue : value;
    }

    public static int GetIntOrDefault(this JobDataMap? map, string key, int defaultValue)
    {
        var raw = map.GetStringOrDefault(key);
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : defaultValue;
    }

    public static int? GetNullableInt(this JobDataMap? map, string key)
    {
        var raw = map.GetStringOrDefault(key);
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }

    public static bool GetBoolOrDefault(this JobDataMap? map, string key, bool defaultValue)
    {
        var raw = map.GetStringOrDefault(key);
        if (bool.TryParse(raw, out var parsed))
        {
            return parsed;
        }

        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numeric))
        {
            return numeric != 0;
        }

        return defaultValue;
    }

    public static DateTimeOffset? GetNullableDateTimeOffset(this JobDataMap? map, string key)
    {
        var raw = map.GetStringOrDefault(key);
        return DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
            ? parsed
            : null;
    }
}
