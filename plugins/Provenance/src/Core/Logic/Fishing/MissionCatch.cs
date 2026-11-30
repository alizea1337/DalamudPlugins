using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Fishing;

/// <summary>A fish a mission counts, and the bait to cast for it.</summary>
public sealed record MissionTargetFish(FishInfo Fish, uint Bait);

/// <summary>
/// What a mission-mode fishing session is after (a stellar mission's own fishing): a set of fish rather than one, how
/// they count, and what the mission lends. The caller (the mission's run) works it out from the mission; the
/// <see cref="MissionPlanner"/> turns it into a <see cref="CatchPlan"/> the <see cref="CatchDecider"/> reads. Without
/// one, the angler fishes for one fish exactly as the order run always has.
/// </summary>
public sealed record MissionCatch
{
    /// <summary>The fish that count, each with its bait. Empty with <see cref="AnyFish"/>.</summary>
    public IReadOnlyList<MissionTargetFish> Targets { get; init; } = Array.Empty<MissionTargetFish>();

    /// <summary>Every bite counts (none is named and the hole's fish aren't known well enough): whatever bites is hooked, with plain Hook.</summary>
    public bool AnyFish { get; init; }

    /// <summary>The bait cast for <see cref="AnyFish"/>; 0 otherwise.</summary>
    public uint Bait { get; init; }

    /// <summary>Each kind of fish counts once: a fish the caller says no longer counts isn't hooked again (<see cref="RodSnapshot.Counts"/>).</summary>
    public bool Variety { get; init; }

    /// <summary>Collect on (Collector's Glove) before every cast, so the catch comes in as a collectable (the prompt is answered with Yes).</summary>
    public bool KeepCollectables { get; init; }

    /// <summary>Size is scored: Patience (or Patience II) before tackle casts as well, for larger fish, when every target's hookset is known.</summary>
    public bool Large { get; init; }

    /// <summary>The mission lends Stellar Hookset: it hooks a counting fish's bite whenever it's ready (it replaces the hookset).</summary>
    public bool StellarHookset { get; init; }
    public uint HooksetAction { get; init; } = FishingIds.StellarHookset;
    /// <summary>A charged hookset to save for a particular bite, when the mission's fish can be told apart.</summary>
    public (Tug Tug, double Earliest)? HooksetBite { get; init; }

    /// <summary>The mission lends Multihook: it hooks a counting fish's bite while it has charges, never on a mooch.</summary>
    public bool Multihook { get; init; }

    /// <summary>
    /// The mission's bait is counted. The decider fishes the same either way: a bite that doesn't count is always let go
    /// (bait is only used up by a fish that is hooked), mooch chains are followed (a mooch takes no bait), and running out
    /// ends the session (<see cref="CatchEnd.NoBait"/>). Kept for the run's stop rules and the log.
    /// </summary>
    public bool LimitedBait { get; init; }

    /// <summary>Every fish named, by item id.</summary>
    public IEnumerable<uint> TargetIds => Targets.Select(t => t.Fish.ItemId);

    /// <summary>"3 fish (variety), keep collectables, Stellar Hookset" for the debug log.</summary>
    public string Describe()
    {
        var parts = new List<string> { AnyFish ? "any fish" : $"{Targets.Count} fish [{string.Join(", ", TargetIds)}]" };
        if (Variety) parts.Add("variety");
        if (KeepCollectables) parts.Add("keep collectables");
        if (Large) parts.Add("large fish");
        if (StellarHookset) parts.Add("Stellar Hookset");
        if (Multihook) parts.Add("Multihook");
        if (LimitedBait) parts.Add("limited bait");
        return string.Join(", ", parts);
    }

    /// <summary>The stand-in fish of an <see cref="AnyFish"/> session: item 0, any tug, plain Hook, no bite data.</summary>
    public static FishInfo AnyFishInfo(uint bait) => new(0, false, bait, Array.Empty<uint>(), Array.Empty<(uint, int)>(), 0, null, Array.Empty<uint>(),
        Array.Empty<uint>(), HookSet.Unknown, Tug.Unknown, false, "None", SpearSize.Unknown, SpearSpeed.Unknown, 0, false, false, Array.Empty<uint>(), null);
}
