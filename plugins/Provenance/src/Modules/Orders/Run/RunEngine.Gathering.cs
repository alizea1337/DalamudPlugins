using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using Provenance.Core.Game;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;
using Provenance.Core.Workers;
using Provenance.Modules.Orders.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Orders.Run;

// The order run: the gathering stage, with crafting while the windows are closed.
internal sealed partial class RunEngine
{
    private void StartGatherOrCraft()
    {
        plans.Invalidate();
        var targets = GatherTargets.Build(ActivePlan, BagNq);
        if (targets.Count > 0) StartGathering(targets);
        else StartCrafting();
    }

    private void StartGathering(List<GatherTarget> targets)
    {
        Stage = RunStage.Gather;
        Targets = targets;
        landActiveSeconds = fishActiveSeconds = 0;
        lastGatherTick = DateTime.UtcNow;
        ResetWorkers();
        // From here on the stage ticks the fisher itself, also while it reels in.
        fishWindDownUntil = default;
        bagsAtStart = ExtrasCleanup.NormalCounts();

        // The crafter gets the whole order now, so it can work between timed nodes and fish windows.
        var jobs = CraftJobs();
        Crafter.Begin(jobs, betweenWindows: true);
        craftQueueBuilt = true;
        Crafter.RequestPause();

        workTargets = GathererTargets(targets);
        Gather.Begin(workTargets, GathererLeft, NeededCollectables, ReduceNow);
        // Reduced only from collectables the order wants as themselves: nothing would ever gather for it.
        if (targets.FirstOrDefault(t => t.Supply == Supply.Reduce && !reduceFor.ContainsValue(t)) is { ItemId: not 0 } orphan)
        {
            Stop(L($"Can't get {ItemName(orphan.ItemId)}: the collectables it's reduced from are on the order as themselves. Get it yourself."), true, now: true);
            return;
        }
        Fish.Begin(workTargets.Where(t => t.Supply == Supply.Fish), GathererLeft, NeededCollectables, OnUsedAsBait, ReduceNow, reduceFor.ContainsKey, CanRestock);
        fishBegun = true;
        landActiveSince = DateTime.UtcNow;
        UpdateFishWaits();
        // Whoever has work now starts; the other waits paused until the run hands over.
        var land = workTargets.Count(t => t.Supply != Supply.Fish);
        var fish = workTargets.Count - land;
        var (want, _) = WantedWorker();
        worker = want ?? (land > 0 ? Worker.Land : Worker.Fish);
        if (worker == Worker.Fish) Gather.Pause();
        else Fish.Pause();
        Headline = worker == Worker.Fish ? L("Fishing") : L("Gathering");

        var fishName = fish == 1 ? ItemName(workTargets.First(t => t.Supply == Supply.Fish).ItemId) : "";
        Add(fish == 0
                ? land == 1 ? L($"Gathering {land} item.") : L($"Gathering {land} items.")
                : land == 0
                    ? fish == 1 ? L($"Fishing for {fishName}.") : L($"Fishing for {fish} kinds of fish.")
                    : land == 1
                        ? fish == 1 ? L($"Gathering {land} item and fishing for {fishName}.") : L($"Gathering {land} item and fishing for {fish} kinds of fish.")
                        : fish == 1 ? L($"Gathering {land} items and fishing for {fishName}.") : L($"Gathering {land} items and fishing for {fish} kinds of fish."), false);
        LogReductionSources(targets);
    }

