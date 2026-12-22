namespace Tenpai.Logic;

internal enum Call { Unknown, Manual, Discard, Riichi, Pon, Chi, Kan, Tsumo, Ron, Pass, Abort, Next }
internal readonly record struct Slot(int Number, int Icon, bool Enabled = true)
{
    public Tile Tile => Tile.Decode(Icon);
}
/// <param name="NoWin">The hand is complete and no win is coming for it (<see cref="Placement.NoWin"/>): it is discarded from.</param>
internal sealed record Situation(Slot[] Slots, int[] Visible, int[] OwnRiver, int[][] Threats,
    int[] Bonus, Call[] Options, bool Locked = false, int Offered = -1, int DeclaredSlot = -1, int[]? Raised = null,
    Meld[]? Melds = null, int SeatWind = 0, int RoundWind = 0, Opponent[]? Opponents = null, Standing? Standing = null, int Turn = -1, bool NoWin = false)
{
    public Meld[] Sets => Melds ?? [];

    /// <summary>The player's own discards this hand: <see cref="Turn"/> when the table gives it, else the own river's length.</summary>
    public int Turns => Turn >= 0 ? Turn : OwnRiver.Length;

    /// <summary>An opponent who has declared riichi or is likely ready from their calls and turn.</summary>
    public bool Threatened => Threats.Length > 0 || (Opponents ?? []).Any(o => Defence.Ready(o) >= ReadyThreat);

    private const double ReadyThreat = 0.3;

    /// <summary>The concealed tiles with what the table shows. Bonus holds the bonus tiles themselves, after <see cref="ResolveDora"/>.</summary>
    public Hand Hand()
    {
        int[] counts = Kind.Counts(Slots.Select(s => s.Tile.Kind));
        int[] seen = (int[])counts.Clone();
        foreach (int kind in Visible) seen[kind] = Math.Min(4, seen[kind] + 1);
        return new(counts, Sets, seen, SeatWind, RoundWind, Bonus, Slots.Count(s => s.Tile.Red), Turns, Threatened);
    }

    public Situation ResolveDora(int mode) => this with
    {
        Visible = mode == 2 ? [.. Visible, .. Bonus] : Visible,
        Bonus = Tile.Bonus(Bonus, mode)
    };

    // Prompt age, highlights and temporary locks must not grant a second action.
    public long ActionKey()
    {
        var hash = new HashCode();
        foreach (var slot in Slots) { hash.Add(slot.Number); hash.Add(slot.Icon); }
        int hand = hash.ToHashCode();
        foreach (int kind in Visible) hash.Add(kind);
        hash.Add(Options.Length > 0);
        return ((long)hand << 32) | (uint)hash.ToHashCode();
    }

    /// <summary>
    /// A hash of what the table shows that stays the same across runs (<see cref="HashCode"/> does not), so the
    /// look-ahead deals the same hidden tiles for the same table.
    /// </summary>
    public ulong Seed()
    {
        ulong h = 14695981039346656037;
        void Add(long value) { h ^= (ulong)value; h *= 1099511628211; }
        void All(int[] tiles) { Add(tiles.Length); foreach (int t in tiles) Add(t); }
        foreach (var slot in Slots) { Add(slot.Number); Add(slot.Icon); Add(slot.Enabled ? 1 : 0); }
        All(Visible);
        All(OwnRiver);
        All(Bonus);
        foreach (var river in Threats) All(river);
        Add(Offered);
        Add(Locked ? 1 : 0);
        Add(DeclaredSlot);
        foreach (var meld in Sets) { Add((int)meld.Kind); Add(meld.Tile); Add(meld.Open ? 1 : 0); }
        Add(SeatWind);
        Add(RoundWind);
        foreach (var other in Opponents ?? [])
        {
            All(other.River); Add(other.Sets); Add(other.Riichi ? 1 : 0);
            Add(other.Dealer ? 1 : 0); Add(other.RiichiAt); Add(other.Dora); Add(other.ValueSets);
            if (other.Passed is { } passed) All(passed); else Add(-1);
        }
        foreach (var option in Options) Add((int)option);
        Add(Turn);
        if (Standing is { } standing)
        {
            All(standing.Scores); Add(standing.Dealer); Add(standing.Hand ?? -1);
            Add(standing.EastOnly is { } east ? east ? 1 : 0 : -1); Add(standing.Honba); Add(standing.Sticks ?? -1);
        }
        else Add(-2);
        return h;
    }

    public long Key()
    {
        var hash = new HashCode();
        foreach (var slot in Slots) hash.Add(slot);
        int hand = hash.ToHashCode();
        void Add(int[] tiles)
        {
            hash.Add(tiles.Length);
            foreach (int kind in tiles) hash.Add(kind);
        }
        Add(Visible);
        Add(OwnRiver);
        Add(Bonus);
        foreach (var river in Threats) Add(river);
        hash.Add(Offered);
        hash.Add(Locked);
        hash.Add(DeclaredSlot);
        foreach (var meld in Sets) hash.Add(meld);
        hash.Add(SeatWind);
        hash.Add(RoundWind);
        foreach (var other in Opponents ?? [])
        {
            Add(other.River);
            hash.Add(other.Sets);
            hash.Add(other.Riichi);
            hash.Add(other.Dealer);
            hash.Add(other.RiichiAt);
            hash.Add(other.Dora);
            hash.Add(other.ValueSets);
            if (other.Passed is { } passed) Add(passed); else hash.Add(-1);
        }
        foreach (var option in Options) hash.Add(option);
        hash.Add(Turn);
        hash.Add(NoWin);
        // Records holding arrays hash the array's reference: every value is added on its own.
        if (Standing is { } standing)
        {
            Add(standing.Scores);
            hash.Add(standing.Dealer);
            hash.Add(standing.Hand);
            hash.Add(standing.EastOnly);
            hash.Add(standing.Honba);
            hash.Add(standing.Sticks);
        }
        else hash.Add(-2);
        return ((long)hand << 32) | (uint)hash.ToHashCode();
    }
}

