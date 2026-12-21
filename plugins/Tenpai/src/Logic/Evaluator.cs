namespace Tenpai.Logic;

/// <summary>
/// The tiles and table facts a hand is judged by. <see cref="Seen"/> counts every visible copy, the hand's own included.
/// <see cref="Turn"/> counts the player's own discards this hand; <see cref="Threat"/> says an opponent is likely ready.
/// </summary>
internal sealed record Hand(int[] Counts, Meld[] Melds, int[] Seen, int SeatWind = 0, int RoundWind = 0, int[]? Dora = null, int Red = 0,
    int Turn = 0, bool Threat = false)
{
    public bool Closed => Melds.All(m => !m.Open);
    /// <summary>An unread seat wind (-1) is never the dealer and never a value wind.</summary>
    public bool Dealer => SeatWind == 0;
    public int Left(int kind) => Math.Max(0, 4 - Seen[kind]);
}

/// <summary>
/// A discard and what the hand keeps: distance, unseen useful copies, and its value in points or progress. At ready,
/// <see cref="Riichi"/> and <see cref="Dama"/> are the copies times points with and without a riichi declaration, and
/// <see cref="Guaranteed"/> is the fewest han any live wait pays by ron without riichi (0 when one needs riichi for a yaku).
/// </summary>
internal sealed record Option(int Kind, int Shanten, int Copies, int[] Improving, long Value, bool Furiten, bool Yakuless,
    long Riichi = 0, long Dama = 0, int Guaranteed = 0)
{
    /// <summary>A ready hand that can never win (no yaku, or no copies left) is no better than one step away.</summary>
    public int Distance => Shanten + (Shanten == 0 && (Yakuless || Copies == 0) ? 1 : 0);
}

/// <summary>
/// Ranks discards by distance, then by value. At ready the value is exact: for every winning tile, unseen copies times
/// the points the finished hand pays (a closed hand counts riichi, which Tenpai declares). Further away it is useful
/// copies plus what the kept tiles are worth: bonus tiles, red fives and value-tile pairs.
/// </summary>
internal static class Evaluator
{
    private const int CopyWeight = 16, BonusWeight = 40, PairWeight = 25;

    public static Option[] Rank(Hand hand, IReadOnlyCollection<int>? ownRiver = null)
    {
        int[] counts = (int[])hand.Counts.Clone();
        List<Option> options = [];
        for (int kind = 0; kind < 34; kind++)
        {
            if (counts[kind] == 0) continue;
            counts[kind]--;
            options.Add(Judge(hand with { Counts = counts }, kind, ownRiver));
            counts[kind]++;
        }
        return options.OrderBy(o => o.Distance).ThenByDescending(o => o.Value).ThenBy(o => o.Kind).ToArray();
    }

    /// <summary>A hand of 13 (less three per called set) waiting for its next tile; <paramref name="discarded"/> joins the furiten check.</summary>
    public static Option Judge(Hand hand, int discarded = -1, IReadOnlyCollection<int>? ownRiver = null)
    {
        int[] counts = hand.Counts;
        int shanten = Shanten.Of(counts, hand.Melds.Length);
        List<int> improving = [];
        int copies = 0;
        bool furiten = false, closed = hand.Closed;
        long riichi = 0, dama = 0;
        int guaranteed = int.MaxValue;
        bool anyYaku = false;
        for (int draw = 0; draw < 34; draw++)
        {
            if (counts[draw] >= 4) continue;
            counts[draw]++;
            bool better = Shanten.Of(counts, hand.Melds.Length) < shanten;
            if (better && shanten == 0)
            {
                furiten |= draw == discarded || ownRiver?.Contains(draw) == true;
                // Scored without riichi; a declaration adds exactly one han to the same best reading.
                var win = Yakus.Score(counts, hand.Melds, Context(hand, draw, riichi: false));
                if (win != null && (win.Valid || closed))
                {
                    anyYaku = true;
                    int left = hand.Left(draw);
                    int ron = Scoring.Points(win, hand.Dealer);
                    int declared = closed ? Scoring.Points(win.Han + 1, hand.Dealer, win.Yakuman) : ron;
                    riichi += left * (long)declared;
                    // Without a yaku a quiet closed hand wins only by its own draw (fully concealed hand, one han).
                    dama += win.Valid ? left * (long)ron : (long)(left * declared * SelfDrawShare);
                    if (left > 0) guaranteed = Math.Min(guaranteed, win.Valid ? win.Han : 0);
                }
            }
            counts[draw]--;
            if (!better || hand.Left(draw) == 0) continue;
            improving.Add(draw);
            copies += hand.Left(draw);
        }
        if (shanten != 0)
            return new(discarded, shanten, copies, improving.ToArray(), Progress(hand, copies), furiten, false);
        var ready = new Option(discarded, 0, copies, improving.ToArray(), riichi, furiten, !anyYaku, riichi, dama,
            guaranteed == int.MaxValue ? 0 : guaranteed);
        return closed && Quiet(ready, hand, Math.Max(hand.Turn, ownRiver?.Count ?? 0)) ? ready with { Value = dama } : ready;
    }