    private void TickGathering()
    {
        if (Gather.Failure is { } failure) { Stop(failure, true, now: true); return; }
        // Let the land worker observe the result of its accepted click before handing its targets to another worker.
        if (hosted && worker == Worker.Land && Gather.OpeningNode) { Detail = Gather.Status; return; }
        // The collectables for a reduction are in, but reducing them would take something else too: say what.
        if (((Gather.Waiting && Gather.ReduceBlocked is { } landBlocked ? landBlocked : null)
             ?? (!Fish.Running && Fish.ReduceBlocked is { } fishBlocked ? fishBlocked : null)) is { } blocked
            && reduceFor.Values.Any(t => Left(t) > 0))
        {
            {
                var reducing = string.Join(", ", reduceFor.Values.Where(t => Left(t) > 0).Select(t => ItemName(t.ItemId)).Distinct());
                Stop(L($"Can't reduce the collectables for {reducing}: {blocked}."), true, now: true);
            }
            return;
        }
        if (Fish.Failure is { } fishFailure) { Stop(fishFailure, true, now: true); return; }
        if (workerError is { } error) { workerError = null; Stop(error, true, now: true); return; }
        if (fisherStuck)
        {
            fisherStuck = false;
            Stop(L("The fisher couldn't reel in or close the spearfishing window; do that yourself, then start again."), true, now: true);
            return;
        }
        if (!Vnav.Available) { Stop(L("vnavmesh was unloaded."), true, now: true); return; }
        // Out of bait only a scrip exchange sells: buy more (earning the scrips first when short), then carry on.
        if (Fish.RestockBait is var restock and not 0 && !craftingBetween) { RestockAtExchange(restock); return; }

        UpdateFishWaits();
        CountActiveTime();

        if (cleaning)
        {
            cleanup.Tick();
            Headline = L("Throwing away extras");
            Detail = cleanup.Status;
            if (!cleanup.Done) return;
            cleaning = false;
            StartCrafting();
            return;
        }

        if (GatherTargets.AllDone(Targets, CountedAsGathered))
        {
            if (craftingBetween && Crafter.MidCraft) return; // let the craft finish first
            // The amount is in, but the fish on the line is landed and the rod comes in first.
            if (!craftingBetween && !FisherIn())
            {
                Headline = L("Finishing this catch");
                Detail = Fish.View is { Spear: true }
                    ? L("The order's amount is in; finishing this spearfishing node.")
                    : L("The order's amount is in; landing the fish on the line, then reeling in.");
                return;
            }
            // The amount is in, but a node is gathered to the end.
            if (!craftingBetween && Services.Condition[ConditionFlag.Gathering])
            {
                Headline = L("Finishing this node");
                Detail = L("The order's amount is in; gathering what's left on the node.");
                return;
            }
            // The amount came in with a reduction: let it finish and close its windows.
            if (!craftingBetween && (Gather.UpkeepBusy || Fish.UpkeepBusy))
            {
                Headline = L("Finishing the reduction");
                Detail = L("The order's amount is in; closing the aetherial reduction.");
                return;
            }
            Core.Workers.Gathering.Upkeep.CloseReductionWindows();
            // The fisher's by-catch tally is read before it stops.
            var byCatch = !hosted && fishBegun ? ByCatchToDiscard().ToList() : new List<(uint, int)>();
            Gather.Pause();
            Gather.Stop();
            StopFisher();
            CancelNodeTrip();
            LearnRates();
            NextWindow = null;
            Add(workTargets.All(t => t.Supply == Supply.Fish) ? L("Fishing done.")
                : workTargets.Any(t => t.Supply == Supply.Fish) ? L("Gathering and fishing done.") : L("Gathering done."), false);
            if (usedAsBait.Count > 0)
                {
                var bait = string.Join(", ", usedAsBait.Select(kv => $"{kv.Value}× {ItemName(kv.Key)}"));
                Add(L($"Caught and used as bait along the way: {bait}."), false);
            }
            fishWaits.Clear();
            // While earning scrips the extras stay: they become more collectables. By-catch goes either way.
            var extras = !hosted && Settings.DiscardExtras && !scripPhase ? TargetExtras() : new List<(uint, int)>();
            cleanup.Begin(extras, byCatch);
            if (!cleanup.Done)
            {
                cleaning = true;
                Headline = L("Throwing away extras");
                return;
            }
            StartCrafting();
            return;
        }

        if (craftingBetween)
        {
            TickCraftingBetween();
            return;
        }
        if (placeBetween)
        {
            // Paused or stopped on the way: drop the trip, the handling below takes over.
            if (Phase != RunPhase.Running) { Home.Cancel(); placeBetween = false; }
            else { TickPlaceBetween(); return; }
        }

        var busy = Services.Condition[ConditionFlag.Gathering] || Services.Condition[ConditionFlag.ExecutingGatheringAction]
                   || Services.Condition[ConditionFlag.Fishing] || (worker == Worker.Fish ? Fish.Busy : UpkeepOpen);
        WatchStrayNode();
        switch (Phase)
        {
            case RunPhase.Pausing when busy:
                // The node is gathered to the end; the fisher lands its catch and reels in.
                if (worker == Worker.Fish) FisherIn();
                return;
            case RunPhase.Pausing:
                CancelNodeTrip();
                Gather.Pause();
                Fish.Pause();
                switchingTo = null;
                handoverAt = default;
                Phase = RunPhase.Paused;
                Headline = L("Paused");
                Detail = L("Resume to carry on.");
                Add(L("Paused."), false);
                return;
            case RunPhase.Running:
                break;
            default:
                return;
        }

        var decision = Decide();
        NextWindow = decision.NextWindow;
        if (decision.Mode == GatherMode.Gather) Crafter.AllowDeferredJobs();
        if (StuckOnUnreachable()) return;
        var (want, work) = WantedWorker();
        if (TickSwitch(want, busy)) return;
        KeepWorkerGoing();
        if (TickNodeTrip(decision, busy)) return;
        if (decision.Mode == GatherMode.CraftMeanwhile && !work && !busy && !Fish.Busy)
        {
            // Crafting meanwhile never happens out in the field, where monsters attack: at a crafting place when there's
            // time to go there and back, here when it's safe already, else by an aetheryte in the next node's zone.
            var next = decision.NextWindow ?? TimeSpan.Zero;
            if (MeanwhilePlace(next) is { } place && Home.BeginSpot(place, p => p.CraftHere))
            {
                placeBetweenId = place.Id;
                GoCraftAt(PlaceWords.Describe(place), next);
                return;
            }
            if (SafeHere())
            {
                StartCraftingBetween(next);
                return;
            }
            if (next >= SafeTripWait && SafePlace() is { } safe && Home.BeginSpot(safe))
            {
                placeBetweenId = 0;
                GoCraftAt(safe.Zone, next);
                return;
            }
            if (!safeWaitSaid)
            {
                safeWaitSaid = true;
                Add(L($"The next window opens in {Short(next)}: too soon to go somewhere safe from monsters to craft, so waiting here."), false);
            }
        }

        if (worker == Worker.Fish)
        {
            Detail = Fish.Status;
            Headline = FishingHeadline();
            return;
        }
        Detail = Gather.Status;
        Headline = decision.Mode == GatherMode.Wait || Gather.Waiting ? WaitingHeadline() : L("Gathering");
    }

