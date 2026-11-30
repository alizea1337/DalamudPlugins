using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using Provenance.Core.Logic.Nav.Air;
using Provenance.Core.Logic.Nav.Ground;

namespace Provenance.Core.Logic.Nav.Maps;

/// <summary>One ground tile as saved: its place, its fingerprint, and the tile's bytes (<see cref="GroundTile.ToBytes"/>).</summary>
public sealed record SavedTile(TileCoord Coord, ulong Fingerprint, byte[] Bytes);

/// <summary>A zone's flight map as saved: the fingerprint of the scene it was built from, and the map's bytes (<see cref="AirMap.Save"/>).</summary>
public sealed record SavedFlight(ulong Fingerprint, byte[] Bytes);

/// <summary>Turns tiles and flight maps into what a saved map holds, and back.</summary>
public static class MapPacking
{
    /// <summary>
    /// The tile ready for saving, or null with the reason when it is not to be saved: a tile with a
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
            return new SavedTile(tile.Coord, tile.Fingerprint, tile.ToBytes());
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or ArgumentException)
        {
            why = $"tile {tile.Coord} couldn't be turned into bytes: {e.Message}";
            return null;
        }
    }

    /// <summary>Every tile that can be saved; the others are counted in <paramref name="skipped"/> and left out.</summary>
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
        var tile = GroundTile.FromBytes(saved.Bytes, settings);
        if (tile.Coord != saved.Coord) throw new InvalidDataException($"A saved tile filed under {saved.Coord} holds tile {tile.Coord}.");
        if (tile.Fingerprint != saved.Fingerprint) throw new InvalidDataException($"A saved tile at {saved.Coord} holds another fingerprint than its entry.");
        return tile;
    }

    public static SavedFlight Pack(AirMap map, ulong fingerprint)
    {
        using var raw = new MemoryStream();
        map.Save(raw);
        return new SavedFlight(fingerprint, raw.ToArray());
    }

    /// <summary>The flight map back; <see cref="InvalidDataException"/> when the bytes are damaged.</summary>
    public static AirMap Unpack(SavedFlight saved)
    {
        using var raw = new MemoryStream(saved.Bytes, writable: false);
        return AirMap.Load(raw);
    }
}

