using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Text;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// One zone's part of the travel-time table (<see cref="TravelTimeTable"/>): a grid of square cells over the zone's ground and, for each
/// of its aetherytes, the seconds from that aetheryte to each cell, once on the ground (walked, ridden where far) and, in a zone with
/// flying, once more with flying (<see cref="TravelTimeGrid"/> builds it). A cell with no ground the aetheryte's way reaches has no time.
/// </summary>
public sealed class ZoneTimeGrid
{
    /// <summary>A cell with no time.</summary>
    public const ushort None = ushort.MaxValue;

    /// <summary>The times are kept in steps of this many seconds (a cell is ridden across in about 2.7 s: finer would be noise).</summary>
    public const float Unit = 0.5f;

    public ZoneTimeGrid(uint territory, Vector2 origin, float cellSize, int columns, int rows, bool flying, IReadOnlyList<AetheryteTimes> aetherytes)
    {
        if (cellSize <= 0 || columns <= 0 || rows <= 0 || columns > ushort.MaxValue || rows > ushort.MaxValue)
            throw new ArgumentException($"zone {territory}: a grid of {columns} x {rows} cells of {cellSize} yalms isn't one");
        foreach (var a in aetherytes)
            if (a.Ground.Length != columns * rows || flying != (a.Flying != null) || a.Flying != null && a.Flying.Length != columns * rows)
                throw new ArgumentException($"zone {territory}: aetheryte {a.Id}'s times don't fit its grid");
        Territory = territory;
        Origin = origin;
        CellSize = cellSize;
        Columns = columns;
        Rows = rows;
        Flying = flying;
        Aetherytes = aetherytes;
    }

    public uint Territory { get; }
    /// <summary>The corner of the grid with the least x and z.</summary>
    public Vector2 Origin { get; }
    public float CellSize { get; }
    public int Columns { get; }
    public int Rows { get; }
    /// <summary>The zone has flying (a flight map is made there): each aetheryte has times with flying too.</summary>
    public bool Flying { get; }
    public IReadOnlyList<AetheryteTimes> Aetherytes { get; }

    /// <summary>One aetheryte's times: its id, the ground the times start from, and per cell (row by row) the times in <see cref="Unit"/>s.</summary>
    public sealed record AetheryteTimes(uint Id, Vector3 From, ushort[] Ground, ushort[]? Flying);

    /// <summary>
    /// The seconds from <paramref name="aetheryte"/> to <paramref name="goal"/> (across: a goal's height isn't always known), with flying
    /// when <paramref name="flying"/> and the zone has it: the times of the four cells round the goal blended by how near their middles
    /// are (cells with no time left out). <see cref="float.PositiveInfinity"/> where this aetheryte has no time there but another of the
    /// zone's has: the goal's ground is joined to that one's and not to this one's (no way from it, short of a lift or a flight). Null for
    /// an aetheryte not in the zone, outside the grid, or where no aetheryte has a time near the goal.
    /// </summary>
    public float? Seconds(uint aetheryte, Vector3 goal, bool flying)
    {
        AetheryteTimes? times = null;
        foreach (var a in Aetherytes)
            if (a.Id == aetheryte) { times = a; break; }
        if (times == null) return null;
        var x = (goal.X - Origin.X) / CellSize;
        var z = (goal.Z - Origin.Y) / CellSize;
        if (!(x >= 0 && z >= 0 && x < Columns && z < Rows)) return null;
        if (Blend(Layer(times, flying), x, z) is { } seconds) return seconds;
        foreach (var other in Aetherytes)
            if (other != times && Blend(Layer(other, flying), x, z) != null) return float.PositiveInfinity;
        return null;
    }

    private static ushort[] Layer(AetheryteTimes times, bool flying) => flying && times.Flying != null ? times.Flying : times.Ground;

    /// <summary>The cells round a place (in cells from the grid's corner) blended by how near their middles are, those with no time left out.</summary>
    private float? Blend(ushort[] cells, float x, float z)
    {
        var fx = x - 0.5f;
        var fz = z - 0.5f;
        var x0 = (int)MathF.Floor(fx);
        var z0 = (int)MathF.Floor(fz);
        var tx = fx - x0;
        var tz = fz - z0;
        float sum = 0, weights = 0;
        for (var dz = 0; dz <= 1; dz++)
            for (var dx = 0; dx <= 1; dx++)
            {
                int cx = x0 + dx, cz = z0 + dz;
                if (cx < 0 || cz < 0 || cx >= Columns || cz >= Rows) continue;
                var value = cells[cz * Columns + cx];
                if (value == None) continue;
                var weight = (dx == 0 ? 1 - tx : tx) * (dz == 0 ? 1 - tz : tz);
                if (weight <= 0) continue;
                sum += weight * value;
                weights += weight;
            }
        if (weights > 1e-4f) return sum / weights * Unit;
        // Only cells that weigh nothing here have times (the place on the line through other cells' middles): its own cell's, if any.
        var own = cells[Math.Min((int)z, Rows - 1) * Columns + Math.Min((int)x, Columns - 1)];
        return own == None ? null : own * Unit;
    }

