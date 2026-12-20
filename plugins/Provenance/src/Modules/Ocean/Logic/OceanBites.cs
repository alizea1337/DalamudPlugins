using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Fishing;

namespace Provenance.Modules.Ocean.Logic;

/// <summary>Why a bite wasn't put down to one fish.</summary>
public enum OceanBiteRefusal
{
    None,
    /// <summary>No fish in the water pulls with this tug at this time on this bait.</summary>
    NoFishFits,
    /// <summary>Two or more fish with this tug bite on this bait around this time.</summary>
    SeveralFit,
    /// <summary>The cast went out with another bait (or a mooched fish) than the windows are for.</summary>
    OtherBait,
}

/// <summary>What a bite is: <see cref="Fish"/> when only one fish fits (0 otherwise), and every fish that fits.</summary>
public sealed record OceanBiteRead(uint Fish, OceanBiteRefusal Refusal, IReadOnlyList<uint> Candidates);

/// <summary>
/// Which fish bit, from the tug and the seconds since the cast, with the community sheet's bite windows for the bait on the
/// line (finding F1: the bait-independent window of the fish data is much wider). Pure.
/// </summary>
public static class OceanBites
{
    /// <summary>
    /// Seconds a window is widened on both sides: the windows are Cast-macro timings counted from the cast, and the rod
    /// counts from the moment Cast was pressed and sees the bite a frame or so late.
    /// </summary>
    public const double Slack = 0.3;

    /// <summary>The fish in this water that bite on <paramref name="bait"/> at this time of day.</summary>
    public static IReadOnlyList<OceanFishFacts> Pool(IEnumerable<OceanFishFacts> atHole, VoyageTime time, uint bait)
        => atHole.Where(f => f.Bites.ContainsKey(bait) && f.BitesAt(time)).ToList();

    /// <summary>
    /// The fish this bite is: the one with this tug whose window on the bait (widened by <see cref="Slack"/>) holds
    /// <paramref name="seconds"/>. Intuition and fabled fish count only under Fisher's Intuition.
    /// </summary>
    public static OceanBiteRead Identify(IReadOnlyList<OceanFishFacts> pool, uint bait, Tug tug, double seconds, bool intuition)
    {
        var fits = pool.Where(f => f.Tug == tug && (intuition || !f.NeedsConditions) && f.Bites.TryGetValue(bait, out var w)
                                   && seconds >= w.From - Slack && seconds <= w.Until + Slack)
            .Select(f => f.ItemId).ToList();
        return fits.Count switch
        {
            0 => new OceanBiteRead(0, OceanBiteRefusal.NoFishFits, fits),
            1 => new OceanBiteRead(fits[0], OceanBiteRefusal.None, fits),
            _ => new OceanBiteRead(0, OceanBiteRefusal.SeveralFit, fits),
        };
    }

    /// <summary>
    /// The part of <paramref name="target"/>'s window on the bait in which no other fish with its tug (window widened by
    /// <see cref="Slack"/>) can bite: how often a bite of the target can be told apart. 0 when it never can.
    /// </summary>
    public static double IdentifiableShare(IReadOnlyList<OceanFishFacts> pool, OceanFishFacts target, uint bait)
    {
        if (!target.Bites.TryGetValue(bait, out var own)) return 0;
        var others = pool.Where(f => f.ItemId != target.ItemId && f.Tug == target.Tug && !f.NeedsConditions && f.Bites.ContainsKey(bait))
            .Select(f => (From: f.Bites[bait].From - Slack, Until: f.Bites[bait].Until + Slack)).OrderBy(w => w.From).ToList();
        if (own.Until <= own.From) return others.Any(o => own.From >= o.From && own.From <= o.Until) ? 0 : 1;
        var covered = 0.0;
        var reach = own.From;
        foreach (var o in others)
        {
            var from = Math.Max(o.From, reach);
            var until = Math.Min(o.Until, own.Until);
            if (until <= from) continue;
            covered += until - from;
            reach = until;
        }
        return Math.Max(0, 1 - covered / (own.Until - own.From));
    }
}
