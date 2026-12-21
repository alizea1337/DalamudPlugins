using Tenpai.Logic;

namespace Tenpai.Sim.Legacy;

// The policy before the engine rewrite (commit a4aa3c9c), kept only to compare in the simulator.

internal sealed record Discard(int Index, int Distance, int Copies, int[] Improving,
    bool Furiten, bool Defensive = false);

internal static class Adviser
{
    // Visible means outside the concealed hand. The discarded tile stays visible.
    public static Discard[] Rank(Tile[] hand, int[] visible, int[][]? threats = null, int[]? ownRiver = null,
        int[]? bonus = null, int[]? allowed = null)
    {
        if (hand.Length is < 2 or > 14 || hand.Length % 3 != 2 ||
            hand.Any(t => t.Kind is < 0 or >= 34) || visible.Any(t => t is < 0 or >= 34)) return [];
        int[] counts = new int[34];
        foreach (var tile in hand) counts[tile.Kind]++;
        int[] seen = (int[])counts.Clone();
        foreach (int kind in visible) seen[kind]++;
        if (seen.Any(n => n > 4)) return [];
        int locked = (14 - hand.Length) / 3;
        List<Discard> moves = [];
        for (int i = 0; i < hand.Length; i++)
        {
            int kind = hand[i].Kind;
            if (allowed != null && !allowed.Contains(i)) continue;
            if (hand[i].Red && hand.Where((_, j) => allowed == null || allowed.Contains(j)).Contains(new Tile(kind))) continue;
            if (moves.Any(m => hand[m.Index] == hand[i])) continue;
            counts[kind]--;
            int distance = Shape.Measure(counts, locked);
            int copies = 0;
            bool furiten = false;
            List<int> improving = [];
            for (int draw = 0; draw < 34; draw++)
            {
                if (counts[draw] >= 4) continue;
                counts[draw]++;
                if (Shape.Measure(counts, locked) < distance)
                {
                    if (distance == 0 && (draw == kind || ownRiver?.Contains(draw) == true)) furiten = true;
                    if (seen[draw] < 4) improving.Add(draw);
                    copies += 4 - seen[draw];
                }
                counts[draw]--;
            }
            counts[kind]++;
            moves.Add(new(i, distance, copies, improving.ToArray(), furiten));
        }
        bool fold = threats is { Length: > 0 } && !moves.Any(m => m.Distance == 0 && m.Copies > 0);
        int Danger(Discard m)
        {
            int tile = hand[m.Index].Kind;
            return !fold ? 0 : threats!.Sum(river => river.Contains(tile) ? 0
                : tile >= 27 ? Math.Max(1, 5 - seen[tile]) : tile % 9 is 0 or 8 ? 4 : 6);
        }

        return moves.OrderBy(Danger)
            .ThenBy(m => m.Distance + (m.Copies == 0 ? 1 : 0))
            .ThenBy(m => m.Furiten)
            .ThenByDescending(m => m.Copies - (hand[m.Index].Red ? 3 : 0)
                - 3 * (bonus?.Count(b => b == hand[m.Index].Kind) ?? 0))
            .ThenByDescending(m => hand[m.Index].Kind >= 27)
            .Select(m => m with { Defensive = fold }).ToArray();
    }
}
