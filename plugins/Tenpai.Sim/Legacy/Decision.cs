using Tenpai.Logic;

namespace Tenpai.Sim.Legacy;

// The policy before the engine rewrite (commit a4aa3c9c), kept only to compare in the simulator.

internal sealed record Situation(Slot[] Slots, int[] Visible, int[] OwnRiver, int[][] Threats,
    int[] Bonus, Call[] Options, bool Locked = false, int Offered = -1, int DeclaredSlot = -1, bool DragonSet = false, int Selected = -1)
{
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
        hash.Add(DragonSet);
        foreach (var option in Options) hash.Add(option);
        return ((long)hand << 32) | (uint)hash.ToHashCode();
    }
}

internal sealed record Decision(Call Action, int Option, Discard[] Moves, Reason Why = Reason.None)
{
    public static Decision Refuse(Reason why) => new(Call.Manual, -1, [], why);

    public bool Matches(Situation turn, ReadOnlySpan<Call> displayed) =>
        Option >= 0 && Option < displayed.Length && displayed[Option] == Action &&
        displayed.SequenceEqual(turn.Options);

    public static Decision Choose(Situation turn)
    {
        bool own = turn.Slots.Length % 3 == 2;
        if (turn.Slots.Length is < 1 or > 14 || turn.Slots.Length % 3 == 0 ||
            turn.Slots.Any(s => s.Tile.Kind < 0 || s.Number is < 0 or > 13) ||
            turn.Slots.DistinctBy(s => s.Number).Count() != turn.Slots.Length) return Refuse(Reason.HandCount);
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
        int win = Array.FindIndex(turn.Options, c => c is Call.Tsumo or Call.Ron);
        if (win >= 0) return new(turn.Options[win], win, []);
        var hand = turn.Slots.Select(s => s.Tile).ToArray();
        if (own && Shape.Distance(hand.Select(t => t.Kind).ToArray()) < 0) return Refuse(Reason.Complete);
        if (turn.Options.Length != 0 && !turn.Locked && turn.Threats.Length == 0 &&
            MeldChoice.Pick(turn, hand) is Call action)
            return new(action, Array.IndexOf(turn.Options, action), []);
        int[] allowed = Enumerable.Range(0, hand.Length)
            .Where(i => turn.Slots[i].Enabled && (turn.DeclaredSlot >= 0
                ? turn.Slots[i].Number == turn.DeclaredSlot : !turn.Locked || turn.Slots[i].Number == 13)).ToArray();
        var moves = Adviser.Rank(hand, turn.Visible, turn.Threats, turn.OwnRiver, turn.Bonus, allowed);
        int riichi = Array.IndexOf(turn.Options, Call.Riichi);
        if (!turn.Locked && riichi >= 0 && moves.FirstOrDefault() is { Distance: 0, Copies: > 0, Furiten: false })
            return new(Call.Riichi, riichi, moves);
        if (turn.Options.Length > 0)
        {
            int pass = Array.IndexOf(turn.Options, Call.Pass);
            return pass < 0 ? Refuse(Reason.OddOptions) : new(Call.Pass, pass, moves);
        }
        return moves.Length == 0 ? Refuse(Reason.NoMove) : new(Call.Discard, -1, moves);
    }
}
