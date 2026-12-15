using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Levequests.Logic;

/// <summary>A delivery leve with the counter (the place that issues it) it is taken at.</summary>
internal readonly record struct LeveListing(LeveInfo Leve, uint Counter);

/// <summary>Whether the class can craft what a leve asks for: yes, only with a master recipe book it lacks, or not at all.</summary>
internal enum RecipeState { Ready, NeedsBook, NoRecipe }

/// <summary>
/// One band of the band list for a class: its counters, how many of its leves the class can do now (and of those, how
/// many the bags already cover for a set), and why the rest can't be done, each leve counted once by its first reason:
/// the counter is locked, the leve is above the class's level, a recipe book is missing, or there's no recipe for it.
/// </summary>
internal sealed record BandRow(int Band, IReadOnlyList<uint> Counters, int Total, int Doable, int Ready, int Locked, int TooHigh, int NeedBook, int NoRecipe);

internal static class LeveBandSummary
{
    public static List<BandRow> For(uint job, int level, IEnumerable<LeveListing> leves, Func<uint, bool> counterOpen,
        Func<LeveInfo, RecipeState> recipe, Func<LeveInfo, bool> stocked)
    {
        var rows = new List<BandRow>();
        foreach (var band in leves.Where(l => l.Leve.Job == job).GroupBy(l => LeveBands.BandOf(l.Leve.Level)).OrderBy(g => g.Key))
        {
            int doable = 0, ready = 0, locked = 0, high = 0, book = 0, none = 0;
            foreach (var (leve, counter) in band)
            {
                if (!counterOpen(counter)) locked++;
                else if (leve.Level > level) high++;
                else
                    switch (recipe(leve))
                    {
                        case RecipeState.NeedsBook: book++; break;
                        case RecipeState.NoRecipe: none++; break;
                        default:
                            doable++;
                            if (stocked(leve)) ready++;
                            break;
                    }
            }
            var counters = band.Select(l => l.Counter).Distinct().ToList();
            rows.Add(new BandRow(band.Key, counters, band.Count(), doable, ready, locked, high, book, none));
        }
        return rows;
    }
}

/// <summary>
/// Whether the Character page offers leves for a class: a crafting class or Fisher with an open counter for a leve in its
/// own level band at or below its level, and either allowances to spend or a leve of that class already in the journal.
/// </summary>
internal static class LeveOffer
{
    public static bool Available(uint job, int level, IEnumerable<LeveListing> leves, Func<uint, bool> counterOpen, int allowances, IEnumerable<JournalLeve> journal)
    {
        if (job is not (>= 8 and <= 15 or 18) || level <= 0) return false;
        var band = LeveBands.BandOf(level);
        return leves.Any(l => l.Leve.Job == job && l.Leve.Level <= level && LeveBands.BandOf(l.Leve.Level) == band && counterOpen(l.Counter))
            && ( allowances > 0 || journal.Any(j => j.Job == job));
    }
}