    /// <summary>Seconds in the table's steps, rounded up (never quicker than worked out), at most just under <see cref="None"/>.</summary>
    public static ushort Steps(float seconds)
        => !(seconds >= 0) ? None : (ushort)Math.Min(None - 1, (int)MathF.Ceiling(seconds / Unit - 1e-3f));
}

/// <summary>
/// The travel-time table shipped with the plugin (<c>travel-times.bin</c>, built offline by <c>navlab traveltable</c> from the installed
/// game's files): for each zone with an aetheryte, the seconds from each aetheryte across a coarse grid of the zone
/// (<see cref="ZoneTimeGrid"/>). The teleport choice's second source (<see cref="TravelSource.Table"/>), after the zone's saved map and
/// before the straight line: it answers before the character has ever been in the zone. The file names the zones it was built for (the
/// zones with aetherytes when it was built), the zones and aetherytes it couldn't do with the reason, and each zone's grid, each packed on
/// its own (Brotli), so a zone is unpacked only when it is first asked for.
/// </summary>
public sealed class TravelTimeTable
{
    /// <summary>The file's layout; a file of another is refused. 2: the links table's hash (<see cref="Links"/>).</summary>
    public const int Format = 2;

    /// <summary>The resource's name in the plugin and its file in the plugin's Resources folder.</summary>
    public const string FileName = "travel-times.bin";

    private static readonly byte[] Magic = "PRTT"u8.ToArray();

    private readonly Dictionary<uint, byte[]> packed;
    private readonly Dictionary<uint, ZoneTimeGrid> unpacked = new();
    private readonly object gate = new();

    private TravelTimeTable(string source, string built, string links, IReadOnlyList<uint> claimed, IReadOnlyList<Skipped> skipped, Dictionary<uint, byte[]> packed)
    {
        Source = source;
        Built = built;
        Links = links;
        Claimed = claimed;
        Left = skipped;
        this.packed = packed;
    }

    /// <summary>What the table was built from, and when (for a reader of the file).</summary>
    public string Source { get; }
    public string Built { get; }
    /// <summary>
    /// The hash of the links table (<c>links.json</c>) the table's floods crossed the zones' lifts, ferries and shards by
    /// (<see cref="LinksHash"/>); empty where none was named. The release check compares it with the shipped links table: a changed one
    /// means the table must be rebuilt.
    /// </summary>
    public string Links { get; }

    /// <summary>
    /// A links table's hash for <see cref="Links"/>: SHA-256 of its bytes with carriage returns left out (a checkout's line ends don't
    /// change it), in hex.
    /// </summary>
    public static string LinksHash(byte[] json)
    {
        var bytes = Array.FindAll(json, b => b != (byte)'\r');
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
    }
    /// <summary>The zones the table was built for: every zone with an aetheryte when it was built (in a partial build, those asked for too).</summary>
    public IReadOnlyList<uint> Claimed { get; }
    /// <summary>The zones and aetherytes it couldn't do (aetheryte 0: the whole zone), each with the reason.</summary>
    public IReadOnlyList<Skipped> Left { get; }
    /// <summary>The zones it has times for.</summary>
    public IReadOnlyCollection<uint> Zones => packed.Keys;

    /// <summary>A zone, or one of its aetherytes (<see cref="Aetheryte"/> not 0), the table couldn't do, and why.</summary>
    public sealed record Skipped(uint Territory, uint Aetheryte, string Why);

    /// <summary>The start of a reason that is a fault of the build (an exception), not of the zone: a table with one isn't whole.</summary>
    public const string Failed = "failed: ";

    /// <summary>The zone's times, unpacked the first time they are asked for and kept; null for a zone the table doesn't have.</summary>
    /// <exception cref="InvalidDataException">The zone's part of the file is damaged.</exception>
    public ZoneTimeGrid? Zone(uint territory)
    {
        lock (gate)
        {
            if (unpacked.TryGetValue(territory, out var known)) return known;
            if (!packed.TryGetValue(territory, out var bytes)) return null;
            var zone = Unpack(bytes, territory);
            unpacked[territory] = zone;
            return zone;
        }
    }