/// <summary>
/// A zone's saved map: the ground tiles built so far, each with the fingerprint of what it was built from, and the
/// flight map with the fingerprint of the scene it was built from. One file per zone, of this form (little-endian):
/// <code>
/// "PNM2" (4 bytes), format (2), territory (4), length of the body unpacked (4)
/// the body, packed with Brotli (one stream, so what tiles share is packed once):
///   number of tiles (4); per tile: X (4), Z (4), fingerprint (8), length (4), the tile's bytes
///   flight map present (1); if so: fingerprint (8), length (4), the map's bytes
/// checksum (8): FNV-1a of the header and the unpacked body
/// </code>
/// A file whose checksum doesn't match, that is cut off, or that holds anything after the checksum is turned away
/// whole (<see cref="InvalidDataException"/>): the zone is then built again. Each tile's bytes also carry the tile's
/// own length and checksum (<see cref="GroundTile.ToBytes"/>).
/// </summary>
public sealed class ZoneArchive
{
    private const uint Magic = 0x324D_4E50; // "PNM2"
    private const ushort Format = 2;
    private const int Header = 4 + 2 + 4 + 4;
    /// <summary>More tiles than the ground map can hold is a damaged count.</summary>
    private const int MaxTiles = 1 << 16;
    /// <summary>No saved map unpacks to more than this (a damaged length can't make it allocate without end).</summary>
    private const int MaxBody = 512 << 20;
    /// <summary>
    /// Brotli's quality (0 to 11). Measured on the bench (navlab mapsession) with the Dravanian Forelands' whole map: 5 packs
    /// it to 10.1 MB in about a second on the coordinating thread (which saves at most once a minute); 7 gives 9.95 MB in
    /// 2.4 s, 9 gives 9.86 MB in 7.5 s. Packing each tile on its own instead lost what tiles share: 12.4 MB.
    /// </summary>
    private const int Quality = 5;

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
        using var body = new MemoryStream();
        using (var w = new BinaryWriter(body, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            w.Write(Tiles.Count);
            foreach (var tile in Tiles.Values)
            {
                w.Write(tile.Coord.X);
                w.Write(tile.Coord.Z);
                w.Write(tile.Fingerprint);
                w.Write(tile.Bytes.Length);
                w.Write(tile.Bytes);
            }
            w.Write(Flight != null);
            if (Flight != null)
            {
                w.Write(Flight.Fingerprint);
                w.Write(Flight.Bytes.Length);
                w.Write(Flight.Bytes);
            }
        }
        var raw = body.GetBuffer().AsSpan(0, (int)body.Length);
        if (raw.Length > MaxBody) throw new InvalidOperationException("A zone's map too large to save.");

        Span<byte> head = stackalloc byte[Header];
        BinaryPrimitives.WriteUInt32LittleEndian(head, Magic);
        BinaryPrimitives.WriteUInt16LittleEndian(head[4..], Format);
        BinaryPrimitives.WriteUInt32LittleEndian(head[6..], Territory);
        BinaryPrimitives.WriteInt32LittleEndian(head[10..], raw.Length);

        var packed = new byte[BrotliEncoder.GetMaxCompressedLength(raw.Length)];
        if (!BrotliEncoder.TryCompress(raw, packed, out var written, Quality, 22)) throw new InvalidOperationException("Brotli couldn't pack the map.");
        var file = new byte[Header + written + 8];
        head.CopyTo(file);
        packed.AsSpan(0, written).CopyTo(file.AsSpan(Header));
        BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(Header + written), Checksum(head, raw));
        return file;
    }

    /// <exception cref="InvalidDataException">Not a saved map of this format, cut off, or damaged.</exception>
    public static ZoneArchive FromBytes(ReadOnlySpan<byte> file)
    {
        if (file.Length < Header + 8) throw new InvalidDataException("A saved map too short to be one.");
        if (BinaryPrimitives.ReadUInt32LittleEndian(file) != Magic) throw new InvalidDataException("Not a saved map of this format.");
        if (BinaryPrimitives.ReadUInt16LittleEndian(file[4..]) != Format) throw new InvalidDataException("A saved map in another format.");
        var length = BinaryPrimitives.ReadInt32LittleEndian(file[10..]);
        if (length < 5 || length > MaxBody) throw new InvalidDataException($"A damaged saved map (it claims {length} bytes).");
        var body = new byte[length];
        if (!BrotliDecoder.TryDecompress(file[Header..^8], body, out var read) || read != length)
            throw new InvalidDataException("A damaged or cut-off saved map (it doesn't unpack).");
        if (BinaryPrimitives.ReadUInt64LittleEndian(file[^8..]) != Checksum(file[..Header], body))
            throw new InvalidDataException("A damaged saved map (its checksum doesn't match).");

        var at = 0;
        var territory = BinaryPrimitives.ReadUInt32LittleEndian(file[6..]);
        var count = BinaryPrimitives.ReadInt32LittleEndian(Take(body, ref at, 4));
        if (count < 0 || count > MaxTiles) throw new InvalidDataException($"A saved map with {count} tiles.");
        var tiles = new List<SavedTile>(Math.Min(count, 4096));
        for (var i = 0; i < count; i++)
        {
            var x = BinaryPrimitives.ReadInt32LittleEndian(Take(body, ref at, 4));
            var z = BinaryPrimitives.ReadInt32LittleEndian(Take(body, ref at, 4));
            var fingerprint = BinaryPrimitives.ReadUInt64LittleEndian(Take(body, ref at, 8));
            tiles.Add(new SavedTile(new TileCoord(x, z), fingerprint, Bytes(body, ref at)));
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

    private static ulong Checksum(ReadOnlySpan<byte> head, ReadOnlySpan<byte> body)
    {
        var hash = Fnv.Start();
        hash.Add(head);
        hash.Add(body);
        return hash.Value;
    }
}
