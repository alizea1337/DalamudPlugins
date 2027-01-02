using System;
using System.Collections.Generic;
using System.IO;

namespace Provenance.Core.Logic.Nav.Air;

/// <summary>
/// The flight map's second level: near something solid, where a column of the map is shut (or cut back) although a mount fits, the column is
/// divided into smaller ones that keep only the mount's own half width away. Air only. A stretch is kept here where it reaches further than the
/// column's own, and then whole, so that a line over a small column lies in one stretch of either level. Every stretch hangs together with
/// the map's own free space (<see cref="Home"/>); what does not is dropped before it gets here (<see cref="AirFineBuilder"/>).
/// </summary>
internal sealed class AirFine
{
    /// <summary>Small columns along one side of a column.</summary>
    public readonly int Side;
    /// <summary>Per column of the map where its small columns are (<see cref="Start"/>), or -1: it has none.</summary>
    public readonly int[] BlockOf;
    /// <summary>Per divided column where its stretches start; one more entry closes the last.</summary>
    public readonly int[] Start;
    /// <summary>Per small column (Side times Side to a divided column) where its stretches start, counted from <see cref="Start"/>.</summary>
    public readonly byte[] Offset;
    /// <summary>The heights, stored as the map's own are; a <see cref="Low"/> of 0 is open below.</summary>
    public readonly ushort[] Low, High;
    /// <summary>The floor under it is the top of water deep enough to dive into, as the map's own air over water is paired with it.</summary>
    public readonly bool[] OverDivable;
    /// <summary>Per stretch the place of the map's own free space it hangs together with, over the fewest small columns; -1: with none.</summary>
    public int[] Home = [];

    public AirFine(int side, int[] blockOf, int[] start, byte[] offset, ushort[] low, ushort[] high, bool[] overDivable)
        => (Side, BlockOf, Start, Offset, Low, High, OverDivable) = (side, blockOf, start, offset, low, high, overDivable);

    public int Count => Low.Length;
    public long Bytes => BlockOf.Length * 4L + Start.Length * 4L + Offset.Length + Low.Length * 9L;

    /// <summary>The stretches of small column <paramref name="x"/>, <paramref name="z"/> of a divided column.</summary>
    public (int First, int End) Of(int block, int x, int z)
    {
        var small = block * Side * Side + z * Side + x;
        var last = z == Side - 1 && x == Side - 1;
        return (Start[block] + Offset[small], last ? Start[block + 1] : Start[block] + Offset[small + 1]);
    }

    /// <summary>
    /// Finds every stretch its <see cref="Home"/>: outwards from the map's own free space, small column by small column, at most
    /// <paramref name="steps"/> of them.
    /// </summary>
    public void Hang(AirPlaces.Places map, int join, int steps)
    {
        if (Home.Length == 0)
        {
            Home = new int[Count];
            Each((i, x, z) =>
            {
                Span<int> columns = stackalloc int[5];
                Home[i] = Beside(map, columns[..Columns(Side, map.Width, map.Depth, x, z, columns)], Low[i], High[i], join);
            });
        }
        // Most of it borders on the map's own free space. From here on only what doesn't is looked at, so that the lists stay short.
        List<(int Stretch, int X, int Z)> line = [], next = [];
        List<int> homes = [];
        if (steps > 0)
            Each((i, x, z) =>
            {
                if (Home[i] >= 0 || Neighbour(i, x, z) is not (>= 0 and var beside)) return;
                line.Add((i, x, z));
                homes.Add(Home[beside]);
            });
        for (var k = 0; k < homes.Count; k++) Home[line[k].Stretch] = homes[k];
        for (var step = 1; step < steps && line.Count > 0; step++, (line, next) = (next, line))
        {
            next.Clear();
            foreach (var (stretch, x, z) in line)
                for (var side = 0; side < 4; side++)
                {
                    var (nx, nz) = Beyond(side, x, z);
                    var (first, end) = At(map.Width, map.Depth, nx, nz);
                    for (var i = first; i < end; i++)
                    {
                        if (Home[i] >= 0 || !AirPlaces.Overlap(Low[i], High[i], Low[stretch], High[stretch], join)) continue;
                        Home[i] = Home[stretch];
                        next.Add((i, nx, nz));
                    }
                }
        }

        void Each(Action<int, int, int> found)
        {
            for (var column = 0; column < BlockOf.Length; column++)
            {
                if (BlockOf[column] is var block && block < 0) continue;
                for (var k = 0; k < Side * Side; k++)
                {
                    var (first, end) = Of(block, k % Side, k / Side);
                    for (var i = first; i < end; i++) found(i, column % map.Width * Side + k % Side, column / map.Width * Side + k / Side);
                }
            }
        }
        int Neighbour(int stretch, int x, int z)
        {
            for (var side = 0; side < 4; side++)
            {
                var (nx, nz) = Beyond(side, x, z);
                var (first, end) = At(map.Width, map.Depth, nx, nz);
                for (var i = first; i < end; i++)
                    if (Home[i] >= 0 && AirPlaces.Overlap(Low[i], High[i], Low[stretch], High[stretch], join)) return i;
            }
            return -1;
        }
        static (int X, int Z) Beyond(int side, int x, int z) => (x + (side == 0 ? -1 : side == 1 ? 1 : 0), z + (side == 2 ? -1 : side == 3 ? 1 : 0));
    }

