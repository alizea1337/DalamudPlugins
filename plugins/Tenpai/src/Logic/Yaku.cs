namespace Tenpai.Logic;

internal enum Yaku
{
    Riichi, Ippatsu, Tsumo, Pinfu, Tanyao, Iipeiko, SeatWind, RoundWind, White, Green, Red, Haitei, Houtei, Rinshan, Chankan,
    DoubleRiichi, SevenPairs, MixedSequence, MixedTriplets, Straight, Chanta, AllTriplets, ThreeConcealed, ThreeQuads,
    LittleDragons, AllTerminalsHonours, Junchan, HalfFlush, TwicePure, FullFlush,
    Orphans, FourConcealed, BigDragons, LittleWinds, BigWinds, AllHonours, AllTerminals, AllGreen, NineGates, FourQuads,
}

/// <summary>What the table adds to a win. Winds are 0..3 from East; <see cref="Dora"/> holds the bonus tiles themselves.</summary>
internal readonly record struct WinContext
{
    public int WinTile { get; init; }
    public bool Tsumo { get; init; }
    public bool Riichi { get; init; }
    public bool Ippatsu { get; init; }
    public bool LastTile { get; init; }
    public bool Rinshan { get; init; }
    public int SeatWind { get; init; }
    public int RoundWind { get; init; }
    public int Red { get; init; }
    public int[]? Dora { get; init; }
}

/// <summary>The best reading of a complete hand. Without a yaku it cannot win: bonus tiles alone never qualify.</summary>
internal sealed record Win(Yaku[] Yaku, int YakuHan, int BonusHan, bool Yakuman)
{
    public int Han => YakuHan + BonusHan;
    public bool Valid => YakuHan > 0;
}

/// <summary>Doman Mahjong pays a flat amount per han, without fu (reference table; the exact amounts are an in-game check).</summary>
internal static class Scoring
{
    private static readonly int[] Table = [0, 1000, 2000, 3900, 8000, 8000, 12000, 12000, 16000, 16000, 16000, 24000, 24000];

    public static int Points(int han, bool dealer, bool yakuman = false)
    {
        int points = yakuman || han >= 13 ? 32000 : Table[Math.Clamp(han, 0, 12)];
        return dealer ? points * 3 / 2 : points;
    }

    public static int Points(Win? win, bool dealer) => win is { Valid: true } ? Points(win.Han, dealer, win.Yakuman) : 0;
}

/// <summary>Finds the yaku of a complete hand: concealed tiles including the winning tile, plus the called sets.</summary>
internal static class Yakus
{
    private enum Wait { Open, Closed, Edge, Pair, Single }
    private readonly record struct Block(bool Run, int Tile, bool Concealed, bool Quad = false);

    public static Win? Score(ReadOnlySpan<int> concealed, IReadOnlyList<Meld> melds, WinContext ctx)
    {
        if (Shanten.Of(concealed, melds.Count) != Shanten.Complete) return null;
        bool closed = melds.All(m => !m.Open);
        int[] total = concealed.ToArray();
        foreach (var m in melds) foreach (int t in m.Tiles) total[t]++;

        (List<(Yaku, int)> Yaku, bool Yakuman)? best = null;
        if (melds.Count == 0 && Shanten.Orphans(concealed) == Shanten.Complete)
            best = ([(Yaku.Orphans, 13)], true);
        else
        {
            foreach (var (head, sets) in Decompose(concealed.ToArray()))
                foreach (var candidate in Readings(head, sets, melds, closed, total, ctx)) Keep(candidate, ref best);
            if (melds.Count == 0 && Shanten.Pairs(concealed) == Shanten.Complete) Keep(SevenPairs(total), ref best);
        }
        if (best is not { } found) return null;
        var list = found.Yaku;
        if (!found.Yakuman) Situational(list, closed, ctx);
        int bonus = found.Yakuman ? 0 : ctx.Red + (ctx.Dora ?? []).Sum(d => total[d]);
        return new(list.Select(y => y.Item1).ToArray(), found.Yakuman ? 13 : list.Sum(y => y.Item2), bonus, found.Yakuman);
    }

    private static void Keep((List<(Yaku, int)>, bool)? candidate, ref (List<(Yaku, int)> Yaku, bool Yakuman)? best)
    {
        if (candidate is not { } c) return;
        int Han((List<(Yaku, int)> y, bool k) x) => x.k ? 1000 : x.y.Sum(v => v.Item2);
        if (best is not { } b || Han(c) > Han(b)) best = c;
    }

