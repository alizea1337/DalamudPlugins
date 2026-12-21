namespace Gambit.Logic;

internal sealed record Entry(int Id, string Name, int Stars, Card Face, bool Owned, string German = "");

internal static class Deck
{
    // A card fills one corner or the general-purpose fifth slot. Work backwards through occupied slots so no card can
    // be used twice. Rarity: at most one 5-star and at most two cards of 4 stars or more (a 5-star counts as one of them).
    private sealed record Line(int Score, Entry Card, int Role, Line? Prior);

    // What a side is worth. A side that few cards beat is worth far more than a middling one: A over 9 over 8 and so on.
    // Calibrated so that with every card owned the general deck lands among the community's top deck and its alternatives.
    private static readonly int[] Worth = [0, 2, 3, 4, 5, 8, 11, 15, 21, 30, 41];
    // Two adjacent sides of 8 or more: a corner most opponents' cards can't take.
    private const int Strong = 10;
    // Ascension and Descension: the sides a card of a counted type is expected to gain or lose over a match.
    private const int Shift = 2;

    public static Entry[] Suggest(IEnumerable<Entry> cards, Rules rules)
    {
        var pool = cards.Where(c => c.Owned).DistinctBy(c => c.Id).ToArray();
        if (pool.Length < 5) return [];
        int direction = (rules & Rules.Ascension) != 0 ? 1 : (rules & Rules.Descension) != 0 ? -1 : 0;
        if ((rules & Rules.Reverse) != 0) direction *= -1;
        // Helped by a type: build the best deck for each type in turn and keep the best (on a tie the lowest type).
        Line? best = null;
        foreach (int type in direction > 0 ? new[] { 1, 2, 3, 4 } : [0])
        {
            var line = Best(pool, rules, c => c.Type == 0 ? 0 : direction < 0 ? -Shift : c.Type == type ? Shift : 0);
            if (line != null && (best == null || line.Score > best.Score)) best = line;
        }
        if (best == null) return [];
        Entry[] result = new Entry[5];
        for (; best != null; best = best.Prior) result[best.Role] = best.Card;
        return result;
    }

    private static Line? Best(Entry[] pool, Rules rules, Func<Card, int> shift)
    {
        var lines = new Line?[32 * 6];
        var points = new int[5];
        foreach (var item in pool)
        {
            for (int role = 0; role < 5; role++) points[role] = Score(item.Face, role, rules, shift(item.Face));
            for (int mask = 30; mask >= 0; mask--)
            for (int rarity = 0; rarity < 6; rarity++)
            {
                int from = mask * 6 + rarity;
                var prior = lines[from];
                if (from != 0 && prior == null) continue;
                if (item.Stars >= 4 && rarity / 2 == 2 || item.Stars == 5 && rarity % 2 == 1) continue;
                int next = rarity + (item.Stars >= 4 ? 2 : 0) + (item.Stars == 5 ? 1 : 0);
                for (int role = 0; role < 5; role++)
                {
                    if ((mask & (1 << role)) != 0) continue;
                    int to = (mask | (1 << role)) * 6 + next;
                    int score = (prior?.Score ?? 0) + points[role];
                    if (lines[to]?.Score >= score) continue;
                    lines[to] = new(score, item, role, prior);
                }
            }
        }
        return lines.Skip(31 * 6).OfType<Line>().MaxBy(l => l.Score);
    }

    /// <summary>Roles 0-3 are the corners (role 0 bottom left faces up and right, then clockwise); 4 is the fifth card.</summary>
    private static int Score(Card card, int role, Rules rules, int shift)
    {
        bool reverse = (rules & Rules.Reverse) != 0, fallenAce = (rules & Rules.FallenAce) != 0;
        int Edge(int d) => Math.Clamp((reverse ? 11 - card.Side(d) : card.Side(d)) + shift, 1, 10);
        // Fallen Ace: a 1 takes an A, so an A is worth no more than an 8.
        int Value(int edge) => fallenAce && edge == 10 ? Worth[8] : Worth[edge];
        int Pair(int d)
        {
            int low = Math.Min(Edge(d), Edge((d + 1) % 4));
            return Value(low) + (low >= 8 ? Strong : 0);
        }
        int score;
        if (role == 4)
            score = 2 * (Value(Edge(0)) + Value(Edge(1)) + Value(Edge(2)) + Value(Edge(3)))
                + 2 * Math.Max(Math.Max(Pair(0), Pair(1)), Math.Max(Pair(2), Pair(3)));
        else
        {
            // The two sides against the walls count half. Fallen Ace: a 1 is no weakness against a wall, and elsewhere it takes an A.
            int Buried(int edge) => fallenAce && edge == 1 ? Worth[5] : Value(edge);
            score = 2 * (Value(Edge(role)) + Value(Edge((role + 1) % 4))) + Buried(Edge((role + 2) % 4))
                + Buried(Edge((role + 3) % 4)) + 2 * Pair(role);
        }
        // Chaos: the game picks the card each turn, so a card strong in several corners is worth a little more.
        if ((rules & Rules.Chaos) != 0) score += (Pair(0) + Pair(1) + Pair(2) + Pair(3)) / 2;
        return score;
    }
}
