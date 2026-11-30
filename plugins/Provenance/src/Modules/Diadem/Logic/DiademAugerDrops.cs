using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Diadem.Logic;

/// <summary>Grade 4 Aetheromatic Auger drops recorded at gathering level 80. Keys are the phase-four BNpcName rows.</summary>
internal static class DiademAugerDrops
{
    // Phase-four catch logs: https://us.millenium.gg/guide/22310.html (in-game records by Yushiki).
    // The localised Item and BNpcName rows come from the game. Older Diadem phases reuse some of these creatures' names.
    private static readonly Dictionary<uint, uint[]> Drops = new()
    {
        [9885] = [32030, 32031, 32032, 32033, 32040], // Diadem golem
        [9886] = [32031, 32032, 32033, 32034, 32044], // Diadem zoblyn
        [9887] = [32030, 32032, 32033, 32034, 32042], // Diadem ice golem
        [9888] = [32030, 32031, 32033, 32034, 32043], // Diadem ice bomb
        [9889] = [32030, 32031, 32032, 32034, 32041], // Diadem beast
        [9890] = [32026, 32027, 32028, 32029, 32039], // Diadem icetrap
        [9891] = [32025, 32026, 32027, 32028, 32035], // Diadem melia
        [9892] = [32025, 32027, 32028, 32029, 32037], // Proto-noctilucale
        [9893] = [32025, 32026, 32028, 32029, 32038], // Diadem bloated bulb
        [9894] = [32025, 32026, 32027, 32029, 32036], // Diadem werewood
    };

    public static IReadOnlyList<uint> For(uint name, uint job, int level)
    {
        if (level < 80 || !Drops.TryGetValue(name, out var drops)) return [];
        return job == (name <= 9889 ? 16u : 17u) ? drops : [];
    }

    public static bool Fits(IReadOnlyList<uint> drops, Func<uint, int> count, int freeSlots, int reserve)
    {
        const int stackSize = 999, largestDrop = 15;
        // Each type can add one new stack unless its existing stacks already have room for the largest drop.
        return freeSlots > reserve && drops.Count > 0 && drops.Count(id =>
        {
            var used = count(id) % stackSize;
            return used == 0 || stackSize - used < largestDrop;
        }) <= freeSlots - reserve;
    }
}
