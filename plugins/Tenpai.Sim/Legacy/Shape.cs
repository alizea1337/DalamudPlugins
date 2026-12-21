using Tenpai.Logic;

namespace Tenpai.Sim.Legacy;

// The policy before the engine rewrite (commit a4aa3c9c), kept only to compare in the simulator.

/// <summary>0 means ready, -1 complete. Tiles 0..26 are suits, 27..33 honours.</summary>
internal static class Shape
{
    public static int Distance(int[] hand)
    {
        int[] counts = new int[34];
        foreach (int tile in hand) counts[tile]++;
        return Measure(counts, (14 - hand.Length) / 3);
    }

    public static int Measure(int[] counts, int locked)
    {
        int best = 8;
        if (locked == 0)
        {
            int distinct = 0, pairs = 0, orphans = 0, orphanPair = 0;
            for (int i = 0; i < 34; i++)
            {
                if (counts[i] == 0) continue;
                distinct++;
                if (counts[i] >= 2) pairs++;
                if (i < 27 && i % 9 is not (0 or 8)) continue;
                orphans++;
                if (counts[i] >= 2) orphanPair = 1;
            }
            best = Math.Min(6 - pairs + Math.Max(0, 7 - distinct), 13 - orphans - orphanPair);
        }
        Visit(0, locked, 0, 0);
        return best;

        void Visit(int i, int sets, int partial, int pair)
        {
            while (i < 34 && counts[i] == 0) i++;
            if (i == 34)
            {
                best = Math.Min(best, 8 - 2 * sets - Math.Min(4 - sets, partial) - pair);
                return;
            }

            // Always consume the lowest remaining tile. Restore it before exploring a sibling.
            counts[i]--;
            if (counts[i] >= 2)
            {
                counts[i] -= 2;
                Visit(i, sets + 1, partial, pair);
                counts[i] += 2;
            }
            bool next = i < 27 && i % 9 < 8 && counts[i + 1] > 0;
            bool gap = i < 27 && i % 9 < 7 && counts[i + 2] > 0;
            if (next && gap)
            {
                counts[i + 1]--;
                counts[i + 2]--;
                Visit(i, sets + 1, partial, pair);
                counts[i + 1]++;
                counts[i + 2]++;
            }
            if (counts[i] > 0)
            {
                counts[i]--;
                if (pair == 0) Visit(i, sets, partial, 1);
                if (sets + partial < 4) Visit(i, sets, partial + 1, pair);
                counts[i]++;
            }
            if (sets + partial < 4)
            {
                if (next) { counts[i + 1]--; Visit(i, sets, partial + 1, pair); counts[i + 1]++; }
                if (gap) { counts[i + 2]--; Visit(i, sets, partial + 1, pair); counts[i + 2]++; }
            }
            // All useful groups involving i were considered above.
            Visit(i + 1, sets, partial, pair);
            counts[i]++;
        }
    }
}
