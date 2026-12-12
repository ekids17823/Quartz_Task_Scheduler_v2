namespace Scheduler.Core.Helpers;

public static class CronDays
{
    private static readonly string[] Names = ["SUN", "MON", "TUE", "WED", "THU", "FRI", "SAT"];
    private static readonly string[] Labels = ["星期日", "星期一", "星期二", "星期三", "星期四", "星期五", "星期六"];

    public static string Label(DayOfWeek day) => Labels[(int)day];

    public static DayOfWeek[] Parse(string field)
    {
        if (field is "*" or "?") return Enum.GetValues<DayOfWeek>();

        var days = new SortedSet<DayOfWeek>();
        foreach (var item in field.ToUpperInvariant().Split(','))
        {
            var bounds = item.Split('-', 2);
            var first = Index(bounds[0]);
            var last = Index(bounds[^1]);
            if (first < 0 || last < 0) return [];

            // Quartz 允許範圍跨過星期六，從星期日繼續。
            if (last < first) last += 7;
            for (int i = first; i <= last; i++) days.Add((DayOfWeek)(i % 7));
        }
        return days.ToArray();
    }

    private static int Index(string token) =>
        int.TryParse(token, out int n) && n is >= 1 and <= 7 ? n - 1 : Array.IndexOf(Names, token);
}
