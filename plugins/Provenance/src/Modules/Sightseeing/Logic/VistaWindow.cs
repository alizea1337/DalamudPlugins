using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Timing;

namespace Provenance.Modules.Sightseeing.Logic;

internal sealed record VistaWindow(uint Hours, IReadOnlyList<uint> Skies)
{
    // Adventure gives inclusive HHMM bounds. All timed rows are whole hours, including those crossing midnight.
    public static VistaWindow? FromSheet(int min, int max, uint weather, uint category, IReadOnlyList<uint> members)
    {
        var hours = Eorzea.AllHours;
        if (min != 0 || max != 0)
        {
            if (min is < 0 or > 2300 || min % 100 != 0 || max is < 59 or > 2359 || max % 100 != 59) return null;
            hours = Eorzea.Between(min, (max / 100 + 1) * 100);
        }

        if (category == 0) return new(hours, weather == 0 ? [] : [weather]);
        var skies = members.Where(id => id != 0).ToArray();
        return skies.Contains(weather) ? new(hours, skies) : null;
    }

    public bool IsOpen(IReadOnlyList<(uint Weather, int Rate)> table, DateTimeOffset now)
        => Eorzea.IsUp(Hours, now) && (Skies.Count == 0 || Skies.Contains(Weather.At(table, now)));

    // Only whole-hour boundaries can change either condition. Search a week at most, in real time.
    public DateTimeOffset? Next(IReadOnlyList<(uint Weather, int Rate)> table, DateTimeOffset now)
    {
        const long hour = (long)Eorzea.RealSecondsPerHour;
        if (Skies.Count != 0 && !table.Any(r => r.Rate > 0 && Skies.Contains(r.Weather))) return null;
        var end = now.AddDays(7);
        var start = DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds() / hour * hour);
        for (var t = start; t <= end; t = t.AddSeconds(hour))
            if (IsOpen(table, t))
                return t < now ? now : t;
        return null;
    }
}
