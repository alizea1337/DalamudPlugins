using System;

namespace Provenance.Modules.Levequests.Logic;

/// <summary>Why a leve can't be accepted under the budget.</summary>
internal enum LeveRefusal { None, LargeScaleOff, Budget }

/// <summary>
/// What a run may spend on accepting leves: the lesser of its own limit (less what it has already spent) and the balance
/// above the player's reserve, never below nothing. A refresh of the allowances never raises the run's limit.
/// </summary>
internal static class LeveBudget
{
    public static int Spendable(int limit, int spent, int balance, int reserve)
        => Math.Max(0, Math.Min(limit - spent, balance - reserve));

    /// <summary>Whether this leve may be accepted now: large-scale leves only when switched on, and never past the budget.</summary>
    public static LeveRefusal Refusal(LeveInfo leve, int spendable, bool largeScale)
    {
        if (leve.LargeScale && !largeScale) return LeveRefusal.LargeScaleOff;
        return leve.AllowanceCost > spendable ? LeveRefusal.Budget : LeveRefusal.None;
    }
}

/// <summary>
/// The allowances a run has spent, counted from each confirmed acceptance's cost and never from the balance going down:
/// a refresh can land in the same moment and hide the spend (98 − 1 + 3 = 100).
/// </summary>
internal sealed class LeveRunSpend(int limit)
{
    public int Limit { get; } = limit;
    public int Spent { get; private set; }

    /// <summary>An acceptance the journal confirmed.</summary>
    public void Confirm(int cost) => Spent += cost;

    /// <summary>A run picked up again after a restart, with what it had spent so far.</summary>
    public static LeveRunSpend Resume(int limit, int spent) => new(limit) { Spent = spent };
}
