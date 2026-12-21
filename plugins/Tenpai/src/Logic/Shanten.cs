namespace Tenpai.Logic;

/// <summary>Tile kinds 0..33: characters 0..8, circles 9..17, bamboo 18..26, then E S W N, white, green, red.</summary>
internal static class Kind
{
    public static bool Honour(int k) => k >= 27;
    public static int Rank(int k) => k < 27 ? k % 9 + 1 : 0;
    public static bool Terminal(int k) => k < 27 && k % 9 is 0 or 8;
    public static bool Edge(int k) => k >= 27 || k % 9 is 0 or 8;
    public static bool Dragon(int k) => k >= 31;
    /// <summary>The tile of a wind 0..3 from East; -1 (matches no tile) when the wind is unknown.</summary>
    public static int Wind(int wind) => wind is >= 0 and <= 3 ? 27 + wind : -1;

    /// <summary>The bonus tile an indicator names: the next in its suit, wind or dragon cycle.</summary>
    public static int After(int k) => k < 27 ? k / 9 * 9 + (k % 9 + 1) % 9 : k < 31 ? 27 + (k - 26) % 4 : 31 + (k - 30) % 3;

    public static int[] Counts(IEnumerable<int> tiles)
    {
        int[] counts = new int[34];
        foreach (int t in tiles) counts[t]++;
        return counts;
    }
}

/// <summary>
/// Exact distance from a ready hand: -1 complete, 0 ready, n tiles of progress away. The minimum of the standard
/// form (four sets and a pair), seven pairs and thirteen orphans; the last two only for a hand without calls.
/// </summary>
internal static class Shanten
{
    public const int Complete = -1;

    public static int Of(ReadOnlySpan<int> counts, int melds = 0)
    {
        int best = Standard(counts, melds);
        if (melds == 0) best = Math.Min(best, Math.Min(Pairs(counts), Orphans(counts)));
        return best;
    }

    public static int OfTiles(int[] tiles) => Of(Kind.Counts(tiles), (14 - tiles.Length) / 3);

    public static int Standard(ReadOnlySpan<int> counts, int melds)
    {
        Span<int> work = stackalloc int[34];
        counts.CopyTo(work);
        int best = 8;
        Split(work, 0, melds, 0, false, ref best);
        for (int t = 0; t < 34; t++)
        {
            if (work[t] < 2) continue;
            work[t] -= 2;
            Split(work, 0, melds, 0, true, ref best);
            work[t] += 2;
        }
        return best;
    }

    public static int Pairs(ReadOnlySpan<int> counts)
    {
        int pairs = 0, kinds = 0;
        foreach (int n in counts)
        {
            if (n >= 1) kinds++;
            if (n >= 2) pairs++;
        }
        return 6 - pairs + Math.Max(0, 7 - kinds);
    }

    public static int Orphans(ReadOnlySpan<int> counts)
    {
        int kinds = 0;
        bool pair = false;
        for (int t = 0; t < 34; t++)
        {
            if (!Kind.Edge(t) || counts[t] == 0) continue;
            kinds++;
            pair |= counts[t] >= 2;
        }
        return 13 - kinds - (pair ? 1 : 0);
    }

    // Always consume the lowest remaining tile: as a set, a partial set, or leave it alone.
    private static void Split(Span<int> c, int i, int sets, int partials, bool pair, ref int best)
    {
        while (i < 34 && c[i] == 0) i++;
        if (i == 34)
        {
            int useful = Math.Min(partials, Math.Max(0, 4 - sets));
            best = Math.Min(best, 8 - 2 * sets - useful - (pair ? 1 : 0));
            return;
        }
        bool suited = i < 27;
        int rank = i % 9;
        if (c[i] >= 3) { c[i] -= 3; Split(c, i, sets + 1, partials, pair, ref best); c[i] += 3; }
        if (suited && rank <= 6 && c[i + 1] > 0 && c[i + 2] > 0)
        {
            c[i]--; c[i + 1]--; c[i + 2]--;
            Split(c, i, sets + 1, partials, pair, ref best);
            c[i]++; c[i + 1]++; c[i + 2]++;
        }
        if (sets + partials < 4)
        {
            if (c[i] >= 2) { c[i] -= 2; Split(c, i, sets, partials + 1, pair, ref best); c[i] += 2; }
            if (suited && rank <= 7 && c[i + 1] > 0)
            {
                c[i]--; c[i + 1]--;
                Split(c, i, sets, partials + 1, pair, ref best);
                c[i]++; c[i + 1]++;
            }
            if (suited && rank <= 6 && c[i + 2] > 0)
            {
                c[i]--; c[i + 2]--;
                Split(c, i, sets, partials + 1, pair, ref best);
                c[i]++; c[i + 2]++;
            }
        }
        int saved = c[i];
        c[i] = 0;
        Split(c, i + 1, sets, partials, pair, ref best);
        c[i] = saved;
    }
}

internal enum MeldKind { Chi, Pon, Kan }

/// <summary>A called set. <paramref name="Tile"/> is the lowest tile; a concealed quad keeps the hand closed.</summary>
internal readonly record struct Meld(MeldKind Kind, int Tile, bool Open = true)
{
    public IEnumerable<int> Tiles => Kind switch
    {
        MeldKind.Chi => [Tile, Tile + 1, Tile + 2],
        MeldKind.Pon => [Tile, Tile, Tile],
        _ => [Tile, Tile, Tile, Tile],
    };

    /// <summary>Three or four of a kind, a run in one suit, or a concealed quad drawn with only two faces.</summary>
    public static Meld? Classify(int[] tiles)
    {
        var t = tiles.Order().ToArray();
        if (t.Length == 0 || t[0] is < 0 or >= 34) return null;
        if (t.All(x => x == t[0]))
            return t.Length switch { 2 => new(MeldKind.Kan, t[0], false), 3 => new(MeldKind.Pon, t[0]), 4 => new(MeldKind.Kan, t[0]), _ => null };
        return t.Length == 3 && t[0] < 27 && t[0] / 9 == t[2] / 9 && t[1] == t[0] + 1 && t[2] == t[0] + 2
            ? new(MeldKind.Chi, t[0]) : null;
    }
}
