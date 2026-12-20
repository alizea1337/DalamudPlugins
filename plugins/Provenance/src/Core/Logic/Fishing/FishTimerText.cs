using System;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Fishing;

/// <summary>The fish timer's short notes, in the language in use.</summary>
public static class FishTimerText
{
    /// <summary>
    /// A timed fish's window in a few characters: how long it stays open ("34 min left", "over 1 h left") or when it opens
    /// ("in 12 min", "in 3 h"); empty for fish that always bite, and for a window that doesn't open within the forecast.
    /// </summary>
    public static string Uptime(FishTimerRow row)
    {
        if (row.OpensIn is { } opens)
        {
            var minutes = Math.Max(1, (int)Math.Ceiling(opens.TotalMinutes));
            var hours = (int)opens.TotalHours;
            return minutes < 60 ? L($"in {minutes} min") : L($"in {hours} h");
        }
        if (row.Left is { } left)
        {
            var minutes = (int)left.TotalMinutes;
            return left.TotalMinutes > 60 ? L("over 1 h left") : minutes < 1 ? L("under 1 min left") : L($"{minutes} min left");
        }
        return "";
    }
}