    /// <summary>The stretches of a small column by its number across the whole grid (none off it, or where the column isn't divided).</summary>
    public (int First, int End) At(int width, int depth, int x, int z)
    {
        if (x < 0 || z < 0 || x >= width * Side || z >= depth * Side) return (0, 0);
        var block = BlockOf[z / Side * width + x / Side];
        return block < 0 ? (0, 0) : Of(block, x % Side, z % Side);
    }

    /// <summary>
    /// The first place of the map's own free air that joins a stretch, in the columns its small column can be left into (<see cref="Columns"/>);
    /// -1 for none.
    /// </summary>
    public static int Beside(AirPlaces.Places map, ReadOnlySpan<int> columns, ushort low, ushort high, int join)
    {
        foreach (var column in columns)
            for (var i = map.First[column]; i < map.First[column + 1]; i++)
                if ((map.Flags[i] & AirPlaces.WaterBit) == 0 && AirPlaces.Overlap(map.Low[i], map.High[i], low, high, join)) return i;
        return -1;
    }

    /// <summary>The columns of the map a small column can be left into: its own, then those it borders on.</summary>
    public static int Columns(int side, int width, int depth, int x, int z, Span<int> into)
    {
        int cx = x / side, cz = z / side, column = cz * width + cx, n = 0;
        into[n++] = column;
        if (x % side == 0 && cx > 0) into[n++] = column - 1;
        if (x % side == side - 1 && cx < width - 1) into[n++] = column + 1;
        if (z % side == 0 && cz > 0) into[n++] = column - width;
        if (z % side == side - 1 && cz < depth - 1) into[n++] = column + width;
        return n;
    }

    /// <summary>The same with only the stretches that found a home; null when none did.</summary>
    public AirFine? Hung()
    {
        var count = 0;
        foreach (var home in Home)
            if (home >= 0) count++;
        if (count == 0) return null;
        if (count == Count) return this;
        var blockOf = new int[BlockOf.Length];
        List<int> start = new(Start.Length);
        List<byte> offset = new(Offset.Length);
        var low = new ushort[count];
        var high = new ushort[count];
        var overDivable = new bool[count];
        var homes = new int[count];
        var at = 0;
        for (var column = 0; column < BlockOf.Length; column++)
        {
            blockOf[column] = -1;
            if (BlockOf[column] is var block && block < 0) continue;
            var begin = at;
            for (var small = 0; small < Side * Side; small++)
            {
                offset.Add((byte)(at - begin));
                var (first, end) = Of(block, small % Side, small / Side);
                for (var i = first; i < end; i++)
                {
                    if (Home[i] < 0) continue;
                    (low[at], high[at], overDivable[at], homes[at]) = (Low[i], High[i], OverDivable[i], Home[i]);
                    at++;
                }
            }
            if (at == begin) offset.RemoveRange(offset.Count - Side * Side, Side * Side);
            else
            {
                blockOf[column] = start.Count;
                start.Add(begin);
            }
        }
        start.Add(at);
        return new AirFine(Side, blockOf, start.ToArray(), offset.ToArray(), low, high, overDivable) { Home = homes };
    }

