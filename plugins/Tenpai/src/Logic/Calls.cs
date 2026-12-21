namespace Tenpai.Logic;

/// <summary>A call and, for chi, the lowest tile of the chosen sequence.</summary>
internal readonly record struct CallPlan(Call Action, int Low = -1, long Value = 0);

/// <summary>
/// Decides calls by calculation. A call is taken only when it brings the hand closer (or, at the same distance, makes
/// it worth more) and the open hand keeps a way to a yaku; never into a declared riichi, and a cheap open hand never
/// into a likely ready opponent.
/// </summary>
internal static class Calls
{
    /// <summary>The tiles that finish a hand of 13 (less three per called set).</summary>
    public static int[] Waits(Hand hand)
    {
        var counts = hand.Counts;
        if (Shanten.Of(counts, hand.Melds.Length) != 0) return [];
        List<int> waits = [];
        for (int t = 0; t < 34; t++)
        {
            if (counts[t] >= 4) continue;
            counts[t]++;
            if (Shanten.Of(counts, hand.Melds.Length) == Shanten.Complete) waits.Add(t);
            counts[t]--;
        }
        return waits.ToArray();
    }

    private static bool HasValueSet(Hand hand) =>
        Enumerable.Range(27, 7).Any(t => hand.Counts[t] >= 3 && Evaluator.Value(t, hand));

    private static int Bonus(Hand hand) => hand.Red + (hand.Dora ?? []).Sum(d => hand.Counts[d]);

    /// <summary>A ron is dead while the player's own river holds any tile the hand waits on.</summary>
    public static bool Furiten(Hand hand, IEnumerable<int> ownRiver) => Waits(hand).Intersect(ownRiver).Any();

    /// <summary>Answer another player's discard with pon, chi or kan, or pass. <paramref name="hand"/> holds 13 less three per set.</summary>
    public static CallPlan Respond(Hand hand, int offered, Call[] options, bool threatened)
    {
        var taken = Choices(hand, offered, options, threatened);
        // Earlier candidates win ties: a kan has to be strictly better than the pon.
        return taken.Count == 0 ? new(Call.Pass) : taken.Aggregate((a, b) =>
            b.Distance < a.Distance || b.Distance == a.Distance && b.Value > a.Value ? b : a).Plan;
    }

    /// <summary>Every call worth taking over a pass, in the order pon, chi (lowest sequence first), kan.</summary>
    public static List<(CallPlan Plan, int Distance, long Value)> Choices(Hand hand, int offered, Call[] options, bool threatened)
    {
        List<(CallPlan Plan, int Distance, long Value)> taken = [];
        // An unknown tile cannot be judged, and opening up into a declared riichi gives away safety.
        if (offered is < 0 or >= 34 || threatened) return taken;
        var before = Evaluator.Judge(hand);
        void Consider(Call call, int low, Meld meld, int[] used)
        {
            int[] counts = (int[])hand.Counts.Clone();
            foreach (int t in used) counts[t]--;
            var after = hand with { Counts = counts, Melds = [.. hand.Melds, meld] };
            Option result;
            if (call == Call.Kan) result = Evaluator.Judge(after);
            else
            {
                // The game forbids discarding the called tile (or the far end of the sequence) straight away.
                int far = call == Call.Chi ? (low == offered ? offered + 3 : low + 2 == offered ? offered - 3 : -1) : -1;
                var legal = Evaluator.Rank(after).Where(o => o.Kind != offered && (far < 0 || o.Kind != far || far / 9 != offered / 9)).ToArray();
                if (legal.Length == 0) return;
                result = legal[0];
                counts[result.Kind]--;
                after = after with { Counts = counts };
            }
            if (!Evaluator.HasRoute(after, result.Shanten)) return;
            // A cheap open hand is not worth the tiles it pushes into a likely ready opponent.
            if (hand.Threat && Evaluator.OpenWorth(after, result) <= Scoring.Points(1, false)) return;
            // Opening a closed hand gives up riichi, which in Doman's table often doubles a cheap hand: only for a value
            // set, or a hand with bonus tiles to carry. Looser rules (two han, speed, the dealer) lost in self-play.
            if (hand.Closed && !(call != Call.Chi && Evaluator.Value(offered, hand)) && !HasValueSet(hand) && Bonus(hand) < 2) return;
            // A quad costs nothing at the same distance and value: it adds a bonus indicator and a replacement draw.
            bool better = result.Distance < before.Distance || result.Distance == before.Distance &&
                (result.Value > before.Value || call == Call.Kan && result.Value == before.Value);
            if (better) taken.Add((new(call, low, result.Value), result.Distance, result.Value));
        }

        var c = hand.Counts;
        if (options.Contains(Call.Pon) && c[offered] >= 2)
            Consider(Call.Pon, -1, new(MeldKind.Pon, offered), [offered, offered]);
        if (options.Contains(Call.Chi) && offered < 27)
            for (int low = offered - 2; low <= offered; low++)
            {
                if (low < 0 || low / 9 != offered / 9 || (low + 2) / 9 != offered / 9 || low + 2 >= 27) continue;
                var used = Enumerable.Range(low, 3).Where(t => t != offered).ToArray();
                if (used.All(t => c[t] > 0)) Consider(Call.Chi, low, new(MeldKind.Chi, low), used);
            }
        if (options.Contains(Call.Kan) && c[offered] >= 3)
            Consider(Call.Kan, -1, new(MeldKind.Kan, offered), [offered, offered, offered]);
        return taken;
    }

    /// <summary>
    /// A quad on the player's own turn: four in hand, or the fourth tile onto their own pon. Taken only when it costs no
    /// distance and no useful copies; after riichi only when the waits stay exactly the same. Returns the kind, or -1.
    /// Several possible quads open a picker in the game, so only a single candidate is ever taken.
    /// </summary>
    public static int OwnQuad(Hand hand, Option best, bool riichi, int drawn, int[][] threats)
    {
        var c = hand.Counts;
        var concealed = Enumerable.Range(0, 34).Where(t => c[t] == 4).ToArray();
        var added = hand.Melds.Where(m => m.Kind == MeldKind.Pon && c[m.Tile] >= 1).Select(m => m.Tile).ToArray();
        if (concealed.Length + added.Length != 1) return -1;
        int kind = concealed.Length == 1 ? concealed[0] : added[0];
        bool closed = concealed.Length == 1;

        int[] counts = (int[])c.Clone();
        counts[kind] -= closed ? 4 : 1;
        var melds = closed
            ? [.. hand.Melds, new Meld(MeldKind.Kan, kind, false)]
            : hand.Melds.Select(m => m.Kind == MeldKind.Pon && m.Tile == kind ? m with { Kind = MeldKind.Kan } : m).ToArray();
        var after = hand with { Counts = counts, Melds = melds };
        var result = Evaluator.Judge(after);
        if (riichi)
        {
            if (!closed || drawn != kind) return -1;
            int[] held = (int[])c.Clone();
            held[drawn]--;
            return Waits(hand with { Counts = held }).SequenceEqual(Waits(after)) && Waits(after).Length > 0 ? kind : -1;
        }
        // A new bonus indicator helps a declared riichi, and an added quad can be robbed: only a tile every
        // riichi player has already discarded is safe to add.
        if (threats.Length > 0 && (closed || !threats.All(r => r.Contains(kind)))) return -1;
        return result.Shanten < best.Shanten || result.Shanten == best.Shanten && result.Copies >= best.Copies ? kind : -1;
    }
}
