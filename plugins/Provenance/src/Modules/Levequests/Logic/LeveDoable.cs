using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Levequests.Logic;

/// <summary>Whether a class can do a leve now, or the first reason it can't.</summary>
public enum LeveDoability { Doable, Unknown, Locked, TooHigh, NeedsBook, NoRecipe, LargeScaleOff, Unreachable }

/// <summary>
/// The one rule the band list, the leve picker, the Character page's offer and the band run share: a leve can be done
/// when its counter is open (or probably open) and the character can travel there, it is at or below the class's level, its recipe and book are there, and
/// it isn't a large-scale leve while those are switched off. Reasons in that order, each leve counted once by its first.
/// </summary>
internal static class LeveDoable
{
    public static LeveDoability Of(LeveListing leve, int level, Func<uint, CounterAccess> counter, Func<LeveInfo, RecipeState> recipe,
        bool largeScale = true)
    {
        switch (counter(leve.Counter))
        {
            case CounterAccess.Unknown: return LeveDoability.Unknown;
            case CounterAccess.Locked: return LeveDoability.Locked;
            case CounterAccess.Unreachable: return LeveDoability.Unreachable;
        }
        if (leve.Leve.Level > level) return LeveDoability.TooHigh;
        return recipe(leve.Leve) switch
        {
            RecipeState.NeedsBook => LeveDoability.NeedsBook,
            RecipeState.NoRecipe => LeveDoability.NoRecipe,
            _ when leve.Leve.LargeScale && !largeScale => LeveDoability.LargeScaleOff,
            _ => LeveDoability.Doable,
        };
    }

    /// <summary>The leve belongs to this band (<see cref="LeveBands.BandOf"/>).</summary>
    public static bool InBand(LeveInfo leve, int band) => LeveBands.BandOf(leve.Level) == band;
}

/// <summary>Why a band run ends: the class target reached, the allowances it may spend gone, or nothing left it can do.</summary>
public enum BandStop { None, TargetReached, Budget, NothingDoable, AllDone, JournalFull }

/// <summary>The band run's next leve (null when it ends, <see cref="Stop"/> says why), and whether it is one already in the journal.</summary>
internal readonly record struct LeveBandPick(LeveInfo? Leve, bool Adopted, BandStop Stop)
{
    /// <summary>The class's journal leves the band run leaves alone, with the reason (shown on the page).</summary>
    public IReadOnlyList<LeftLeve> Left { get; init; } = Array.Empty<LeftLeve>();
}

/// <summary>
/// The band mode and levelling: every leve of a band the class can do (<see cref="LeveDoable"/>), leves of the class
/// already in the journal first (taken over without a spend, D4; other classes' are left alone), then the most experience
/// per allowance (<see cref="LeveChoice"/>), until the run's limit or the class's target from the Character page.
/// </summary>
internal static class LeveBandRun
{
    /// <param name="target">The class's target level from the Character page; 0 when none is set.</param>
    /// <param name="spendable">Allowances the run may still spend (<see cref="LeveBudget.Spendable"/>).</param>
    /// <param name="ready">Whether the bags hold the leve's sets or the run can make what's short.</param>
    public static LeveBandPick Next(uint job, int band, int level, int target, IReadOnlyList<LeveListing> leves,
        Func<uint, CounterAccess> counter, Func<LeveInfo, RecipeState> recipe, IEnumerable<JournalLeve> journal, int spendable,
        Func<LeveInfo, bool> ready, bool largeScale, IReadOnlySet<uint>? finished = null)
    {
        var left = new List<LeftLeve>();
        if (target > 0 && level >= target) return new(null, false, BandStop.TargetReached);
        var byId = leves.GroupBy(l => l.Leve.Id).ToDictionary(g => g.Key, g => g.First());
        bool Done(uint id) => finished?.Contains(id) == true;
        // Already accepted: the counter doesn't matter; the band, the large-scale setting, the level, the recipe and the
        // bags do. One left out is listed with the reason, never run.
        LeveInfo? adopt = null;
        foreach (var entry in journal.Where(j => j.Job == job && !Done(j.Id)))
        {
            if (!byId.TryGetValue(entry.Id, out var held)) continue;
            if (LeftFor(held.Leve, band, level, largeScale) is { } why) left.Add(new LeftLeve(entry, why));
            else if (adopt == null && Adoptable(held.Leve, band, level, largeScale, recipe) && ready(held.Leve)) adopt = held.Leve;
        }
        if (adopt != null) return new(adopt, true, BandStop.None) { Left = left };
        var inBand = leves.Where(l => l.Leve.Job == job && InBandAndDoable(l)).ToList();
        var doable = inBand.Where(l => !Done(l.Leve.Id)).Select(l => l.Leve).ToList();
        // Every leve of the band this class can do was done in this run.
        if (inBand.Count > 0 && doable.Count == 0) return new(null, false, BandStop.AllDone) { Left = left };
        var affordable = doable.Where(l => l.AllowanceCost <= spendable).ToList();
        foreach (var leve in LeveChoice.ByExperience(affordable))
            if (ready(leve)) return new(leve, false, BandStop.None) { Left = left };
        return new(null, false, doable.Count > 0 && affordable.Count == 0 ? BandStop.Budget : BandStop.NothingDoable) { Left = left };

        bool InBandAndDoable(LeveListing l) => LeveDoable.InBand(l.Leve, band) && LeveDoable.Of(l, level, counter, recipe, largeScale) == LeveDoability.Doable;
    }

    /// <summary>
    /// Why a journal leve of the class isn't taken over by the band run (null: it may be): another band, large-scale while
    /// those are switched off, above the class's level.
    /// </summary>
    public static LeftReason? LeftFor(LeveInfo leve, int band, int level, bool largeScale)
        => !LeveDoable.InBand(leve, band) ? LeftReason.OtherBand
            : leve.LargeScale && !largeScale ? LeftReason.LargeScaleOff
            : leve.Level > level ? LeftReason.TooHigh
            : null;

    /// <summary>A journal leve the band run takes over (the counter doesn't matter once it's accepted; the recipe does).</summary>
    public static bool Adoptable(LeveInfo leve, int band, int level, bool largeScale, Func<LeveInfo, RecipeState> recipe)
        => LeftFor(leve, band, level, largeScale) == null && recipe(leve) == RecipeState.Ready;
}
