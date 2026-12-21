namespace Tenpai.Logic;

internal sealed record Discard(int Index, int Distance, int Copies, int[] Improving,
    bool Furiten, bool Defensive = false, long Value = 0);

internal static class Adviser
{
    /// <summary>
    /// Ranks the slots of a hand of 14 (less three per called set) by <see cref="Evaluator"/>, one slot per tile kind
    /// (a plain copy before a red five). Visible means outside the concealed hand; the discarded tile stays visible.
    /// Without <paramref name="melds"/> the missing sets count as finished blocks that do not affect yaku.
    /// </summary>
    public static Discard[] Rank(Tile[] hand, int[] visible, int[][]? threats = null, int[]? ownRiver = null,
        int[]? bonus = null, int[]? allowed = null, Meld[]? melds = null, int seat = 0, int round = 0,
        Opponent[]? opponents = null)
    {
        if (hand.Length is < 2 or > 14 || hand.Length % 3 != 2 ||
            hand.Any(t => t.Kind is < 0 or >= 34) || visible.Any(t => t is < 0 or >= 34)) return [];
        int[] counts = Kind.Counts(hand.Select(t => t.Kind));
        int[] seen = (int[])counts.Clone();
        foreach (int kind in visible) seen[kind]++;
        if (seen.Any(n => n > 4)) return [];
        melds ??= Placeholders((14 - hand.Length) / 3, seen);
        if (melds.Length != (14 - hand.Length) / 3) return [];
        var state = new Hand(counts, melds, seen, seat, round, bonus, hand.Count(t => t.Red));

        bool Allowed(int i) => allowed == null || allowed.Contains(i);
        List<(Option Option, int Index)> moves = [];
        foreach (var option in Evaluator.Rank(state, ownRiver))
        {
            int index = -1;
            for (int i = 0; i < hand.Length; i++)
                if (hand[i].Kind == option.Kind && Allowed(i) && (index < 0 || hand[index].Red && !hand[i].Red)) index = i;
            if (index >= 0) moves.Add((option, index));
        }

        // Against a likely-ready opponent the push/fold rules decide; against a real but weaker threat each discard is
        // worth its share of the hand's chances less the chance it deals in times an average loss; an early caller
        // changes nothing. Equal offence keeps the tile safer against the table.
        opponents ??= (threats ?? []).Select(r => new Opponent(r, 0, true)).ToArray();
        var table = opponents;
        double Spread(int kind) => table.Sum(o => Defence.Danger(kind, o, seen, bonus));
        double Cost((Option Option, int Index) m) => Defence.Cost(hand[m.Index].Kind, table, seen, bonus);
        double Score((Option Option, int Index) m) => Defence.Attack(m.Option) * (m.Option.Furiten ? 0.4 : 1) - Cost(m);
        var offence = moves.OrderBy(m => m.Option.Distance).ThenBy(m => m.Option.Furiten)
            .ThenByDescending(m => m.Option.Value - (hand[m.Index].Red ? 48 : 0))
            .ThenByDescending(m => Spread(hand[m.Index].Kind)).ToList();
        var ranked = offence;
        var ready = opponents.Where(o => Defence.Ready(o) >= Defence.ThreatLevel).ToArray();
        if (ready.Length > 0 && offence.Count > 0)
        {
            int turn = Math.Max(ownRiver?.Length ?? 0, opponents.Max(o => o.River.Length));
            bool dealer = ready.Any(o => o.Dealer);
            double Risk((Option Option, int Index) m) => Defence.Risk(hand[m.Index].Kind, table, seen, bonus);
            var costliest = ready.MaxBy(o => Defence.Ready(o) * Defence.Loss(o))!;
            // Betaori: safe against everyone, then safe against the one that costs most, then the cheapest; equal
            // safety cuts the tile more dangerous against the others first and keeps hand progress last.
            IEnumerable<(Option Option, int Index)> Fold(IEnumerable<(Option Option, int Index)> list) => list
                .OrderByDescending(m => Cost(m) == 0)
                .ThenByDescending(m => ready.Length > 1 && Defence.Danger(hand[m.Index].Kind, costliest, seen, bonus) == 0)
                .ThenBy(m => Math.Round(Cost(m)))
                .ThenByDescending(m => Spread(hand[m.Index].Kind));
            var push = offence.Where(m => Defence.Push(m.Option, Risk(m), Han(hand, m.Index, state), dealer, turn)).ToList();
            if (push.Count > 0)
                ranked = [.. push.OrderBy(m => m.Option.Distance).ThenByDescending(Score), .. Fold(offence.Except(push))];
            else if (offence.Min(Risk) > Defence.SafeLevel)
                ranked = [.. offence.OrderByDescending(Score)];
            else ranked = [.. Fold(offence)];
        }
        else if (opponents.Any(o => Defence.Ready(o) >= Defence.WatchLevel)) ranked = [.. offence.OrderByDescending(Score)];
        bool defensive = ranked.Count > 0 && ranked[0].Index != offence[0].Index;
        return ranked.Select((m, i) => new Discard(m.Index, m.Option.Shanten, m.Option.Copies, m.Option.Improving,
            m.Option.Furiten, defensive && i == 0, m.Option.Value)).ToArray();
    }

    /// <summary>
    /// A rough count of the hand's han once <paramref name="cut"/> is gone: riichi for a closed hand, every bonus tile
    /// and red five kept or called, and every value-tile triplet held or called.
    /// </summary>
    private static int Han(Tile[] hand, int cut, Hand state)
    {
        int han = state.Closed ? 1 : 0;
        int[] counts = new int[34];
        for (int i = 0; i < hand.Length; i++)
        {
            if (i == cut) continue;
            counts[hand[i].Kind]++;
            if (hand[i].Red) han++;
        }
        foreach (int d in state.Dora ?? [])
            han += counts[d] + state.Melds.Sum(m => m.Tiles.Count(t => t == d));
        for (int k = 27; k < 34; k++)
            if (counts[k] >= 3 && Evaluator.Value(k, state)) han++;
        han += state.Melds.Count(m => m.Kind != MeldKind.Chi && m.Tile >= 27 && Evaluator.Value(m.Tile, state));
        return han;
    }

    // Unknown called sets: closed quads of kinds nobody can see, so they change neither counts nor yaku.
    private static Meld[] Placeholders(int count, int[] seen) =>
        Enumerable.Range(0, 34).Where(k => seen[k] == 0).Take(count).Select(k => new Meld(MeldKind.Kan, k, false)).ToArray();
}
