namespace Scheduler.Core.Constants;

public static class InstanceColors
{
    public const string Default = "藍";
    public static IReadOnlyDictionary<string, string> Palette { get; } =
        new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(
            new Dictionary<string, string>
            {
                ["藍"] = "#0095D9",
                ["綠"] = "#009746",
                ["紫"] = "#A451E5",
                ["紅"] = "#E43249",
                ["橘"] = "#E67300",
                ["青灰"] = "#54828C"
            });
}
