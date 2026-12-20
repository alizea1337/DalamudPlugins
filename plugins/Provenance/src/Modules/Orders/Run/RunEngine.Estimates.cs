using System;
using System.Collections.Generic;
using System.Linq;
using ECommons;
using Provenance.Core.Game;
using Provenance.Core.Logic.Estimating;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;
using Provenance.Core.Workers;

namespace Provenance.Modules.Orders.Run;

// The order run: the time left, and the rates learned from a run.
internal sealed partial class RunEngine
{
    /// <summary>
    /// Learns the gathering rate from time spent gathering on land, and the fishing rate from time spent
    /// rod fishing (waiting for a window or GP left out). Collectables and spearfishing go at their own pace.
    /// </summary>
    private void LearnRates()
    {
        var t = core.Config.Timings;
        var changed = false;
        var land = Targets.Where(x => x.Supply != Supply.Fish).ToList();
        var gathered = land.Sum(x => x.Remaining - x.PreviouslyGathered);
        if (landActiveSeconds >= 60 && gathered >= 10 && !land.Any(x => GameState.GatheredAsCollectable(x.ItemId)))
        {
            t.GatheredPerMinute = Math.Clamp(Timings.Blend(t.GatheredPerMinute, gathered / (landActiveSeconds / 60)), 1, 120);
            changed = true;
        }
        var catalog = core.Plans.Catalog;
        var caught = Targets.Where(x => x.Supply == Supply.Fish && catalog?.Gather.Fish(x.ItemId) is { Spear: false }).Sum(x => x.Remaining);
        if (fishActiveSeconds >= 120 && caught >= 3)
        {
            t.FishPerMinute = Math.Clamp(Timings.Blend(t.FishPerMinute, caught / (fishActiveSeconds / 60)), 0.1, 20);
            changed = true;
        }
        if (changed) core.Config.Save();
    }

    /// <summary>Estimated time until the run is done, or null when not running.</summary>
    public TimeSpan? TimeLeft()
    {
        if (!Active) return null;
        var plans = core.Plans;
        var crafting = TimeSpan.Zero;
        if (Crafter.Current is { } cur) crafting += plans.PerCraft(cur.Recipe, cur.Hq) * Math.Max(0, cur.Crafts - Crafter.DoneThisRecipe);
        foreach (var job in Crafter.Upcoming) crafting += plans.PerCraft(job.Recipe, job.Hq) * job.Crafts;
        if (Stage == RunStage.Craft || !Crafter.Started) return Stage == RunStage.Craft ? crafting : crafting + plans.Estimate.Crafting;
        var t = core.Config.Timings;
        var gather = Targets.Where(x => x.Supply != Supply.Fish).ToList();
        var left = gather.Where(x => !GameState.GatheredAsCollectable(x.ItemId)).Sum(Left);
        var fish = Targets.Where(x => x.Supply == Supply.Fish).Sum(Left);
        // Collectables go by node visits, with the wait for GP before the regular ones.
        var collect = gather.Where(x => GameState.GatheredAsCollectable(x.ItemId)).ToList();
        var visits = CollectableVisits(collect, t);
        var gpWait = CollectableGpWait(CollectableVisits(collect.Where(x => x.Supply == Supply.Gather), t), t);
        // Only closed timed nodes and fish windows left: the wait for the next window comes on top.
        var wait = NextWindow is { } w && w > TimeSpan.Zero ? w : TimeSpan.Zero;
        var gathering = TimeSpan.FromMinutes(left / Math.Max(0.1, t.GatheredPerMinute) + fish / Math.Max(0.05, t.FishPerMinute))
                        + TimeSpan.FromSeconds(visits * t.SecondsPerCollectableVisit) + gpWait + wait;
        // Fish that only bite at some hours or in some weather can't be in before their window (plus their catches).
        var windows = fishWindowsEnd - DateTime.UtcNow;
        if (windows > gathering) gathering = windows;
        return gathering + crafting;
    }

    /// <summary>
    /// Node visits for collectables still to gather. The kinds of one scrip round each read what pays the whole rest on
    /// its own, and the round gathers whichever it can: the quickest of them, not all of them added up.
    /// </summary>
    private int CollectableVisits(IEnumerable<GatherTarget> collect, Timings t)
    {
        var visits = 0;
        var rounds = new Dictionary<Core.Logic.Scrips.ScripPool, int>(ReferenceEqualityComparer.Instance);
        foreach (var x in collect)
        {
            var v = Estimator.Visits(Left(x), t);
            if (PoolOf(x.ItemId) is not { } pool) visits += v;
            else rounds[pool] = rounds.TryGetValue(pool, out var least) ? Math.Min(least, v) : v;
        }
        return visits + rounds.Values.Sum();
    }

    /// <summary>Waiting for GP before the collectable nodes still to visit, from the GP there is now.</summary>
    private TimeSpan CollectableGpWait(int visits, Timings t)
    {
        if (visits == 0 || !Settings.WaitForCollectableGp) return TimeSpan.Zero;
        var job = GameState.CurrentJob;
        var gatherer = job is 16 or 17;
        var p = Services.Objects.LocalPlayer;
        var maxGp = gatherer && p != null ? (int)p.MaxGp
            : new uint[] { 16, 17 }.Max(j => core.Plans.Profile?.Job(j) is { Stats.Length: >= 3 } js ? js.Stats[2] : 0);
        if (maxGp <= 0) maxGp = Core.Logic.Gathering.CollectableRotation.FullRotationGp;
        // A collectable node open right now counts as a normal visit, from the GP it was opened with.
        var gp = Gather.VisitStartGp is { } opened ? (int)opened : gatherer && p != null ? (int)p.CurrentGp : maxGp;
        var cordials = Settings.UseCordials ? Cordials.InBags() : new List<Core.Logic.Gathering.Cordial>();
        var readyIn = Settings.UseCordials ? Cordials.SecondsUntilReady() : 0;
        // The level of the gatherer that does the collectables (the higher of the two when neither is out).
        var level = gatherer ? GameState.JobLevel(job) : Math.Max(GameState.JobLevel(16), GameState.JobLevel(17));
        return Core.Logic.Gathering.GpBudget.Simulate(visits, gp, maxGp, cordials, (int)t.GpPerCollectableVisit, t.SecondsPerCollectableVisit,
            t.SecondsInCollectableNode, readyIn, Core.Logic.Gathering.GpBudget.RegenPerSecondAt(level)).Wait;
    }

    /// <summary>Time the active worker really works (not paused, waiting for a window or for GP, crafting or handing over).</summary>
    private void CountActiveTime()
    {
        var now = DateTime.UtcNow;
        // Capped: checks pause while knocked out or in a duty, and that time isn't gathering.
        var seconds = Math.Min(2, (now - lastGatherTick).TotalSeconds);
        lastGatherTick = now;
        if (Phase != RunPhase.Running || craftingBetween || cleaning || switchingTo != null) return;
        if (worker == Worker.Land)
        {
            if (tripSpot == null && Gather.Running && !Gather.Waiting && !Gather.WaitingForGp) landActiveSeconds += seconds;
            return;
        }
        // Rod fishing only; standing at the water before the window opens (the fish's, or that of a fish Fisher's
        // Intuition needs) or holding back the last of those isn't fishing time.
        if (Fish.Waiting || Fish.WaitingForGp || Fish.WaitingForWindow || Fish.View is not { Spear: false, Fish: not 0 } view) return;
        if (FishWait(view.Fish) is not { } wait || wait == TimeSpan.Zero) fishActiveSeconds += seconds;
    }
}