    // Every split of a complete concealed hand into a pair and sets: at each kind the number of triplets decides the runs.
    private static List<(int Head, Block[] Sets)> Decompose(int[] c)
    {
        List<(int, Block[])> result = [];
        List<Block> sets = [];
        void Walk(int i, int head)
        {
            while (i < 34 && c[i] == 0) i++;
            if (i == 34) { result.Add((head, sets.ToArray())); return; }
            for (int triplets = c[i] / 3; triplets >= 0; triplets--)
            {
                int runs = c[i] - 3 * triplets;
                if (runs > 0 && (i >= 27 || i % 9 > 6 || c[i + 1] < runs || c[i + 2] < runs)) continue;
                int saved = c[i];
                c[i] = 0;
                if (runs > 0) { c[i + 1] -= runs; c[i + 2] -= runs; }
                for (int k = 0; k < triplets; k++) sets.Add(new(false, i, true));
                for (int k = 0; k < runs; k++) sets.Add(new(true, i, true));
                Walk(i + 1, head);
                sets.RemoveRange(sets.Count - triplets - runs, triplets + runs);
                c[i] = saved;
                if (runs > 0) { c[i + 1] += runs; c[i + 2] += runs; }
            }
        }
        for (int head = 0; head < 34; head++)
        {
            if (c[head] < 2) continue;
            c[head] -= 2;
            Walk(0, head);
            c[head] += 2;
        }
        return result;
    }

    private static IEnumerable<(List<(Yaku, int)>, bool)> Readings(int head, Block[] sets, IReadOnlyList<Meld> melds,
        bool closed, int[] total, WinContext ctx)
    {
        var blocks = sets.Concat(melds.Select(m => new Block(m.Kind == MeldKind.Chi, m.Tile, !m.Open, m.Kind == MeldKind.Kan))).ToArray();
        bool any = false;
        if (head == ctx.WinTile) { any = true; yield return Reading(blocks, head, melds.Count, closed, total, Wait.Single, ctx); }
        for (int i = 0; i < sets.Length; i++)
        {
            var s = sets[i];
            if (!s.Run && s.Tile == ctx.WinTile)
            {
                any = true;
                // A triplet finished by another player's discard does not count as concealed.
                if (!ctx.Tsumo) blocks[i] = s with { Concealed = false };
                yield return Reading(blocks, head, melds.Count, closed, total, Wait.Pair, ctx);
                blocks[i] = s;
            }
            else if (s.Run && ctx.WinTile >= s.Tile && ctx.WinTile <= s.Tile + 2)
            {
                any = true;
                int rank = s.Tile % 9;
                var wait = ctx.WinTile == s.Tile + 1 ? Wait.Closed
                    : ctx.WinTile == s.Tile ? (rank == 6 ? Wait.Edge : Wait.Open)
                    : (rank == 0 ? Wait.Edge : Wait.Open);
                yield return Reading(blocks, head, melds.Count, closed, total, wait, ctx);
            }
        }
        if (!any) yield return Reading(blocks, head, melds.Count, closed, total, Wait.Closed, ctx);
    }