internal sealed record Decision(Call Action, int Option, Discard[] Moves, Reason Why = Reason.None, int Low = -1)
{
    /// <summary>The calls worth more than a pass on another player's tile (<see cref="Calls.Choices"/>), for the log; null when none were asked about.</summary>
    public List<(CallPlan Plan, int Distance, long Value)>? Weighed { get; init; }

    public static Decision Refuse(Reason why) => new(Call.Manual, -1, [], why);

    public bool Matches(Situation turn, ReadOnlySpan<Call> displayed) =>
        Option >= 0 && Option < displayed.Length && displayed[Option] == Action &&
        displayed.SequenceEqual(turn.Options);

    public static Decision Choose(Situation turn)
    {
        bool own = turn.Slots.Length % 3 == 2;
        if (turn.Slots.Length is < 1 or > 14 || turn.Slots.Length % 3 == 0 ||
            turn.Slots.Any(s => s.Tile.Kind < 0 || s.Number is < 0 or > 13) ||
            turn.Slots.DistinctBy(s => s.Number).Count() != turn.Slots.Length ||
            turn.Melds != null && turn.Melds.Length != (14 - turn.Slots.Length) / 3) return Refuse(Reason.HandCount);
        if (turn.Slots.Select(s => s.Tile.Kind).Concat(turn.Visible).GroupBy(t => t).Any(g => g.Count() > 4))
            return Refuse(Reason.HandCopies);
        if (turn.Options.Contains(Call.Unknown)) return Refuse(Reason.UnknownOption);
        if (turn.Options.Distinct().Count() != turn.Options.Length ||
            turn.Options.Any(c => c switch
            {
                Call.Riichi or Call.Tsumo or Call.Abort => !own,
                Call.Pon or Call.Chi or Call.Ron => own,
                Call.Pass or Call.Kan => false,
                _ => true
            })) return Refuse(Reason.OddOptions);
        int Index(Call call) => Array.IndexOf(turn.Options, call);
        int pass = Index(Call.Pass);
        Decision Pass(Discard[] moves) => pass < 0 ? Refuse(Reason.OddOptions) : new(Call.Pass, pass, moves);

        var tiles = turn.Slots.Select(s => s.Tile).ToArray();
        var hand = turn.Melds == null && turn.Slots.Length < 13 ? null : turn.Hand();
        // The game offers a win only when it is valid. A self-drawn win is always taken; a ron only while
        // the player's own river holds none of the waits (furiten).
        if (Index(Call.Tsumo) is var tsumo and >= 0) return new(Call.Tsumo, tsumo, []);
        if (Index(Call.Ron) is var ron and >= 0 && (hand == null || !Calls.Furiten(hand, turn.OwnRiver))) return new(Call.Ron, ron, []);
        if (own && !turn.NoWin && Shanten.OfTiles(tiles.Select(t => t.Kind).ToArray()) < 0) return Refuse(Reason.Complete);
        // Nine terminals: take the redeal unless thirteen orphans is within two tiles.
        if (Index(Call.Abort) is var abort and >= 0)
            return hand != null && Shanten.Orphans(hand.Counts) <= 2 && pass >= 0 ? Pass([]) : new(Call.Abort, abort, []);

        if (!own)
        {
            if (turn.Options.Length == 0 || hand == null) return Refuse(Reason.OddOptions);
            if (turn.Locked) return Pass([]);
            var weighed = Calls.Choices(hand, turn.Offered, turn.Options, turn.Threats.Length > 0);
            var call = Calls.Best(weighed);
            return (call.Action == Call.Pass ? Pass([]) : new(call.Action, Index(call.Action), [], Low: call.Low)) with { Weighed = weighed };
        }

        int[] allowed = Enumerable.Range(0, tiles.Length)
            .Where(i => turn.Slots[i].Enabled && (turn.DeclaredSlot >= 0
                ? turn.Slots[i].Number == turn.DeclaredSlot : !turn.Locked || turn.Slots[i].Number == 13)).ToArray();
        var moves = Adviser.Rank(tiles, turn.Visible, turn.Threats, turn.OwnRiver, turn.Bonus, allowed,
            turn.Melds, turn.SeatWind, turn.RoundWind, turn.Opponents);
        if (Index(Call.Kan) is var kan and >= 0 && hand != null)
        {
            var best = Evaluator.Rank(hand, turn.OwnRiver).FirstOrDefault();
            int drawn = turn.Slots.FirstOrDefault(s => s.Number == 13, new Slot(-1, 0)).Tile.Kind;
            if (best != null && Calls.OwnQuad(hand, best, turn.Locked, drawn, turn.Threats) >= 0) return new(Call.Kan, kan, moves);
        }
        int riichi = Index(Call.Riichi);
        if (!turn.Locked && riichi >= 0 && moves.FirstOrDefault() is { Distance: 0, Copies: > 0, Furiten: false } lead &&
            !(hand != null && Quiet(hand, tiles[lead.Index].Kind, turn.OwnRiver)))
            return new(Call.Riichi, riichi, moves);
        if (turn.Options.Length > 0) return Pass(moves);
        return moves.Length == 0 ? Refuse(Reason.NoMove) : new(Call.Discard, -1, moves);
    }

    // The riichi rules judged on the hand after the chosen discard, with the turn and the threats the table shows.
    private static bool Quiet(Hand hand, int discard, int[] ownRiver)
    {
        int[] counts = (int[])hand.Counts.Clone();
        counts[discard]--;
        var after = hand with { Counts = counts };
        return Evaluator.Quiet(Evaluator.Judge(after, discard, ownRiver), after, hand.Turn);
    }
}
