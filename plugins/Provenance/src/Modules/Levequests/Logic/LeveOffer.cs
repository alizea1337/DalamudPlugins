using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Levequests.Logic;

/// <summary>
/// Whether the Character page offers leves for a class: a crafting class or Fisher with at least one leve it can do in its
/// own level band (at or below its level, its counter open or probably open, its recipes and book there), and either
/// allowances above the player's reserve or a leve of that class already in the journal.
/// </summary>
internal static class LeveOffer
{
    public static bool Available(uint job, int level, IEnumerable<LeveListing> leves, Func<uint, CounterAccess> counter,
        Func<LeveInfo, RecipeState> recipe, int allowances, int reserve, IEnumerable<JournalLeve> journal)
    {
        if (job is not (>= 8 and <= 15 or 18) || level <= 0) return false;
        var band = LeveBands.BandOf(level);
        return leves.Any(l => l.Leve.Job == job && l.Leve.Level <= level && LeveBands.BandOf(l.Leve.Level) == band
                && counter(l.Counter) is CounterAccess.Open or CounterAccess.ProbablyOpen && recipe(l.Leve) == RecipeState.Ready)
            && (allowances - reserve > 0 || journal.Any(j => j.Job == job));
    }
}
