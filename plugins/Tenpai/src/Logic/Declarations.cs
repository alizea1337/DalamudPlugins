namespace Tenpai.Logic;

/// <summary>A seat's riichi as the table showed it: the riichi tile's index in the river and the tiles let by since.</summary>
/// <param name="At">Index in the river (claimed slots skipped, as <see cref="Board.River"/>), -1 when unknown or claimed.</param>
/// <param name="Passed">Every other seat's discard since the riichi still in a river; null when unknown.</param>
internal readonly record struct Declared(int At, int[]? Passed)
{
    public static readonly Declared Unknown = new(-1, null);
}

/// <summary>
/// Follows the rivers frame by frame to tell where each riichi was declared. The table's badge shows the riichi, but which
/// river tile it was is not read: when the badge first shows, the riichi tile is the seat's last discard if its river was
/// the last to grow, else its next one (the badge can show before the tile lands). Every seat's slot count at that moment
/// marks where the tiles passed since begin. A riichi already shown when reading starts stays unknown.
/// </summary>
internal sealed class Declarations
{
    private readonly int[] at = [-1, -1, -1, -1];
    private readonly int[]?[] marks = new int[4][];
    private readonly bool[] shown = new bool[4];
    private int[]? counts;
    private int last = -1;

    public void Reset()
    {
        Array.Fill(at, -1);
        Array.Clear(marks);
        Array.Clear(shown);
        counts = null;
        last = -1;
    }

    /// <param name="rivers">Seat, then river slot (an empty slot is a claimed discard), then the faces read under it.</param>
    /// <param name="riichi">Whether each seat's riichi badge shows.</param>
    public Declared[] Update(int[][][] rivers, bool[] riichi)
    {
        int[] lengths = Enumerable.Range(0, 4).Select(s => s < rivers.Length ? rivers[s].Length : 0).ToArray();
        // Every river emptied at once is a new deal, even when the deal's own state was not seen. Keeps the empty rivers
        // as the start, so a riichi on the deal's first discard is still told.
        if (counts != null && counts.Sum() > 0 && lengths.Sum() == 0)
        {
            Reset();
            counts = lengths;
        }
        bool started = counts != null;
        for (int s = 0; s < 4; s++)
        {
            if (started && lengths[s] > counts![s]) last = s;
            // A river shorter than the riichi tile's place is a new deal.
            if (marks[s] != null && lengths[s] < at[s]) { marks[s] = null; at[s] = -1; }
        }
        var result = new Declared[4];
        for (int s = 0; s < 4; s++)
        {
            bool on = s < riichi.Length && riichi[s];
            if (on && started && !shown[s] && marks[s] == null)
            {
                at[s] = last == s ? lengths[s] - 1 : lengths[s];
                marks[s] = (int[])lengths.Clone();
            }
            shown[s] = on;
            result[s] = on && marks[s] is { } mark ? new(Index(rivers[s], at[s]), Passed(rivers, s, mark)) : Declared.Unknown;
        }
        counts = lengths;
        return result;
    }

    // The slot's place among the slots that still show a tile; -1 when it has not landed or was claimed.
    private static int Index(int[][] slots, int slot)
    {
        if (slot < 0 || slot >= slots.Length || slots[slot].Length == 0) return -1;
        int index = 0;
        for (int i = 0; i < slot; i++) if (slots[i].Length > 0) index++;
        return index;
    }

    private static int[] Passed(int[][][] rivers, int seat, int[] mark)
    {
        List<int> passed = [];
        for (int s = 0; s < 4 && s < rivers.Length; s++)
        {
            if (s == seat) continue;
            for (int i = mark[s]; i < rivers[s].Length; i++)
                if (rivers[s][i].Length > 0) passed.Add(rivers[s][i][0]);
        }
        return passed.ToArray();
    }
}
