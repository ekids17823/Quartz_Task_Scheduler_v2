using Scheduler.Core.Constants;

namespace Scheduler.Core.Models;

public sealed record InstanceInfo(Guid InstanceId, string DisplayName, string AccentColor, string EffectiveDisplayName);

public sealed record InstanceUpdate(string DisplayName, string AccentColor)
{
    public Dictionary<string, string[]> Validate()
    {
        var errors = new Dictionary<string, string[]>();
        if (DisplayName == null || DisplayName.Any(char.IsControl) ||
            new System.Globalization.StringInfo(DisplayName.Trim()).LengthInTextElements > 40)
            errors[nameof(DisplayName)] = ["名稱限 40 字以內，且不可包含控制字元。"];
        if (AccentColor == null || !InstanceColors.Palette.ContainsKey(AccentColor))
            errors[nameof(AccentColor)] = ["請選擇識別色。"];
        return errors;
    }
}
