using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Levequests.Logic;

/// <summary>A delivery leve with the counter (the place that issues it) it is taken at.</summary>
internal readonly record struct LeveListing(LeveInfo Leve, uint Counter);

/// <summary>Whether the class can craft what a leve asks for: yes, only with a master recipe book it lacks, or not at all.</summary>
public enum RecipeState { Ready, NeedsBook, NoRecipe }

/// <summary>
/// One band of the band list for a class: its counters, how many of its leves the class can do now (and of those, how
/// many the bags hold enough for a set of, and how many are at a counter only probably open), and why the rest can't be
/// done, each leve counted once by its first reason: whether its counter is open can't be told, the counter is locked,
/// the leve is above the class's level, a recipe book is missing, or there's no recipe for it, and the counter is open
/// but the character can't travel to it (<see cref="CounterAccess.Unreachable"/>).
/// </summary>
internal sealed record BandRow(int Band, IReadOnlyList<uint> Counters, int Total, int Doable, int Ready, int Probable, int Unknown, int Locked,
    int TooHigh, int NeedBook, int NoRecipe, int LargeOff = 0, int Unreachable = 0);

internal static class LeveBandSummary
{
    public static List<BandRow> For(uint job, int level, IEnumerable<LeveListing> leves, Func<uint, CounterAccess> counter,
        Func<LeveInfo, RecipeState> recipe, Func<LeveInfo, bool> stocked, bool largeScale = true)
    {
        var rows = new List<BandRow>();
        foreach (var band in leves.Where(l => l.Leve.Job == job).GroupBy(l => LeveBands.BandOf(l.Leve.Level)).OrderBy(g => g.Key))
        {
            int doable = 0, ready = 0, probable = 0, unknown = 0, locked = 0, high = 0, book = 0, none = 0, large = 0, far = 0;
            foreach (var listing in band)
            {
                // The shared rule (LeveDoable), as the picker, the offer and the band run use it.
                switch (LeveDoable.Of(listing, level, counter, recipe, largeScale))
                {
                    case LeveDoability.Unknown: unknown++; break;
                    case LeveDoability.Locked: locked++; break;
                    case LeveDoability.TooHigh: high++; break;
                    case LeveDoability.NeedsBook: book++; break;
                    case LeveDoability.NoRecipe: none++; break;
                    case LeveDoability.LargeScaleOff: large++; break;
                    case LeveDoability.Unreachable: far++; break;
                    default:
                        doable++;
                        if (counter(listing.Counter) == CounterAccess.ProbablyOpen) probable++;
                        if (stocked(listing.Leve)) ready++;
                        break;
                }
            }
            var counters = band.Select(l => l.Counter).Distinct().ToList();
            rows.Add(new BandRow(band.Key, counters, band.Count(), doable, ready, probable, unknown, locked, high, book, none, large, far));
        }
        return rows;
    }
}
