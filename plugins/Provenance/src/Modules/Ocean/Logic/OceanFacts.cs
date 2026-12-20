using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using Provenance.Core.Logic.Fishing;

namespace Provenance.Modules.Ocean.Logic;

public enum OceanRegion { Indigo, Ruby }

/// <summary>
/// One fish from the community "Ocean Fishing Data" sheet (Resources/oceanfish.json, built by tools/OceanFishData): when it
/// bites after the cast on each bait, its Double and Triple Hook yields, tug, hookset, base points and current times.
/// </summary>
/// <param name="Bites">Bait item id to the bite window in seconds after the cast (Cast-macro timings).</param>
/// <param name="Stop">The sheet's short stop name ("Galadion"), for tests and the debug log.</param>
/// <param name="Flags">The sheet's flags: T starts a current, I needs Fisher's Intuition, M is mooched, F is fabled.</param>
/// <param name="Times">Spectral current periods; <see cref="VoyageTime.Unknown"/> for normal water.</param>
public sealed record OceanFishFacts(uint ItemId, OceanRegion Region, string Stop, string Flags, bool Spectral, VoyageTime Times, int Points,
    (int Low, int High) DoubleHook, (int Low, int High) TripleHook, Tug Tug, HookSet HookSet,
    IReadOnlyDictionary<uint, (double From, double Until)> Bites)
{
    /// <summary>Only bites under Fisher's Intuition (intuition and fabled fish).</summary>
    public bool NeedsConditions => Flags.Contains('I') || Flags.Contains('F');

    /// <summary>Bites at this time of day in this water (normal-water fish at any time).</summary>
    public bool BitesAt(VoyageTime time) => !Spectral || (Times & time) != 0;
}

/// <summary>Reads the shipped table. Pure.</summary>
public static class OceanFacts
{
    /// <summary>The table's shape (its "format" key); a table without the key is read as this one.</summary>
    public const int Format = 1;

    /// <summary>
    /// The fish the table holds. Tolerant: a later format this build doesn't know gives none, and a row it can't read is
    /// skipped (a stop with a fish missing keeps the older rules).
    /// </summary>
    public static IReadOnlyDictionary<uint, OceanFishFacts> Read(JsonElement root)
    {
        var result = new Dictionary<uint, OceanFishFacts>();
        if (root.TryGetProperty("format", out var format) && (format.ValueKind != JsonValueKind.Number || !format.TryGetInt32(out var version) || version != Format))
            return result;
        if (!root.TryGetProperty("fish", out var all) || all.ValueKind != JsonValueKind.Object) return result;
        foreach (var row in all.EnumerateObject())
        {
            if (Row(row) is { } fish) result[fish.ItemId] = fish;
        }
        return result;
    }

    private static OceanFishFacts? Row(JsonProperty row)
    {
        try
        {
            var f = row.Value;
            var bites = new Dictionary<uint, (double, double)>();
            foreach (var b in f.GetProperty("bites").EnumerateObject())
                bites[uint.Parse(b.Name, CultureInfo.InvariantCulture)] = (b.Value[0].GetDouble(), b.Value[1].GetDouble());
            var id = uint.Parse(row.Name, CultureInfo.InvariantCulture);
            return new OceanFishFacts(id,
                f.GetProperty("route").GetString() == "ruby" ? OceanRegion.Ruby : OceanRegion.Indigo,
                f.GetProperty("stop").GetString() ?? "",
                f.GetProperty("flags").GetString() ?? "",
                f.GetProperty("spectral").GetBoolean(),
                (VoyageTime)f.GetProperty("times").GetByte(),
                f.GetProperty("points").GetInt32(),
                Pair(f.GetProperty("dh")), Pair(f.GetProperty("th")),
                Enum.TryParse<Tug>(f.GetProperty("tug").GetString(), out var tug) ? tug : Tug.Unknown,
                Enum.TryParse<HookSet>(f.GetProperty("hookset").GetString(), out var hookset) ? hookset : HookSet.Unknown,
                bites);
        }
        catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException or FormatException or OverflowException or IndexOutOfRangeException or ArgumentException)
        {
            return null;
        }
    }

    private static (int, int) Pair(JsonElement e) => (e[0].GetInt32(), e[1].GetInt32());
}
