using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Levequests.Logic;

/// <summary>
/// What the compact card shows of a levequest run, worked out from what the run already has: the leves a band run is
/// likely to take next and how far along the run is.
/// </summary>
internal static class LeveRunView
{
    /// <summary>
    /// The leves a band run would likely take after the current one, in its order (<see cref="LeveBandRun.Next"/>): the
    /// class's journal leves of the band first, then the most experience per allowance while the allowances last. An
    /// estimate: the run picks each leve when it gets there and skips one the bags can't be stocked for.
    /// </summary>
    /// <param name="skip">The current leve and the ones this run finished.</param>
    public static IReadOnlyList<LeveInfo> Upcoming(uint job, int band, int level, int target, IReadOnlyList<LeveListing> leves,
        Func<uint, CounterAccess> counter, Func<LeveInfo, RecipeState> recipe, IEnumerable<JournalLeve> journal, int spendable,
        bool largeScale, IReadOnlySet<uint> skip)
    {
        if (target > 0 && level >= target) return [];
        var byId = leves.GroupBy(l => l.Leve.Id).ToDictionary(g => g.Key, g => g.First().Leve);
        var held = journal.Where(j => j.Job == job).Select(j => j.Id).ToHashSet();
        // Journal leves cost nothing more; each new one spends its cost, and one past what is left is passed over.
        var result = held.Where(id => !skip.Contains(id) && byId.ContainsKey(id)).Select(id => byId[id])
            .Where(l => LeveBandRun.Adoptable(l, band, level, largeScale, recipe)).ToList();
        var left = spendable;
        foreach (var leve in LeveChoice.ByExperience(leves.Where(l => l.Leve.Job == job && !held.Contains(l.Leve.Id) && !skip.Contains(l.Leve.Id)
                     && LeveDoable.InBand(l.Leve, band) && LeveDoable.Of(l, level, counter, recipe, largeScale) == LeveDoability.Doable).Select(l => l.Leve)))
        {
            if (leve.AllowanceCost > left) continue;
            left -= leve.AllowanceCost;
            result.Add(leve);
        }
        return result;
    }

    /// <summary>
    /// How far along the run is. A single leve: sets handed in of the sets chosen. A band run: leves finished of the
    /// finished, the current and the <paramref name="upcoming"/> ones, the current leve's sets moving the bar part of the
    /// way. No bar while there is nothing to count.
    /// </summary>
    public static LeveRunProgress Progress(LeveRunState state, int upcoming)
    {
        var sets = state.ChosenSets > 0 ? Math.Clamp((float)state.ConfirmedSets / state.ChosenSets, 0, 1) : 0;
        if (state.Band == 0)
            return new(state.ConfirmedSets, state.ChosenSets, state.ChosenSets > 0 ? sets : null);
        var current = state.Leve != 0 && !state.FinishedLeves.Contains(state.Leve) ? 1 : 0;
        var total = state.Finished + current + Math.Max(0, upcoming);
        return new(state.Finished, total, total > 0 ? (state.Finished + current * sets) / total : null);
    }

    /// <summary>
    /// Allowances the run may spend after its current leve: its limit and the player's reserve (<see cref="LeveBudget"/>),
    /// less the current leve's cost while it isn't accepted or in the journal yet.
    /// </summary>
    public static int SpendableAfter(LeveRunState state, int allowances, int reserve, bool currentInJournal)
    {
        var pending = state.Leve != 0 && !state.Accepted && !currentInJournal && !state.FinishedLeves.Contains(state.Leve) ? state.Cost : 0;
        return Math.Max(0, LeveBudget.Spendable(state.Limit, state.Spent, allowances, reserve) - pending);
    }
}

/// <summary>
/// Where a levequest run is with its current leve, for the player: checking the journal and bags, making the items,
/// accepting it at its counter, handing in its sets, collecting the reward, or waiting to pick the next leve.
/// </summary>
internal enum LeveStage { Checking, Making, Accepting, HandingIn, Reward, NextLeve }

/// <summary>How far along a levequest run is: what is done of the total (sets of a single leve, leves of a band run), and the bar's fill (null: none).</summary>
internal readonly record struct LeveRunProgress(int Done, int Total, float? Fraction);
