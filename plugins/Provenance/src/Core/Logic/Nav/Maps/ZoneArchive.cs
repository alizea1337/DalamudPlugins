using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using Provenance.Core.Logic.Nav.Air;
using Provenance.Core.Logic.Nav.Ground;

namespace Provenance.Core.Logic.Nav.Maps;

/// <summary>One ground tile as saved: its place, its fingerprint, and the tile's bytes compressed.</summary>
public sealed record SavedTile(TileCoord Coord, ulong Fingerprint, byte[] Packed);

/// <summary>A zone's flight map as saved: the fingerprint of the scene it was built from, and the map's bytes compressed.</summary>
public sealed record SavedFlight(ulong Fingerprint, byte[] Packed);

/// <summary>Turns tiles and flight maps into what a saved map holds, and back.</summary>
public static class MapPacking
{
    /// <summary>No packed piece unpacks to more than this (a damaged length can't make it allocate without end).</summary>
    private const int MaxUnpacked = 256 << 20;

    /// <summary>
    /// The tile packed for saving, or null with the reason when it is not to be saved: a tile with a
    /// <see cref="GroundTile.Problem"/> is built again next time, never saved, and a tile that fails to turn into
    /// bytes is left out the same way.
    /// </summary>
    public static SavedTile? Pack(GroundTile tile, out string? why)
    {
        why = null;
        if (tile.Problem != null)
        {
            why = $"tile {tile.Coord} has a problem ({tile.Problem})";
            return null;
        }
        try
        {
            return new SavedTile(tile.Coord, tile.Fingerprint, Compress(tile.ToBytes()));
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or ArgumentException)
        {
            why = $"tile {tile.Coord} couldn't be packed: {e.Message}";
            return null;
        }
    }

    /// <summary>Every tile that can be saved, packed; the others are counted in <paramref name="skipped"/> and left out.</summary>
    public static List<SavedTile> PackAll(IEnumerable<GroundTile> tiles, out int skipped)
    {
        var packed = new List<SavedTile>();
        skipped = 0;
        foreach (var tile in tiles)
        {
            if (Pack(tile, out _) is { } saved) packed.Add(saved);
            else skipped++;
        }
        return packed;
    }

    /// <summary>
    /// The tile back; <see cref="InvalidDataException"/> when the bytes are damaged or name another place or
    /// fingerprint than the entry they were saved under.
    /// </summary>
    public static GroundTile Unpack(SavedTile saved, GroundSettings settings)
    {
        var tile = GroundTile.FromBytes(Decompress(saved.Packed), settings);
        if (tile.Coord != saved.Coord) throw new InvalidDataException($"A saved tile filed under {saved.Coord} holds tile {tile.Coord}.");
        if (tile.Fingerprint != saved.Fingerprint) throw new InvalidDataException($"A saved tile at {saved.Coord} holds another fingerprint than its entry.");
        return tile;
    }

    public static SavedFlight Pack(AirMap map, ulong fingerprint)
    {
        using var raw = new MemoryStream();
        map.Save(raw);
        return new SavedFlight(fingerprint, Compress(raw.ToArray()));
    }

    /// <summary>The flight map back; <see cref="InvalidDataException"/> when the bytes are damaged.</summary>
    public static AirMap Unpack(SavedFlight saved)
    {
        using var raw = new MemoryStream(Decompress(saved.Packed));
        return AirMap.Load(raw);
    }

    private static byte[] Compress(byte[] data)
    {
        using var output = new MemoryStream();
        using (var brotli = new BrotliStream(output, CompressionLevel.Optimal, leaveOpen: true)) brotli.Write(data);
        return output.ToArray();
    }

    private static byte[] Decompress(byte[] packed)
    {
        try
        {
            using var input = new MemoryStream(packed);
            using var brotli = new BrotliStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = brotli.Read(buffer)) > 0)
            {
                if (output.Length + read > MaxUnpacked) throw new InvalidDataException("A saved map piece unpacks to more than any map holds.");
                output.Write(buffer, 0, read);
            }
            return output.ToArray();
        }
        catch (Exception e) when (e is not InvalidDataException)
        {
            throw new InvalidDataException("A saved map piece can't be unpacked: " + e.Message, e);
        }
    }
}

/// <summary>
/// A zone's saved map: the ground tiles built so far, each with the fingerprint of what it was built from, and the
/// flight map with the fingerprint of the scene it was built from. One file per zone, of this form (little-endian):
/// <code>
/// "PNM1" (4 bytes), format (2), territory (4), number of tiles (4)
/// per tile: X (4), Z (4), fingerprint (8), length (4), the packed tile
/// flight map present (1); if so: fingerprint (8), length (4), the packed map
/// checksum (8): FNV-1a of every byte before it
/// </code>
/// A file whose checksum doesn't match, that is cut off, or that holds anything after the checksum is turned away
/// whole (<see cref="InvalidDataException"/>): the zone is then built again. Each packed tile also carries the
/// tile's own length and checksum (<see cref="GroundTile.ToBytes"/>).
/// </summary>
public sealed class ZoneArchive
{
    private const uint Magic = 0x314D_4E50; // "PNM1"
    private const ushort Format = 1;
    /// <summary>More tiles than the ground map can hold is a damaged count.</summary>
    private const int MaxTiles = 1 << 16;