    private static (List<(Yaku, int)>, bool) Reading(Block[] blocks, int head, int called, bool closed, int[] total, Wait wait, WinContext ctx)
    {
        int runs = blocks.Count(b => b.Run), quads = blocks.Count(b => b.Quad);
        int concealedTriplets = blocks.Count(b => !b.Run && b.Concealed);
        int dragons = blocks.Count(b => !b.Run && b.Tile >= 31), winds = blocks.Count(b => !b.Run && b.Tile is >= 27 and <= 30);
        bool honours = false, terminals = false, simplesOnly = true, edgesOnly = true;
        var suits = new bool[3];
        for (int t = 0; t < 34; t++)
        {
            if (total[t] == 0) continue;
            if (t >= 27) { honours = true; simplesOnly = false; continue; }
            suits[t / 9] = true;
            if (Kind.Terminal(t)) { terminals = true; simplesOnly = false; } else edgesOnly = false;
        }
        int suitCount = suits.Count(s => s);

        List<(Yaku, int)> big = [];
        if (concealedTriplets == 4) big.Add((Yaku.FourConcealed, 13));
        if (quads == 4) big.Add((Yaku.FourQuads, 13));
        if (dragons == 3) big.Add((Yaku.BigDragons, 13));
        if (winds == 4) big.Add((Yaku.BigWinds, 13));
        else if (winds == 3 && head is >= 27 and <= 30) big.Add((Yaku.LittleWinds, 13));
        if (edgesOnly && honours && !terminals) big.Add((Yaku.AllHonours, 13));
        if (edgesOnly && !honours) big.Add((Yaku.AllTerminals, 13));
        if (Enumerable.Range(0, 34).All(t => total[t] == 0 || t is 19 or 20 or 21 or 23 or 25 or 32)) big.Add((Yaku.AllGreen, 13));
        if (closed && called == 0 && suitCount == 1 && !honours && NineGates(total)) big.Add((Yaku.NineGates, 13));
        if (big.Count > 0) return (big, true);

        List<(Yaku, int)> yaku = [];
        bool valueHead = head >= 31 || head == Kind.Wind(ctx.SeatWind) || head == Kind.Wind(ctx.RoundWind);
        if (closed && runs == 4 && wait == Wait.Open && !valueHead) yaku.Add((Yaku.Pinfu, 1));
        if (simplesOnly) yaku.Add((Yaku.Tanyao, 1));
        foreach (var b in blocks.Where(b => !b.Run))
        {
            if (b.Tile == 31) yaku.Add((Yaku.White, 1));
            if (b.Tile == 32) yaku.Add((Yaku.Green, 1));
            if (b.Tile == 33) yaku.Add((Yaku.Red, 1));
            if (b.Tile == Kind.Wind(ctx.SeatWind)) yaku.Add((Yaku.SeatWind, 1));
            if (b.Tile == Kind.Wind(ctx.RoundWind)) yaku.Add((Yaku.RoundWind, 1));
        }
        if (closed)
        {
            int doubles = blocks.Where(b => b.Run).GroupBy(b => b.Tile).Sum(g => g.Count() / 2);
            if (doubles >= 2) yaku.Add((Yaku.TwicePure, 3));
            else if (doubles == 1) yaku.Add((Yaku.Iipeiko, 1));
        }
        bool HasRun(int t) => blocks.Any(b => b.Run && b.Tile == t);
        bool HasSet(int t) => blocks.Any(b => !b.Run && b.Tile == t);
        if (Enumerable.Range(0, 7).Any(r => HasRun(r) && HasRun(r + 9) && HasRun(r + 18))) yaku.Add((Yaku.MixedSequence, closed ? 2 : 1));
        if (Enumerable.Range(0, 9).Any(r => HasSet(r) && HasSet(r + 9) && HasSet(r + 18))) yaku.Add((Yaku.MixedTriplets, 2));
        if (Enumerable.Range(0, 3).Any(s => HasRun(9 * s) && HasRun(9 * s + 3) && HasRun(9 * s + 6))) yaku.Add((Yaku.Straight, closed ? 2 : 1));
        if (runs > 0 && Kind.Edge(head) && blocks.All(b => b.Run ? b.Tile % 9 is 0 or 6 : Kind.Edge(b.Tile)))
            yaku.Add(honours ? (Yaku.Chanta, closed ? 2 : 1) : (Yaku.Junchan, closed ? 3 : 2));
        if (runs == 0) yaku.Add((Yaku.AllTriplets, 2));
        if (concealedTriplets == 3) yaku.Add((Yaku.ThreeConcealed, 2));
        if (quads == 3) yaku.Add((Yaku.ThreeQuads, 2));
        if (dragons == 2 && head >= 31) yaku.Add((Yaku.LittleDragons, 2));
        if (edgesOnly && honours && terminals) yaku.Add((Yaku.AllTerminalsHonours, 2));
        if (suitCount == 1) yaku.Add(honours ? (Yaku.HalfFlush, closed ? 3 : 2) : (Yaku.FullFlush, closed ? 6 : 5));
        return (yaku, false);
    }

    private static (List<(Yaku, int)>, bool) SevenPairs(int[] total)
    {
        bool honours = false, terminals = false, simples = false;
        var suits = new bool[3];
        for (int t = 0; t < 34; t++)
        {
            if (total[t] == 0) continue;
            if (t >= 27) honours = true;
            else { suits[t / 9] = true; if (Kind.Terminal(t)) terminals = true; else simples = true; }
        }
        if (honours && !terminals && !simples) return ([(Yaku.AllHonours, 13)], true);
        List<(Yaku, int)> yaku = [(Yaku.SevenPairs, 2)];
        if (!honours && !terminals) yaku.Add((Yaku.Tanyao, 1));
        if (!simples) yaku.Add((Yaku.AllTerminalsHonours, 2));
        if (suits.Count(s => s) == 1) yaku.Add(honours ? (Yaku.HalfFlush, 3) : (Yaku.FullFlush, 6));
        return (yaku, false);
    }

    private static void Situational(List<(Yaku, int)> yaku, bool closed, WinContext ctx)
    {
        if (closed && ctx.Tsumo) yaku.Add((Yaku.Tsumo, 1));
        if (ctx.Riichi) yaku.Add((Yaku.Riichi, 1));
        if (ctx.Riichi && ctx.Ippatsu) yaku.Add((Yaku.Ippatsu, 1));
        if (ctx.LastTile) yaku.Add(ctx.Tsumo ? (Yaku.Haitei, 1) : (Yaku.Houtei, 1));
        if (ctx.Rinshan && ctx.Tsumo) yaku.Add((Yaku.Rinshan, 1));
    }

    private static bool NineGates(int[] total)
    {
        int suit = Array.FindIndex(total, n => n > 0) / 9 * 9;
        return suit < 27 && Enumerable.Range(0, 9).All(r => total[suit + r] >= (r is 0 or 8 ? 3 : 1));
    }
}