    private void TickCraftingBetween()
    {
        var decision = Decide();
        NextWindow = decision.NextWindow;
        Detail = Crafter.Status;

        if (Crafter.Failure is { } failure) { Stop(failure, true, now: true); return; }
        if (Crafter.Finished) { if (Phase == RunPhase.Running) HandBackToGathering(log: true); return; }

        if (Crafter.IsPaused)
        {
            if (Phase == RunPhase.Stopping) { Stop(pendingStop ?? "Stopped.", pendingStopProblem, now: true); return; }
            if (Phase == RunPhase.Pausing) { Phase = RunPhase.Paused; Headline = L("Paused"); Detail = L("Resume to carry on."); Add(L("Paused."), false); return; }
            if (yielding) { HandBackToGathering(log: true); return; }
        }

        if (Phase != RunPhase.Running || yielding) return;
        // The fisher wants to be at the water early (its lead, the predators for Fisher's Intuition).
        var fishCalls = Fish.HasWorkNow;
        if (decision.Mode != GatherMode.CraftMeanwhile || fishCalls || Crafter.WaitingForReadyRecipe || Crafter.Finished)
        {
            yielding = true;
            Crafter.RequestYield();
            var backToFish = fishCalls && (DueFish() != null || !LandWorkByTargets());
            Headline = Crafter.MidCraft
                ? backToFish ? L("Back to fishing after this craft") : L("Back to gathering after this craft")
                : backToFish ? L("Back to fishing") : L("Back to gathering");
            return;
        }
        Headline = CraftingWhile();
    }

