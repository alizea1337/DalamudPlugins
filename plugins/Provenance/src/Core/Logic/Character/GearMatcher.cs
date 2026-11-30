using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Character;

/// <summary>A copy of a gearset or inventory slot. Location identifies a physical copy during one character check.</summary>
public sealed record GearCopy(uint ItemId, bool Hq, ushort[] Materia, byte[] Grades, int Location = -1, int Slot = -1);

public static class GearMatcher
{
    public static GearCopy[] Match(IReadOnlyList<GearCopy> saved, IReadOnlyList<GearCopy> owned)
    {
        var matched = new GearCopy?[saved.Count];
        var used = new HashSet<int>();
        // Reserve exact matches on both fingers before a changed or missing ring can claim its neighbour.
        for (var pass = 0; pass < 2; pass++)
            for (var i = 0; i < saved.Count; i++)
            {
                if (matched[i] != null) continue;
                var want = saved[i];
                var free = owned.Where(p => p.ItemId == want.ItemId && !used.Contains(p.Location));
                if (pass == 0) free = free.Where(p => SameMelds(p, want) && p.Hq == want.Hq);
                var choices = free.OrderByDescending(p => SameMelds(p, want)).ThenByDescending(p => p.Hq == want.Hq).ToList();
                if (choices.Count == 0) continue;
                var pick = choices[0];
                var ambiguous = choices.Skip(1).Any(p => SameMelds(p, want) == SameMelds(pick, want) &&
                    (p.Hq == want.Hq) == (pick.Hq == want.Hq) && !SameMelds(p, pick));
                used.Add(pick.Location);
                matched[i] = pick with { Slot = want.Slot, Location = ambiguous ? -1 : pick.Location };
            }
        return matched.Select((p, i) => p ?? saved[i]).ToArray();
    }

    private static bool SameMelds(GearCopy a, GearCopy b)
    {
        if (!a.Materia.AsSpan().SequenceEqual(b.Materia) || a.Grades.Length < a.Materia.Length || b.Grades.Length < b.Materia.Length) return false;
        for (var i = 0; i < a.Materia.Length; i++)
            if (a.Materia[i] != 0 && a.Grades[i] != b.Grades[i]) return false;
        return true;
    }
}
