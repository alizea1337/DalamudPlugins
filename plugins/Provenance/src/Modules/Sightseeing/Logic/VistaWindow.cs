using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Timing;

namespace Provenance.Modules.Sightseeing.Logic;

internal sealed class VistaWindow(uint hours, IReadOnlyList<uint> skies)
{
    public uint Hours { get; } = hours;
    public IReadOnlyList<uint> Skies { get; } = skies;
    private const long Hour = (long)Eorzea.RealSecondsPerHour;
    private IReadOnlyList<(uint Weather, int Rate)>? cachedTable;
    private DateTimeOffset cachedHour;
    private DateTimeOffset? opening;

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
        // GatherData keeps each zone table for the lifetime of the catalogue.
        var start = DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds() / Hour * Hour);
        if (cachedHour != start || !ReferenceEquals(cachedTable, table))
        {
            opening = Search(table, start);
            cachedHour = start;
            cachedTable = table;
        }
        return opening < now ? now : opening;
    }

    private DateTimeOffset? Search(IReadOnlyList<(uint Weather, int Rate)> table, DateTimeOffset start)
    {
        if (Skies.Count != 0 && !table.Any(r => r.Rate > 0 && Skies.Contains(r.Weather))) return null;
        var end = start.AddDays(7);
        for (var t = start; t <= end; t = t.AddSeconds(Hour))
            if (IsOpen(table, t)) return t;
        return null;
    }
}
