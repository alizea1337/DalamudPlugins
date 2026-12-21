using Tenpai.Logic;

namespace Tenpai.Sim.Legacy;

// The policy before the engine rewrite (commit a4aa3c9c), kept only to compare in the simulator.

/// <summary>Open only with an assured yaku. Avoid multiple-choice meld pickers.</summary>
internal static class MeldChoice
{
    public static Call? Pick(Situation turn, Tile[] tiles)
    {
        int[] hand = tiles.Select(t => t.Kind).ToArray();
        int before = Shape.Distance(hand);
        if (hand.Length % 3 == 2)
        {
            if (!turn.Options.Contains(Call.Kan) || hand.Length != 14) return null;
            var quads = hand.GroupBy(t => t).Where(g => g.Count() == 4).ToArray();
            if (quads.Length != 1) return null;
            var rest = hand.Where(k => k != quads[0].Key).ToArray();
            return Shape.Distance(rest) <= before ? Call.Kan : null;
        }
        int offered = turn.Offered;
        if (offered < 0 || !turn.DragonSet && offered < 31) return null;
        if (turn.Options.Contains(Call.Pon) && hand.Count(t => t == offered) == 2 &&
            Shape.Distance(hand.Where(t => t != offered).ToArray()) < before) return Call.Pon;
        if (!turn.Options.Contains(Call.Chi) || offered >= 27) return null;

        int[]? remainder = null;
        for (int start = offered - 2; start <= offered; start++)
        {
            if (start < 0 || start / 9 != (start + 2) / 9) continue;
            var needed = Enumerable.Range(start, 3).Where(t => t != offered).ToArray();
            if (!needed.All(hand.Contains)) continue;
            if (remainder != null || needed.Any(k => tiles.Contains(new Tile(k, true)) && tiles.Contains(new Tile(k))))
                return null;
            var rest = hand.ToList();
            foreach (int kind in needed) rest.Remove(kind);
            remainder = rest.ToArray();
        }
        return remainder != null && Shape.Distance(remainder) < before ? Call.Chi : null;
    }
}