    // Share of a quiet hand's wins that come from its own draw: a hand without a yaku cannot take a discard.
    private const double SelfDrawShare = 0.3;
    // At least this many live winning tiles is a good wait; from this own turn on the hand is late.
    private const int GoodWait = 6, Late = 12;

    /// <summary>
    /// Whether a ready closed hand stays quiet (dama) instead of declaring riichi: a guaranteed haneman; a guaranteed
    /// mangan on a bad wait or late; or a cheap bad wait that needs riichi for its yaku, late, with a likely ready opponent
    /// (dama keeps the way to fold). Otherwise riichi: in Doman's table one han more often lifts the hand a whole band.
    /// </summary>
    public static bool Quiet(Option ready, Hand hand, int turn)
    {
        if (!hand.Closed || ready.Shanten != 0 || ready.Copies == 0) return false;
        bool good = ready.Copies >= GoodWait, late = turn >= Late;
        if (ready.Guaranteed >= 6) return true;
        if (ready.Guaranteed >= 4 && (!good || late)) return true;
        bool cheap = ready.Riichi <= (long)Scoring.Points(2, hand.Dealer) * ready.Copies;
        return ready.Guaranteed == 0 && cheap && !good && late && hand.Threat;
    }

    public static WinContext Context(Hand hand, int win, bool tsumo = false, bool? riichi = null) => new()
    {
        WinTile = win,
        Tsumo = tsumo,
        Riichi = riichi ?? hand.Closed,
        SeatWind = hand.SeatWind,
        RoundWind = hand.RoundWind,
        Red = hand.Red,
        Dora = hand.Dora,
    };

    private static long Progress(Hand hand, int copies)
    {
        long bonus = Bonus(hand);
        int pairs = 0;
        for (int t = 27; t < 34; t++)
            if (hand.Counts[t] >= 2 && Value(t, hand)) pairs++;
        return copies * (long)CopyWeight + bonus * BonusWeight + pairs * PairWeight;
    }

    /// <summary>Dragons, the seat wind and the round wind make a yaku as a set.</summary>
    public static bool Value(int kind, Hand hand) => kind >= 31 || kind == Kind.Wind(hand.SeatWind) || kind == Kind.Wind(hand.RoundWind);

    /// <summary>
    /// Whether an open hand still has a way to a yaku: a value set, simples only, one suit, or all triplets; at ready,
    /// a winning tile that scores. The rest of a closed hand is covered by riichi.
    /// </summary>
    public static bool HasRoute(Hand hand, int shanten)
    {
        if (hand.Closed) return true;
        if (shanten == 0) return !Judge(hand).Yakuless;
        return RouteHan(hand, shanten) > 0;
    }

    /// <summary>
    /// What an open hand that is <paramref name="option"/> away is expected to pay per win: the average over its live
    /// winning tiles at ready, else the han of its yaku in reach plus its bonus tiles. 0 without a yaku in reach.
    /// </summary>
    public static long OpenWorth(Hand hand, Option option)
    {
        if (option.Shanten == 0) return option.Copies == 0 ? 0 : option.Value / option.Copies;
        int han = RouteHan(hand, option.Shanten);
        return han == 0 ? 0 : Scoring.Points(han + Bonus(hand), hand.Dealer);
    }

    // The han of the yaku an open hand can still reach (tiles off the route within its distance): value sets, all
    // simples or one suit with honours, and all triplets.
    private static int RouteHan(Hand hand, int shanten)
    {
        var c = hand.Counts;
        int han = 0;
        foreach (var m in hand.Melds)
            if (m.Kind != MeldKind.Chi) han += ValueHan(m.Tile, hand);
        for (int t = 27; t < 34; t++)
            if (c[t] >= 3) han += ValueHan(t, hand);
        int slack = Math.Max(1, shanten);
        int shape = 0;
        if (hand.Melds.All(m => !m.Tiles.Any(Kind.Edge)) && Enumerable.Range(0, 34).Where(Kind.Edge).Sum(t => c[t]) <= slack)
            shape = 1;
        for (int suit = 0; suit < 3; suit++)
        {
            bool Off(int t) => t < 27 && t / 9 != suit;
            if (hand.Melds.All(m => !Off(m.Tile)) && Enumerable.Range(0, 27).Where(Off).Sum(t => c[t]) <= slack) shape = 2;
        }
        int blocks = Enumerable.Range(0, 34).Count(t => c[t] >= 2);
        bool triplets = hand.Melds.All(m => m.Kind != MeldKind.Chi) && blocks >= 4 - hand.Melds.Length;
        return han + shape + (triplets ? 2 : 0);
    }

    // A dragon is one han, the seat and round winds one each (two for a double wind).
    private static int ValueHan(int kind, Hand hand) =>
        (kind >= 31 ? 1 : 0) + (kind == Kind.Wind(hand.SeatWind) ? 1 : 0) + (kind == Kind.Wind(hand.RoundWind) ? 1 : 0);

    /// <summary>Bonus tiles and red fives the hand holds, its called sets included.</summary>
    public static int Bonus(Hand hand) =>
        hand.Red + (hand.Dora ?? []).Sum(d => hand.Counts[d] + hand.Melds.Sum(m => m.Tiles.Count(t => t == d)));
}
