using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Provenance.Core.Logic.Fishing;

namespace Provenance.Modules.Ocean.Logic;

/// <summary>Who fished a voyage: Provenance at every stop, the player at every stop, or each at some.</summary>
public enum VoyagePlayer { Provenance, Player, Both }

/// <summary>A voyage mission and how far the voyage got with it (the objective's target comes from the Mission sheet).</summary>
public sealed record VoyageMission(uint Id, int Count);

/// <summary>
/// One finished voyage as kept for the Statistics card. Game ids only, never a name (names come from the sheets when
/// shown). A value that couldn't be read safely is null.
/// </summary>
/// <param name="At">When the voyage finished, Unix seconds.</param>
/// <param name="Route">The IKDRoute row.</param>
/// <param name="Stops">The three stops' IKDSpot rows, in order (empty when the route wasn't known).</param>
/// <param name="Times">Each stop's time of day.</param>
/// <param name="Points">The final score, bonuses included.</param>
/// <param name="FishPoints">The fish's own points before bonuses (only the result window shows them).</param>
/// <param name="Bonuses">The IKDContentBonus rows earned.</param>
/// <param name="Caught">Fish caught over the voyage.</param>
/// <param name="Currents">Spectral currents seen at each stop; null when the voyage wasn't watched from its first stop.</param>
/// <param name="Played">Who fished; null when the voyage wasn't watched from its first stop.</param>
public sealed record VoyageRecord(long At, uint Route, IReadOnlyList<uint> Stops, IReadOnlyList<VoyageTime> Times,
    uint? Points, uint? FishPoints, IReadOnlyList<uint> Bonuses, int? Caught, IReadOnlyList<int>? Currents,
    IReadOnlyList<VoyageMission> Missions, VoyagePlayer? Played, uint? Experience, int? PurpleScrips, int? OrangeScrips)
{
    /// <summary>Spectral currents over the whole voyage; null when not watched from the start.</summary>
    public int? CurrentCount => Currents?.Sum();
}

/// <summary>
/// The per-character voyage file: one JSON object per line (<c>ocean/&lt;content id&gt;.jsonl</c> in the config folder).
/// Reading is tolerant: a damaged line, or one from a later format, is skipped and the others are kept.
/// </summary>
public static class VoyageBook
{
    public const int Format = 1;
    private const long MaxFileBytes = 8 * 1024 * 1024;
    /// <summary>The latest time kept: two days inside the calendar's end, so a local time is still a date.</summary>
    private const long MaxAt = 253_402_300_799 - 2 * 86_400;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private sealed record Row(int V, long? At, uint Route, uint[]? Stops, VoyageTime[]? Times, uint? Points, uint? FishPoints,
        uint[]? Bonuses, int? Caught, int[]? Currents, VoyageMission[]? Missions, VoyagePlayer? Played, uint? Exp, int? Purple, int? Orange);

    public static string Line(VoyageRecord r) => JsonSerializer.Serialize(new Row(Format, r.At, r.Route, r.Stops.ToArray(), r.Times.ToArray(),
        r.Points, r.FishPoints, r.Bonuses.ToArray(), r.Caught, r.Currents?.ToArray(), r.Missions.ToArray(), r.Played,
        r.Experience, r.PurpleScrips, r.OrangeScrips), Json);

    /// <summary>The voyage on one line; null for a damaged line, a later format, or one without a time a calendar can show.</summary>
    public static VoyageRecord? Parse(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        try
        {
            var row = JsonSerializer.Deserialize<Row>(line, Json);
            if (row is not { V: Format, At: { } at and >= 0 and <= MaxAt }) return null;
            return new VoyageRecord(at, row.Route, row.Stops ?? [], row.Times ?? [], row.Points, row.FishPoints, row.Bonuses ?? [],
                row.Caught, row.Currents, row.Missions?.OfType<VoyageMission>().ToArray() ?? [], row.Played, row.Exp, row.Purple, row.Orange);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Every readable voyage, oldest first.</summary>
    public static IReadOnlyList<VoyageRecord> Read(IEnumerable<string> lines)
        => lines.Select(Parse).OfType<VoyageRecord>().OrderBy(r => r.At).ToArray();

    /// <summary>The sailing a time falls in: registration opens every two hours on the even UTC hour, and the voyage ends before the next.</summary>
    public static long Sailing(long unixSeconds) => Math.DivRem(unixSeconds, 7200, out var rest) - (rest < 0 ? 1 : 0);

    /// <summary>A voyage of this sailing is already kept (a plugin reload while the result window is up mustn't add it twice).</summary>
    public static bool Has(IEnumerable<VoyageRecord> kept, long unixSeconds)
    {
        var sailing = Sailing(unixSeconds);
        return kept.Any(r => Sailing(r.At) == sailing);
    }

    /// <summary>
    /// The file's voyages: none when it is missing or too large, null when it can't be read now (another program holds
    /// it), so the caller doesn't take a locked book for an empty one.
    /// </summary>
    public static IReadOnlyList<VoyageRecord>? Load(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > MaxFileBytes) return [];
            return Read(File.ReadLines(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Adds one voyage at the end of the file (creating its folder); false when it can't be written. A last line cut short
    /// (a crash mid-write) is ended first, so the new voyage starts on its own line.
    /// </summary>
    public static bool Append(string path, VoyageRecord record)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
            var lead = "";
            if (file.Length > 0)
            {
                file.Seek(-1, SeekOrigin.End);
                if (file.ReadByte() != '\n') lead = "\n";
            }
            file.Seek(0, SeekOrigin.End);
            var bytes = System.Text.Encoding.UTF8.GetBytes(lead + Line(record) + "\n");
            file.Write(bytes);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Deletes the file; false when it can't be.</summary>
    public static bool Clear(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
