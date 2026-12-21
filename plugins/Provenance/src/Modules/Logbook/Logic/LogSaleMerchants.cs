using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Logbook.Logic;

/// <summary>
/// Which merchant a selling visit goes to: the first of the candidates that hasn't turned out to be one the character can't get
/// to or talk to. Those are remembered for the whole run, so a resumed run doesn't walk to the same one again.
/// </summary>
internal sealed class LogSaleMerchants
{
    private const int PerVisit = 3;
    private readonly HashSet<uint> missed = [];
    private int tried;

    /// <summary>A new visit's merchant. With every candidate missed the first one gets another chance: the player may have cleared the way.</summary>
    public T? First<T>(IEnumerable<T> candidates, Func<T, uint> npc) where T : class
    {
        tried = 1;
        if (Open(candidates, npc) is { } next) return next;
        missed.Clear();
        return Open(candidates, npc);
    }

    /// <summary>The merchant to try after one that couldn't be visited; null when none is left or the visit has tried enough of them.</summary>
    public T? Next<T>(uint failed, IEnumerable<T> candidates, Func<T, uint> npc) where T : class
    {
        missed.Add(failed);
        return tried++ < PerVisit ? Open(candidates, npc) : null;
    }

    private T? Open<T>(IEnumerable<T> candidates, Func<T, uint> npc) where T : class => candidates.FirstOrDefault(c => !missed.Contains(npc(c)));
}
