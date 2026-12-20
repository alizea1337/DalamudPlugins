using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using Provenance.Core.Logic.Fishing;

namespace Provenance.Modules.Ocean.Logic;

public enum OceanRegion { Indigo, Ruby }

/// <summary>The sheet's flags, one letter each in the table: T, I, M and F.</summary>
[Flags]
public enum OceanFishFlags
{
    None = 0,
    /// <summary>T: catching it can start a spectral current.</summary>
    StartsCurrent = 1,
    /// <summary>I: bites only under Fisher's Intuition.</summary>
    Intuition = 2,
    /// <summary>M: caught by mooching.</summary>
    Mooched = 4,
    /// <summary>F: a fabled fish (bites only under Fisher's Intuition).</summary>
    Fabled = 8,
}

/// <summary>How many fish one multi-hook lands: the sheet's lowest and highest count.</summary>
public sealed record OceanYield(int Low, int High);

/// <summary>
/// One fish from the community "Ocean Fishing Data" sheet (Resources/oceanfish.json, built by tools/OceanFishData): when it
/// bites after the cast on each bait, its Double and Triple Hook yields, tug, hookset, base points and current times.
/// </summary>
/// <param name="Bites">Bait item id to the bite window in seconds after the cast (Cast-macro timings).</param>
/// <param name="Stop">The sheet's short stop name ("Galadion"), for tests and the debug log.</param>
/// <param name="Flags">The sheet's flags (<see cref="OceanFishFlags"/>).</param>
/// <param name="Times">Spectral current periods; <see cref="VoyageTime.Unknown"/> for normal water.</param>
public sealed record OceanFishFacts(uint ItemId, OceanRegion Region, string Stop, OceanFishFlags Flags, bool Spectral, VoyageTime Times, int Points,
    OceanYield DoubleHook, OceanYield TripleHook, Tug Tug, HookSet HookSet,
    IReadOnlyDictionary<uint, (double From, double Until)> Bites)
{
    /// <summary>Only bites under Fisher's Intuition (intuition and fabled fish).</summary>
    public bool NeedsIntuition => (Flags & (OceanFishFlags.Intuition | OceanFishFlags.Fabled)) != 0;

    /// <summary>Bites at this time of day in this water (normal-water fish at any time).</summary>
    public bool BitesAt(VoyageTime time) => !Spectral || (Times & time) != 0;
}

/// <summary>Reads the shipped table. Pure.</summary>
public static class OceanFacts
{
    /// <summary>The table's shape (its "format" key); a table without the key is read as this one.</summary>
    public const int Format = 1;

    /// <summary>
    /// The fish the table holds. Tolerant: a later format this build doesn't know gives none, and a row it can't read (an
    /// unknown route among them) is skipped (a stop with a fish missing keeps the older rules).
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
            if (Region(f.GetProperty("route").GetString()) is not { } region) return null;
            return new OceanFishFacts(id, region,
                f.GetProperty("stop").GetString() ?? "",
                Flags(f.GetProperty("flags").GetString()),
                f.GetProperty("spectral").GetBoolean(),
                (VoyageTime)f.GetProperty("times").GetByte(),
                f.GetProperty("points").GetInt32(),
                Yield(f.GetProperty("dh")), Yield(f.GetProperty("th")),
                Enum.TryParse<Tug>(f.GetProperty("tug").GetString(), out var tug) ? tug : Tug.Unknown,
                Enum.TryParse<HookSet>(f.GetProperty("hookset").GetString(), out var hookset) ? hookset : HookSet.Unknown,
                bites);
        }
        catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException or FormatException or OverflowException or IndexOutOfRangeException or ArgumentException)
        {
            return null;
        }
    }

    private static OceanYield Yield(JsonElement e) => new(e[0].GetInt32(), e[1].GetInt32());

    /// <summary>The table's route name; null for one this build doesn't know (the row is skipped, not read as Indigo).</summary>
    private static OceanRegion? Region(string? route) => route switch
    {
        "indigo" => OceanRegion.Indigo,
        "ruby" => OceanRegion.Ruby,
        _ => null,
    };

    /// <summary>The flag letters; a letter this build doesn't know is ignored.</summary>
    private static OceanFishFlags Flags(string? letters)
    {
        var flags = OceanFishFlags.None;
        foreach (var c in letters ?? "")
            flags |= c switch
            {
                'T' => OceanFishFlags.StartsCurrent,
                'I' => OceanFishFlags.Intuition,
                'M' => OceanFishFlags.Mooched,
                'F' => OceanFishFlags.Fabled,
                _ => OceanFishFlags.None,
            };
        return flags;
    }
}