    /// <summary>
    /// The table's time from an aetheryte (by its id) to <paramref name="goal"/> in <paramref name="zone"/>, with flying where
    /// <paramref name="mayFly"/>: a source for the teleport choice (<see cref="TravelTimes.InOrder"/>).
    /// </summary>
    public static Func<TeleportOption, TravelTime?> TimesTo(ZoneTimeGrid zone, Vector3 goal, bool mayFly)
        => option => zone.Seconds(option.Id, goal, mayFly) is { } seconds ? new TravelTime(seconds, TravelSource.Table) : null;

    /// <summary>
    /// What is wrong with the table, one line each (none: it is whole): a zone it was built for with neither times nor a reason, a zone
    /// or aetheryte whose build failed (a fault, not a reason), a zone's part that can't be unpacked or doesn't fit its grid, a zone with
    /// times it wasn't built for.
    /// </summary>
    public IReadOnlyList<string> Problems()
    {
        var problems = new List<string>();
        foreach (var s in Left)
            if (s.Why.StartsWith(Failed, StringComparison.Ordinal)) problems.Add($"zone {s.Territory}{(s.Aetheryte != 0 ? $" aetheryte {s.Aetheryte}" : "")}: {s.Why}");
        var claimed = Claimed.ToHashSet();
        var skippedZones = Left.Where(s => s.Aetheryte == 0).Select(s => s.Territory).ToHashSet();
        foreach (var zone in Claimed)
            if (!packed.ContainsKey(zone) && !skippedZones.Contains(zone)) problems.Add($"zone {zone}: built for, but no times and no reason");
        foreach (var zone in packed.Keys.OrderBy(z => z))
        {
            if (!claimed.Contains(zone)) problems.Add($"zone {zone}: has times but isn't among the zones the table was built for");
            try
            {
                var times = Zone(zone)!;
                if (times.Aetherytes.Count == 0) problems.Add($"zone {zone}: no aetheryte has times");
                foreach (var a in times.Aetherytes)
                    if (a.Ground.All(v => v == ZoneTimeGrid.None)) problems.Add($"zone {zone}: aetheryte {a.Id} reaches no cell");
            }
            catch (InvalidDataException e)
            {
                problems.Add($"zone {zone}: {e.Message}");
            }
        }
        return problems;
    }

    /// <summary>Writes a table: the zones built for, the ones left out with their reasons, and each zone's times.</summary>
    /// <param name="links">The links table's hash (<see cref="LinksHash"/>); empty: none.</param>
    public static void Write(Stream stream, IReadOnlyList<uint> claimed, IReadOnlyList<Skipped> skipped, IEnumerable<ZoneTimeGrid> zones, string source,
        string built, string links = "")
    {
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(Magic);
        writer.Write(Format);
        writer.Write(source);
        writer.Write(built);
        writer.Write(links);
        writer.Write(claimed.Count);
        foreach (var zone in claimed.OrderBy(z => z)) writer.Write(zone);
        writer.Write(skipped.Count);
        foreach (var s in skipped.OrderBy(s => s.Territory).ThenBy(s => s.Aetheryte))
        {
            writer.Write(s.Territory);
            writer.Write(s.Aetheryte);
            writer.Write(s.Why);
        }
        var blocks = zones.OrderBy(z => z.Territory).Select(z => (z.Territory, Bytes: Pack(z))).ToList();
        writer.Write(blocks.Count);
        foreach (var (territory, bytes) in blocks)
        {
            writer.Write(territory);
            writer.Write(bytes.Length);
            writer.Write(bytes);
        }
    }

    /// <summary>Writes a table from another's packed zones and new ones (a build of a few zones keeps the rest as they were).</summary>
    public static void Write(Stream stream, IReadOnlyList<uint> claimed, IReadOnlyList<Skipped> skipped, TravelTimeTable kept, IEnumerable<ZoneTimeGrid> zones,
        string source, string built, string links = "")
    {
        var fresh = zones.ToDictionary(z => z.Territory);
        var all = kept.packed.Keys.Where(z => !fresh.ContainsKey(z)).Select(z => kept.Zone(z)!).Concat(fresh.Values);
        Write(stream, claimed, skipped, all, source, built, links);
    }