    /// <summary>Back from crafting between windows (or a pause, a duty, a knock-out): whoever has work carries on.</summary>
    private void HandBackToGathering(bool log)
    {
        if (placeBetween) { Home.Cancel(); placeBetween = false; }
        craftingBetween = false;
        yielding = false;
        var (want, _) = WantedWorker();
        var next = want ?? worker;
        Activate(next);
        Headline = next == Worker.Fish ? L("Fishing") : L("Gathering");
        if (log) Add(next == Worker.Fish ? L("Back to fishing.") : L("Back to gathering for the timed nodes."), false);
    }

    private GatherDecision Decide()
    {
        var catalog = core.Plans.Catalog!;
        // Targets neither worker can get don't hold the stage in gathering (their worker reports them).
        var targets = workTargets.Select(t => new ScheduledTarget(t.ItemId,
            t.Supply == Supply.Fish ? Supply.Fish : Timed(t) ? Supply.GatherTimed : Supply.Gather,
            Reachable(t) ? WorkLeft(t) : 0, Timed(t) ? catalog.TimedMask(t.ItemId) : 0,
            t.Supply == Supply.Fish ? FishWait(t.ItemId) : null));
        var allowed = Settings.CraftWhileWaiting && Crafter.HasReadyWork();
        return Interleave.Decide(targets, DateTimeOffset.UtcNow, TimeSpan.FromMinutes(Settings.TimedLeadMinutes), allowed);
    }

    private bool Reachable(GatherTarget t)
        => t.Supply switch
        {
            Supply.Fish => !Fish.Unreachable.Contains(t.ItemId),
            // An item from reduction: any of its collectables that a worker can still get.
            Supply.Reduce => workTargets.Any(w => reduceFor.TryGetValue(w.ItemId, out var r) && r.ItemId == t.ItemId && Reachable(w)),
            _ => !Gather.Unreachable.Contains(t.ItemId),
        };

    /// <summary>
    /// The fisher put a fish it caught back in the water as bait (mooch, swimbait). Only tallied for the
    /// log: unlike materials a craft used, such a fish never reaches the order, so it doesn't count as
    /// gathered. The target's count goes back up and the fisher catches another one; counting it here
    /// would leave the order short and the extras cleanup would throw the order's own fish away.
    /// </summary>
    private void OnUsedAsBait(uint itemId, int amount)
    {
        if (amount > 0) usedAsBait[itemId] = usedAsBait.GetValueOrDefault(itemId) + amount;
    }

    /// <summary>Everything still needed is something neither worker can get: the run stops (after a moment, so a worker can say why first).</summary>
    private bool StuckOnUnreachable()
    {
        var left = Targets.Where(t => Left(t) > 0).ToList();
        if (left.Count == 0 || left.Any(Reachable))
        {
            onlyUnreachableSince = null;
            return false;
        }
        onlyUnreachableSince ??= DateTime.UtcNow;
        if (DateTime.UtcNow - onlyUnreachableSince < TimeSpan.FromSeconds(10)) return false;
        var leftNames = string.Join(", ", left.Select(t => ItemName(t.ItemId)));
        Stop(left.Count == 1 ? L($"Nothing left that the run can get: {leftNames}. Get it yourself, then start again.") : L($"Nothing left that the run can get: {leftNames}. Get them yourself, then start again."), true, now: true);
        return true;
    }
}
