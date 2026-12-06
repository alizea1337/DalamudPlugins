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
    /// The tile ready for saving (without its search tree where that comes back the same, see
    /// <see cref="GroundTile.ToBytes"/>), or null with the reason when it is not to be saved: a tile with a
    /// <see cref="GroundTile.Problem"/> is built again next time, never saved, and a tile that fails to turn into bytes is
    /// left out the same way.
    /// </summary>
    public static SavedTile? Pack(GroundTile tile, GroundSettings settings, out string? why)
    {
        why = null;
        if (tile.Problem != null)
        {
            why = $"tile {tile.Coord} has a problem ({tile.Problem})";
            return null;
        }
        try
        {
            return new SavedTile(tile.Coord, tile.Fingerprint, tile.ToBytes(settings));
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or ArgumentException)
        {
            why = $"tile {tile.Coord} couldn't be turned into bytes: {e.GetType().Name}";
            return null;
        }
    }

    /// <summary>Every tile that can be saved; the others are counted in <paramref name="skipped"/> and left out.</summary>
    public static List<SavedTile> PackAll(IEnumerable<GroundTile> tiles, GroundSettings settings, out int skipped)
    {
        var packed = new List<SavedTile>();
        skipped = 0;
        foreach (var tile in tiles)
        {
            if (Pack(tile, settings, out _) is { } saved) packed.Add(saved);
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
/// "PNM3" (4 bytes), format (2), territory (4), length of the body unpacked (4)
/// then one Brotli stream (what tiles share is packed once) holding:
///   the body: the tile builder's version (4, from format 5: <see cref="TileFingerprint.BuilderVersion"/>);
///             number of tiles (4); per tile: X (4), Z (4), fingerprint (8), length (4), the tile's bytes;
///             flight map present (1); if so: fingerprint (8), length (4), the map's bytes
///   checksum (8): FNV-1a of the header and the body
/// the trailer: checksum of the packed part (8; format 3 used its length), "PNM3" again (4)
/// </code>
/// It is written and read as a stream: no copy of the whole map is made on the way, and nothing is allocated for a
/// piece before its length is checked against what is left. A file whose checksum doesn't match, that is cut off or
/// that runs on past its stated length is turned away whole (<see cref="InvalidDataException"/>): the zone is then
/// built again. Each tile's bytes also carry the tile's own length and checksum (<see cref="GroundTile.ToBytes"/>).
/// </summary>
public sealed class ZoneArchive
{
    private const uint Magic = 0x334D_4E50; // "PNM3"
    private const ushort Format = 5;
    private const int Header = 4 + 2 + 4 + 4;
    private const int Trailer = 8 + 4;
    /// <summary>More tiles than the ground map can hold is a damaged count.</summary>
    private const int MaxTiles = 1 << 16;
    /// <summary>No saved map unpacks to more than this.</summary>
    private const long MaxBody = 512L << 20;
    /// <summary>No one piece (a tile, the flight map) is bigger than this.</summary>
    private const int MaxPiece = 128 << 20;
    /// <summary>How many times its packed size a body may claim to be (real maps: two and a half to four).</summary>
    private const long Expansion = 32;
    /// <summary>
    /// Brotli's quality (0 to 11). Measured on the bench (navlab mapsession) with the Dravanian Forelands' whole map: 5 packs
    /// it to 10.1 MB in about a second on the coordinating thread (which saves at most once a minute); 7 gives 9.95 MB in
    /// 2.4 s, 9 gives 9.86 MB in 7.5 s. Packing each tile on its own instead lost what tiles share: 12.4 MB.
    /// </summary>
    private const int Quality = 5;

    /// <param name="builder">The tile builder's version the tiles were built by (null: not known, a file of an older format).</param>
    public ZoneArchive(uint territory, IEnumerable<SavedTile> tiles, SavedFlight? flight, int? builder = TileFingerprint.BuilderVersion)
    {
        Territory = territory;
        Builder = builder;
        var all = new SortedDictionary<TileCoord, SavedTile>(Comparer<TileCoord>.Create((a, b) => a.Z != b.Z ? a.Z.CompareTo(b.Z) : a.X.CompareTo(b.X)));
        foreach (var tile in tiles) all[tile.Coord] = tile;
        Tiles = all;
        Flight = flight;
    }

    public uint Territory { get; }

    /// <summary>
    /// The tile builder's version the tiles were built by (null: a file of an older format, which didn't say). A visit checks each tile
    /// by its fingerprint; a map read without the zone's layout (another zone's, for the teleport choice) can only check this.
    /// </summary>
    public int? Builder { get; }

    /// <summary>In a fixed order (Z, then X), so the same map gives the same bytes.</summary>
    public IReadOnlyDictionary<TileCoord, SavedTile> Tiles { get; }

    public SavedFlight? Flight { get; }

    private long BodyLength()
    {
        long length = 4 + 4;
        foreach (var tile in Tiles.Values) length += 4 + 4 + 8 + 4 + tile.Bytes.Length;
        length += 1;
        if (Flight != null) length += 8 + 4 + Flight.Bytes.Length;
        return length;
    }

    /// <summary>Writes the map into <paramref name="output"/> (a file being written), packing as it goes.</summary>
    public void Write(Stream output)
    {
        var length = BodyLength();
        if (length > MaxBody) throw new InvalidOperationException("A zone's map too large to save.");
        Span<byte> head = stackalloc byte[Header];
        BinaryPrimitives.WriteUInt32LittleEndian(head, Magic);
        BinaryPrimitives.WriteUInt16LittleEndian(head[4..], Format);
        BinaryPrimitives.WriteUInt32LittleEndian(head[6..], Territory);
        BinaryPrimitives.WriteInt32LittleEndian(head[10..], (int)length);
        output.Write(head);
        var start = Fnv.Start();
        start.Add(head);
        var packed = new Hashing(output, Fnv.Start());
        using (var brotli = new BrotliStream(packed, new BrotliCompressionOptions { Quality = Quality }, leaveOpen: true))
        using (var hashed = new Hashing(brotli, start))
        using (var w = new BinaryWriter(hashed, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            w.Write(Builder ?? 0);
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
            w.Flush();
            Span<byte> sum = stackalloc byte[8];
            BinaryPrimitives.WriteUInt64LittleEndian(sum, hashed.Value);
            brotli.Write(sum);
        }
        // A changed padding bit can still decode to the same body. Cover the compressed bytes as written too.
        Span<byte> tail = stackalloc byte[Trailer];
        BinaryPrimitives.WriteUInt64LittleEndian(tail, packed.Value);
        BinaryPrimitives.WriteUInt32LittleEndian(tail[8..], Magic);
        output.Write(tail);
    }

    /// <summary>The map as the bytes of a whole file (for tests and small maps).</summary>
    public byte[] ToBytes()
    {
        using var stream = new MemoryStream();
        Write(stream);
        return stream.ToArray();
    }

    /// <exception cref="InvalidDataException">Not a saved map of this format, cut off, or damaged.</exception>
    public static ZoneArchive FromBytes(ReadOnlySpan<byte> file)
    {
        using var stream = new MemoryStream(file.ToArray(), writable: false);
        return Read(stream);
    }

    /// <summary>Reads a map written by <see cref="Write"/> from <paramref name="input"/> (a file being read).</summary>
    /// <exception cref="InvalidDataException">Not a saved map of this format, cut off, or damaged.</exception>
    public static ZoneArchive Read(Stream input)
    {
        if (!input.CanSeek)
        {
            var copy = new MemoryStream();
            input.CopyTo(copy);
            copy.Position = 0;
            input = copy;
        }
        if (input.Length < Header + Trailer) throw new InvalidDataException("A saved map too short to be one.");
        var begin = input.Position;
        Span<byte> tail = stackalloc byte[Trailer];
        input.Position = input.Length - Trailer;
        input.ReadExactly(tail);
        input.Position = begin;
        var packedLength = input.Length - begin - Header - Trailer;
        if (packedLength <= 0 || BinaryPrimitives.ReadUInt32LittleEndian(tail[8..]) != Magic)
            throw new InvalidDataException("A cut-off or damaged saved map (its end doesn't match).");
        Span<byte> head = stackalloc byte[Header];
        if (input.ReadAtLeast(head, Header, throwOnEndOfStream: false) != Header) throw new InvalidDataException("A saved map too short to be one.");
        if (BinaryPrimitives.ReadUInt32LittleEndian(head) != Magic) throw new InvalidDataException("Not a saved map of this format.");
        var format = BinaryPrimitives.ReadUInt16LittleEndian(head[4..]);
        if (format is not (3 or 4 or Format)) throw new InvalidDataException("A saved map in another format.");
        if (format == 3 && BinaryPrimitives.ReadInt64LittleEndian(tail) != packedLength)
            throw new InvalidDataException("A cut-off or damaged saved map (its packed length doesn't match).");
        var territory = BinaryPrimitives.ReadUInt32LittleEndian(head[6..]);
        long length = BinaryPrimitives.ReadInt32LittleEndian(head[10..]);
        if (length < 5 || length > MaxBody) throw new InvalidDataException($"A damaged saved map (it claims {length} bytes).");
        // Detour's tiles pack to about a third; a body claimed many times larger than the file is a damaged length,
        // turned away before anything is allocated for it.
        if (input.CanSeek && length > Math.Max(1L << 20, (input.Length - Header) * Expansion))
            throw new InvalidDataException($"A damaged saved map (it claims {length} bytes from a file of {input.Length}).");
        var start = Fnv.Start();
        start.Add(head);
        try
        {
            var window = new Window(input, packedLength);
            var packed = new Hashing(window, Fnv.Start());
            using var brotli = new BrotliStream(format == 3 ? window : packed, CompressionMode.Decompress);
            var left = length;
            var hashed = new Hashing(brotli, start);
            byte[] Take(int count)
            {
                if (count < 0 || count > left || count > MaxPiece) throw new InvalidDataException("A damaged saved map (a piece longer than what is left).");
                var bytes = new byte[count];
                hashed.ReadExactly(bytes);
                left -= count;
                return bytes;
            }
            int Int() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));
            ulong Long() => BinaryPrimitives.ReadUInt64LittleEndian(Take(8));

            int? builder = format >= 5 ? Int() : null;
            var count = Int();
            if (count < 0 || count > MaxTiles || count * 20L > left) throw new InvalidDataException($"A saved map with {count} tiles.");
            var tiles = new List<SavedTile>(Math.Min(count, 4096));
            for (var i = 0; i < count; i++)
            {
                var x = Int();
                var z = Int();
                var fingerprint = Long();
                tiles.Add(new SavedTile(new TileCoord(x, z), fingerprint, Take(Int())));
            }
            SavedFlight? flight = null;
            var hasFlight = Take(1)[0];
            if (hasFlight > 1) throw new InvalidDataException("A damaged saved map (the flight map's mark).");
            if (hasFlight == 1)
            {
                var fingerprint = Long();
                flight = new SavedFlight(fingerprint, Take(Int()));
            }
            if (left != 0) throw new InvalidDataException("A damaged saved map (its length doesn't match what it holds).");
            Span<byte> sum = stackalloc byte[8];
            brotli.ReadExactly(sum);
            if (BinaryPrimitives.ReadUInt64LittleEndian(sum) != hashed.Value) throw new InvalidDataException("A damaged saved map (its checksum doesn't match).");
            Span<byte> more = stackalloc byte[1];
            if (brotli.Read(more) != 0) throw new InvalidDataException("A damaged saved map (bytes after its end).");
            if (format >= 4 && (input.Position != input.Length - Trailer || packed.Value != BinaryPrimitives.ReadUInt64LittleEndian(tail)))
                throw new InvalidDataException("A damaged saved map (its packed checksum doesn't match).");
            return new ZoneArchive(territory, tiles, flight, builder is > 0 ? builder : null);
        }
        catch (Exception e) when (e is EndOfStreamException or IOException or InvalidOperationException)
        {
            throw new InvalidDataException("A cut-off or damaged saved map: " + e.GetType().Name, e);
        }
    }

    /// <summary>Reads at most <paramref name="length"/> bytes of another stream from where it stands (the packed part, not the trailer). Leaves it open.</summary>
    private sealed class Window(Stream inner, long length) : Stream
    {
        private long left = length;

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (left <= 0) return 0;
            var read = inner.Read(buffer[..(int)Math.Min(buffer.Length, left)]);
            left -= read;
            return read;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>Passes bytes through to or from another stream, carrying an FNV-1a hash on over them.</summary>
    private sealed class Hashing(Stream inner, Fnv start) : Stream
    {
        private Fnv hash = start;

        /// <summary>The hash of what it started from and every byte that went through since.</summary>
        public ulong Value => hash.Value;

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            hash.Add(buffer);
            inner.Write(buffer);
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var read = inner.Read(buffer);
            hash.Add(buffer[..read]);
            return read;
        }

        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