    /// <summary>Reads a table's list of zones; each zone's times stay packed until asked for.</summary>
    /// <exception cref="InvalidDataException">Not a table, another format, or cut short.</exception>
    public static TravelTimeTable Read(Stream stream)
    {
        try
        {
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
            if (!reader.ReadBytes(Magic.Length).AsSpan().SequenceEqual(Magic)) throw new InvalidDataException($"{FileName} is not a travel-time table");
            var format = reader.ReadInt32();
            if (format != Format) throw new InvalidDataException($"{FileName} has format {format}; this build reads {Format}");
            var source = reader.ReadString();
            var built = reader.ReadString();
            var links = reader.ReadString();
            var claimed = new uint[Count(reader.ReadInt32())];
            for (var i = 0; i < claimed.Length; i++) claimed[i] = reader.ReadUInt32();
            var skipped = new Skipped[Count(reader.ReadInt32())];
            for (var i = 0; i < skipped.Length; i++) skipped[i] = new Skipped(reader.ReadUInt32(), reader.ReadUInt32(), reader.ReadString());
            var zones = Count(reader.ReadInt32());
            var packed = new Dictionary<uint, byte[]>(zones);
            for (var i = 0; i < zones; i++)
            {
                var territory = reader.ReadUInt32();
                var length = reader.ReadInt32();
                if (length <= 0 || length > 64 << 20) throw new InvalidDataException($"{FileName}: zone {territory} has a part of {length} bytes");
                var bytes = reader.ReadBytes(length);
                if (bytes.Length != length) throw new InvalidDataException($"{FileName} is cut short in zone {territory}");
                if (!packed.TryAdd(territory, bytes)) throw new InvalidDataException($"{FileName} has zone {territory} twice");
            }
            return new TravelTimeTable(source, built, links, claimed, skipped, packed);
        }
        catch (EndOfStreamException e)
        {
            throw new InvalidDataException($"{FileName} is cut short", e);
        }
    }

    private static int Count(int count) => count is >= 0 and <= 100_000 ? count : throw new InvalidDataException($"{FileName} names {count} entries");

    private static byte[] Pack(ZoneTimeGrid zone)
    {
        using var raw = new MemoryStream();
        using (var w = new BinaryWriter(raw, Encoding.UTF8, leaveOpen: true))
        {
            w.Write(zone.Territory);
            w.Write(zone.Origin.X);
            w.Write(zone.Origin.Y);
            w.Write(zone.CellSize);
            w.Write((ushort)zone.Columns);
            w.Write((ushort)zone.Rows);
            w.Write(zone.Flying);
            w.Write((ushort)zone.Aetherytes.Count);
            foreach (var a in zone.Aetherytes)
            {
                w.Write(a.Id);
                w.Write(a.From.X);
                w.Write(a.From.Y);
                w.Write(a.From.Z);
                WriteCells(w, a.Ground, zone.Columns);
                if (a.Flying != null) WriteCells(w, a.Flying, zone.Columns);
            }
        }
        using var output = new MemoryStream();
        using (var brotli = new BrotliStream(output, CompressionLevel.SmallestSize, leaveOpen: true)) raw.WriteTo(brotli);
        return output.ToArray();
    }

    /// <summary>
    /// A layer of cells, each row as the change from the cell before it (neighbouring cells differ by a few steps, so the packing finds
    /// the same small numbers again and again): a few times smaller packed than the plain times.
    /// </summary>
    private static void WriteCells(BinaryWriter w, ushort[] cells, int columns)
    {
        for (var i = 0; i < cells.Length; i++)
            w.Write((ushort)(i % columns == 0 ? cells[i] : cells[i] - cells[i - 1]));
    }

    private static void ReadCells(BinaryReader r, ushort[] cells, int columns)
    {
        for (var i = 0; i < cells.Length; i++)
            cells[i] = (ushort)(i % columns == 0 ? r.ReadUInt16() : cells[i - 1] + r.ReadUInt16());
    }

    private static ZoneTimeGrid Unpack(byte[] bytes, uint territory)
    {
        try
        {
            using var brotli = new BrotliStream(new MemoryStream(bytes), CompressionMode.Decompress);
            using var r = new BinaryReader(brotli, Encoding.UTF8);
            var id = r.ReadUInt32();
            if (id != territory) throw new InvalidDataException($"its part names zone {id}");
            var origin = new Vector2(r.ReadSingle(), r.ReadSingle());
            var cell = r.ReadSingle();
            int columns = r.ReadUInt16(), rows = r.ReadUInt16();
            var flying = r.ReadBoolean();
            var count = r.ReadUInt16();
            var aetherytes = new List<ZoneTimeGrid.AetheryteTimes>(count);
            for (var i = 0; i < count; i++)
            {
                var aetheryte = r.ReadUInt32();
                var from = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                var ground = new ushort[columns * rows];
                ReadCells(r, ground, columns);
                ushort[]? air = null;
                if (flying)
                {
                    air = new ushort[columns * rows];
                    ReadCells(r, air, columns);
                }
                aetherytes.Add(new ZoneTimeGrid.AetheryteTimes(aetheryte, from, ground, air));
            }
            if (brotli.ReadByte() != -1) throw new InvalidDataException("its part goes on past its grid");
            return new ZoneTimeGrid(territory, origin, cell, columns, rows, flying, aetherytes);
        }
        catch (Exception e) when (e is IOException or ArgumentException)
        {
            throw new InvalidDataException($"zone {territory}'s part can't be unpacked ({e.Message})", e);
        }
    }
}
