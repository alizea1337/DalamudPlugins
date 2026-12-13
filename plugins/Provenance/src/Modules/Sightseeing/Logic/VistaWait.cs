using System;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Sightseeing.Logic;

/// <summary>How long until a vista opens, in the unit that reads best: minutes under an hour, hours and minutes under ten hours, whole hours under two days, then days.</summary>
internal static class VistaWait
{
    public static string Text(TimeSpan wait)
    {
        var minutes = (int)Math.Ceiling(Math.Max(wait.TotalMinutes, 1));
        if (minutes < 60) return L($"In {minutes} min");
        if (minutes < 600)
        {
            int hours = minutes / 60, rest = minutes % 60;
            return rest == 0 ? L($"In {hours} h") : L($"In {hours} h {rest} min");
        }
        if (minutes < 2880) return L($"In {(minutes + 59) / 60} h");
        return L($"In {(minutes + 1439) / 1440} days");
    }
}