    /// <summary>
    /// What of it lies on the part of the grid <paramref name="kept"/> covers, <paramref name="dx"/> and <paramref name="dz"/> columns in, and
    /// hangs together with what is kept there.
    /// </summary>
    public AirFine? Within(AirPlaces.Places kept, int dx, int dz, int width, int join, int steps)
    {
        var blockOf = new int[kept.Width * kept.Depth];
        for (var column = 0; column < blockOf.Length; column++) blockOf[column] = BlockOf[(column / kept.Width + dz) * width + column % kept.Width + dx];
        var cut = new AirFine(Side, blockOf, Start, Offset, Low, High, OverDivable);
        cut.Hang(kept, join, steps);
        return cut.Hung();
    }

    /// <summary>
    /// Writes it: per divided column how far on it lies, per small column how many stretches, and their heights as the difference to the
    /// stretch before. The homes are not written; they follow from the rest.
    /// </summary>
    public void Save(BinaryWriter w)
    {
        w.Write((byte)Side);
        w.Write(Start.Length - 1);
        w.Write(Count);
        int before = -1, low = 0, high = 0;
        for (var column = 0; column < BlockOf.Length; column++)
        {
            if (BlockOf[column] is var block && block < 0) continue;
            w.Write7BitEncodedInt(column - before);
            before = column;
            for (var small = 0; small < Side * Side; small++)
            {
                var (first, end) = Of(block, small % Side, small / Side);
                w.Write((byte)(end - first));
                for (var i = first; i < end; i++)
                {
                    w.Write7BitEncodedInt(Zigzag(Low[i] - low) << 1 | (OverDivable[i] ? 1 : 0));
                    w.Write7BitEncodedInt(Zigzag(High[i] - high));
                    (low, high) = (Low[i], High[i]);
                }
            }
        }

        static int Zigzag(int value) => value << 1 ^ value >> 31;
    }

    /// <summary>Reads what <see cref="Save"/> wrote for a map of <paramref name="columns"/> columns; damaged bytes throw <see cref="InvalidDataException"/>.</summary>
    public static AirFine Load(BinaryReader r, int columns)
    {
        int side = r.ReadByte(), blocks = r.ReadInt32(), count = r.ReadInt32();
        // A divided column takes at least a byte for each small one, a stretch at least two.
        var left = r.BaseStream.Length - r.BaseStream.Position;
        if (side < 1 || blocks < 0 || count < 0 || (long)blocks * side * side + count * 2L > left) throw Damaged();
        var blockOf = new int[columns];
        Array.Fill(blockOf, -1);
        var start = new int[blocks + 1];
        var offset = new byte[blocks * side * side];
        var low = new ushort[count];
        var high = new ushort[count];
        var overDivable = new bool[count];
        int column = -1, at = 0, lastLow = 0, lastHigh = 0;
        for (var block = 0; block < blocks; block++)
        {
            var on = Number();
            if (on <= 0 || on >= columns - column) throw Damaged();
            blockOf[column += on] = block;
            start[block] = at;
            for (var small = 0; small < side * side; small++)
            {
                if (at - start[block] > 255) throw Damaged();
                offset[block * side * side + small] = (byte)(at - start[block]);
                int n = r.ReadByte();
                if (n > count - at) throw Damaged();
                for (; n > 0; n--, at++)
                {
                    var bits = Number();
                    overDivable[at] = (bits & 1) != 0;
                    low[at] = (ushort)(lastLow += Back(bits >> 1));
                    high[at] = (ushort)(lastHigh += Back(Number()));
                    if (low[at] != lastLow || high[at] != lastHigh || lastLow > lastHigh) throw Damaged();
                }
            }
        }
        if (at != count) throw Damaged();
        start[blocks] = at;
        return new AirFine(side, blockOf, start, offset, low, high, overDivable);

        static InvalidDataException Damaged() => new("The flight map is damaged (its small columns).");
        static int Back(int bits) => (int)((uint)bits >> 1) ^ -(bits & 1);
        int Number()
        {
            try { return r.Read7BitEncodedInt(); }
            catch (FormatException) { throw Damaged(); }
        }
    }
}
