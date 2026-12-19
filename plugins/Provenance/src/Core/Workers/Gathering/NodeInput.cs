using System;
using System.Collections.Generic;
using Provenance.Core.Game;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Gathering;

namespace Provenance.Core.Workers.Gathering;

/// <summary>
/// The yield planner's input for a slot of the open gathering window: the player's level, GP and live stats, the
/// slot's yield and boon chance before the buffs already on, the actions learned. Shared by the order run's gatherer
/// and the stellar missions' (framework thread).
/// </summary>
internal static class NodeInput
{
    /// <summary>
    /// A typical timed node of an item, with the player's GP full: what the planner would pick for it before its window
    /// opens (the node's own yield, integrity and boon chance aren't known yet, so a plain 4-integrity node stands in).
    /// </summary>
    public static GatherSolverInput TimedAhead((int Gathering, int Perception) baseStats, bool isCrystal)
    {
        var p = Services.Objects.LocalPlayer!;
        var job = GameState.CurrentJob;
        var level = GameState.JobLevel(job);
        var stats = GameState.LiveStats(Discipline.Land);
        const int integrity = 4;
        return new GatherSolverInput
        {
            PlayerLevel = level,
            MaxGp = (int)p.MaxGp,
            Gp = (int)p.MaxGp,
            MaxIntegrity = integrity,
            Integrity = integrity,
            Yield = 1,
            BoonChance = GatherActions.BaseBoonChance(stats[1], baseStats.Perception),
            BountifulYield = GatherActions.BountifulBonus(stats[0], baseStats.Gathering, job),
            IsCrystal = isCrystal,
            RegularNode = false,
            GpRegenPerHit = level >= 80 ? 6 : 5,
            Learned = GatherActions.LearnedForSolver(level, job),
        };
    }

    /// <param name="baseStats">The item's base Gathering and Perception (Bountiful's bonus and the boon chance scale against them).</param>
    public static GatherSolverInput For(GatherSlot slot, GatheringWindow window, bool timedNode, (int Gathering, int Perception) baseStats, bool isCrystal)
    {
        var p = Services.Objects.LocalPlayer!;
        var job = GameState.CurrentJob;
        var level = GameState.JobLevel(job);
        var stats = GameState.LiveStats(Discipline.Land);
        var bountiful = GatherActions.BountifulBonus(stats[0], baseStats.Gathering, job);
        var active = new HashSet<GatherAction>();
        foreach (var a in new[] { GatherAction.TwelvesBounty, GatherAction.Bountiful, GatherAction.Yield1, GatherAction.Yield2, GatherAction.GivingLand,
                     GatherAction.Gift1, GatherAction.Gift2, GatherAction.Tidings })
            if (GatherActions.HasStatus(GatherActions.Status(a))) active.Add(a);
        var bountifulOn = GatherActions.HasStatus(GatherActions.BountifulIIStatus) || active.Contains(GatherAction.Bountiful);
        if (bountifulOn) active.Add(GatherAction.Bountiful);
        return new GatherSolverInput
        {
            PlayerLevel = level,
            MaxGp = (int)p.MaxGp,
            Gp = (int)p.CurrentGp,
            MaxIntegrity = window.MaxIntegrity,
            Integrity = window.Integrity,
            Yield = slot.Yield - (bountifulOn ? bountiful : 0) + (slot.GivingLand ? 20 : 0) - (slot.Bonus ? 1 : 0),
            BoonChance = Math.Max(0, slot.BoonChance),
            BaseBoonChance = slot.BoonChance > 0 ? GatherActions.BaseBoonChance(stats[1], baseStats.Perception) : 0,
            BoonYield = active.Contains(GatherAction.Tidings) ? 2 : 1,
            BountifulYield = bountiful,
            IsCrystal = isCrystal,
            IsRare = slot.Rare,
            RegularNode = !timedNode,
            GpRegenPerHit = level >= 80 ? 6 : 5,
            GpRegenPerTick = level >= 83 ? 8 : level >= 80 ? 7 : 6,
            GivingLandCooldown = GatherActions.GivingLandCooldown(job),
            Learned = GatherActions.LearnedForSolver(level, job),
            Active = active,
        };
    }
}