    public ZoneArchive(uint territory, IEnumerable<SavedTile> tiles, SavedFlight? flight)
    {
        Territory = territory;
        var all = new SortedDictionary<TileCoord, SavedTile>(Comparer<TileCoord>.Create((a, b) => a.Z != b.Z ? a.Z.CompareTo(b.Z) : a.X.CompareTo(b.X)));
        foreach (var tile in tiles) all[tile.Coord] = tile;
        Tiles = all;
        Flight = flight;
    }

    public uint Territory { get; }

    /// <summary>In a fixed order (Z, then X), so the same map gives the same bytes.</summary>
    public IReadOnlyDictionary<TileCoord, SavedTile> Tiles { get; }

    public SavedFlight? Flight { get; }

    public byte[] ToBytes()
    {
        using var stream = new MemoryStream();
        using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            w.Write(Magic);
            w.Write(Format);
            w.Write(Territory);
            w.Write(Tiles.Count);
            foreach (var tile in Tiles.Values)
            {
                w.Write(tile.Coord.X);
                w.Write(tile.Coord.Z);
                w.Write(tile.Fingerprint);
                w.Write(tile.Packed.Length);
                w.Write(tile.Packed);
            }
            w.Write(Flight != null);
            if (Flight != null)
            {
                w.Write(Flight.Fingerprint);
                w.Write(Flight.Packed.Length);
                w.Write(Flight.Packed);
            }
        }
        var body = stream.ToArray();
        var file = new byte[body.Length + 8];
        body.CopyTo(file, 0);
        BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(body.Length), Checksum(body));
        return file;
    }

    /// <exception cref="InvalidDataException">Not a saved map of this format, cut off, or damaged.</exception>
    public static ZoneArchive FromBytes(ReadOnlySpan<byte> file)
    {
        if (file.Length < 4 + 2 + 4 + 4 + 1 + 8) throw new InvalidDataException("A saved map too short to be one.");
        if (BinaryPrimitives.ReadUInt32LittleEndian(file) != Magic) throw new InvalidDataException("Not a saved map.");
        if (BinaryPrimitives.ReadUInt16LittleEndian(file[4..]) != Format) throw new InvalidDataException("A saved map in another format.");
        var body = file[..^8];
        if (BinaryPrimitives.ReadUInt64LittleEndian(file[^8..]) != Checksum(body)) throw new InvalidDataException("A damaged saved map (its checksum doesn't match).");

        var at = 6;
        var territory = BinaryPrimitives.ReadUInt32LittleEndian(Take(body, ref at, 4));
        var count = BinaryPrimitives.ReadInt32LittleEndian(Take(body, ref at, 4));
        if (count < 0 || count > MaxTiles) throw new InvalidDataException($"A saved map with {count} tiles.");
        var tiles = new List<SavedTile>(Math.Min(count, 4096));
        for (var i = 0; i < count; i++)
        {
            var x = BinaryPrimitives.ReadInt32LittleEndian(Take(body, ref at, 4));
            var z = BinaryPrimitives.ReadInt32LittleEndian(Take(body, ref at, 4));
            var fingerprint = BinaryPrimitives.ReadUInt64LittleEndian(Take(body, ref at, 8));
            var packed = Bytes(body, ref at);
            tiles.Add(new SavedTile(new TileCoord(x, z), fingerprint, packed));
        }
        SavedFlight? flight = null;
        var hasFlight = Take(body, ref at, 1)[0];
        if (hasFlight > 1) throw new InvalidDataException("A damaged saved map (the flight map's mark).");
        if (hasFlight == 1)
        {
            var fingerprint = BinaryPrimitives.ReadUInt64LittleEndian(Take(body, ref at, 8));
            flight = new SavedFlight(fingerprint, Bytes(body, ref at));
        }
        if (at != body.Length) throw new InvalidDataException("A damaged saved map (bytes after its end).");
        return new ZoneArchive(territory, tiles, flight);
    }

    private static ReadOnlySpan<byte> Take(ReadOnlySpan<byte> body, ref int at, int length)
    {
        if (length < 0 || at + length > body.Length) throw new InvalidDataException("A cut-off saved map.");
        var part = body.Slice(at, length);
        at += length;
        return part;
    }

    private static byte[] Bytes(ReadOnlySpan<byte> body, ref int at)
    {
        var length = BinaryPrimitives.ReadInt32LittleEndian(Take(body, ref at, 4));
        return Take(body, ref at, length).ToArray();
    }

    private static ulong Checksum(ReadOnlySpan<byte> bytes)
    {
        var hash = Fnv.Start();
        hash.Add(bytes);
        return hash.Value;
    }
}
