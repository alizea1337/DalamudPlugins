using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using Provenance.Core.Game;
using Provenance.Core.Logic.Gathering;
using Provenance.Core.Logic.Inventory;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;
using Provenance.Core.Logic.Scrips;
using Provenance.Core.Workers;
using Provenance.Modules.Orders.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Orders.Run;

// The order run: the gathering stage, with crafting while the windows are closed.
internal sealed partial class RunEngine
{
    private readonly ScripBagWait scripBagWait = new();

    private void StartGatherOrCraft()
    {
        if (scripPhase && !Core.Data.Stock.BagsReady(verifyCollectables: true))
        {
            Stage = RunStage.CheckBags;
            Headline = L("Waiting for your bags to load");
            Detail = "";
            return;
        }
        if (!LogMaterialsReady()) return;
        if (ScripFishingDisabled) { PlanAgainForNewSettings(); return; }
        plans.Rebuild();
        TakeAmounts();
        var bothQualities = plans.LogStock != null || !hosted && !scripPhase && ActivePlan.CraftSteps.Count > 0;
        gathered = new GatherStock(BagNq, bothQualities ? id => GameState.BagCount(id, true) : null);
        var targets = GatherTargets.Build(ActivePlan, gathered.AtDispatch);
        gatheringTally = !hosted && !scripPhase && Services.PlayerState.IsLoaded && Services.PlayerState.ContentId != 0
            ? new(plans.Order, Services.PlayerState.ContentId, plans.CountFinishedTargets ? Array.Empty<GatherTarget>() : targets)
            : null;
        Gather.ObserveGatheringSlot = gatheringTally != null ? ObserveSlot : null;
        Targets = targets;
        BeginScripGathering();
        if (NoRoomForScripRound())
        {
            Stop(L("No room in your bags for collectables: each takes a slot of its own. Free up some slots, then start again."), true, now: true);
            return;
        }
        if (targets.Any(t => Left(t) > 0)) StartGathering(targets);
        else
        {
            SayScripRoundEnd();
            StartCrafting();
        }
    }

    private void StartGathering(List<GatherTarget> targets)
    {
        Stage = RunStage.Gather;
        landActiveSeconds = fishActiveSeconds = 0;
        lastGatherTick = DateTime.UtcNow;
        ResetWorkers();
        // From here on the stage ticks the fisher itself, also while it reels in.
        fishWindDownUntil = default;
        bagsAtStart = ExtrasCleanup.NormalCounts();

        // The crafter gets the whole order now, so it can work between timed nodes and fish windows.
        var jobs = CraftJobs();
        BeginCrafts(jobs, betweenWindows: true);
        craftQueueBuilt = true;
        Crafter.RequestPause();

        workTargets = GathererTargets(targets);
        Gather.Begin(workTargets, GathererLeft, NeededCollectables, ReduceNow);
        Gather.NextTimedWindow = NextTimedWindow;
        Gather.ZoneAfterwards = CraftingZone;
        // Reduced only from collectables the order wants as themselves: nothing would ever gather for it.
        if (targets.FirstOrDefault(t => t.Supply == Supply.Reduce && !reduceFor.ContainsValue(t)) is { ItemId: not 0 } orphan)
        {
            Stop(L($"Can't get {ItemName(orphan.ItemId)}: the collectables it's reduced from are on the order as themselves. Get it yourself."), true, now: true);
            return;
        }
        // Reduction takes every collectable it lists: nothing is gathered for one that would take the player's own too.
        var blocked = reduceFor.Where(kv => Left(kv.Value) > 0 && playersCollectables?.Invoke(kv.Key) > 0).ToList();
        if (blocked.Count > 0)
        {
            FailedItems = blocked.Select(kv => kv.Value.ItemId).Distinct().ToArray();
            Stop(L($"Can't reduce the collectables for {string.Join(", ", FailedItems.Select(ItemName))}: the bags also hold {ItemName(blocked[0].Key)} from before this run. Put it away first."), true, now: true);
            return;
        }
        var fishMinimums = plans.ScripTasks.Where(t => scripPhase && t.Option.ClassJobId == Core.Data.FishAccess.Fisher)
            .GroupBy(t => t.Option.ItemId).ToDictionary(g => g.Key, g => g.Max(t => t.Option.LowCollectability));
        Fish.Begin(workTargets.Where(t => t.Supply == Supply.Fish), GathererLeft, NeededCollectables, OnUsedAsBait, ReduceNow,
            id => reduceFor.ContainsKey(id) || fishMinimums.ContainsKey(id), CanRestock,
            minimumCollectability: fishMinimums.Count == 0 ? null : id => fishMinimums.GetValueOrDefault(id));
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

    private void TickGathering(int free)
    {
        if (Gather.Failure is { } failure)
        {
            // Nothing still needed can be reached: a batch leaves out only the entries that need it. Other failures
            // (no gearset, a ticket, a trip) belong to the run, so FailedItems stays empty for them.
            var failed = Gather.FailedItems;
            var lost = GatherTargets.Lost(failed, workTargets, reduceFor, Reachable);
            // A fish reduced to the same may still bring what the gatherer couldn't: with nothing else to gather, the fisher goes on for it.
            if (failed.Count == 0 || lost.Count > 0 || workTargets.Any(t => t.Supply != Supply.Fish && WorkLeft(t) > 0 && !failed.Contains(t.ItemId)))
            {
                FailedItems = lost.Count > 0 ? lost : GatherTargets.Results(failed, reduceFor);
                Stop(failure, true, now: true);
                return;
            }
        }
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
        if (Fish.Failure is { } fishFailure)
        {
            // Not after an error that ended the fisher's ticks: the stop's own wind-down has its time limit then.
            if (hosted && workerError == null)
            {
                // The rod and the spearfishing window are put away first, which the fisher has a time limit for: nothing else starts beside them.
                if (!Fish.Idle)
                {
                    Headline = L("Reeling in");
                    Detail = fishFailure;
                    return;
                }
                windDownNeedsReview |= Fish.GearOut;
            }
            // The rest can still be had: a batch leaves out only the entries that need the fisher, which is all of them once the gatherer has given up.
            FailedItems = Targets.Where(t => Left(t) > 0 && (Gather.Failure != null || !Reachable(t) || GatherTargets.NeedsFisher(t, workTargets, reduceFor)))
                .Select(t => t.ItemId).ToArray();
            Stop(fishFailure, true, now: true);
            return;
        }
        if (workerError is { } error) { workerError = null; Stop(error, true, now: true); return; }
        if (fisherStuck)
        {
            fisherStuck = false;
            Stop(L("The fisher couldn't reel in or close the spearfishing window; do that yourself, then start again."), true, now: true);
            return;
        }
        // Out of bait only a scrip exchange sells: buy more (earning the scrips first when short), then carry on.
        if (Fish.RestockBait is var restock and not 0 && !craftingBetween) { RestockAtExchange(restock); return; }

        UpdateFishWaits();
        CountActiveTime();

        // Held by a pause: what is left to throw away waits for Resume, and the trip to the crafting place with it.
        if (Interleave.MayCleanUp(cleaning, Phase == RunPhase.Running))
        {
            cleanup.Tick();
            Headline = L("Throwing away extras");
            Detail = cleanup.Status;
            if (!cleanup.Done) return;
            cleaning = false;
            StartCrafting();
            return;
        }

        // A pending stop or pause must reach TickCraftingBetween, or the pause below, before StartCrafting can set off or
        // resume the queue.
        if (Interleave.MayFinishGathering(Targets.All(t => Left(t) == 0), Phase == RunPhase.Running))
        {
            if (craftingBetween && Crafter.FinalRepairPending) return;
            SayScripRoundEnd();
            if (craftingBetween && (Crafter.MidCraft || Crafter.ExtractingMateria)) return; // let the active craft or extraction finish first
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
                   || Services.Condition[ConditionFlag.Fishing] || (worker == Worker.Fish ? Fish.Busy : Gather.UpkeepBusy || UpkeepOpen);
        WatchStrayNode();
        switch (Phase)
        {
            case RunPhase.Pausing when busy || worker == Worker.Land && LandWorkInProgress:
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

        if (TryMakeRoom(free, busy)) return;
        var decision = Decide();
        NextWindow = decision.NextWindow;
        if (decision.Mode == GatherMode.Gather) Crafter.AllowDeferredJobs();
        if (StuckOnUnreachable()) return;
        SayScripKindChange();
        var (want, work) = WantedWorker();
        if (TickSwitch(want, busy)) return;
        KeepWorkerGoing();
        if (WindowHandBackDue(decision, work || busy || Fish.Busy || Fish.HasWorkNow)) { HandBackForWindow(decision.NextWindow!.Value); return; }
        if (ScripTurnInEarlyDue(decision, work || busy || Fish.Busy || Fish.HasWorkNow)) { TurnInEarly(decision.NextWindow!.Value); return; }
        if (tripSpot == null && TickBetweenWindows(decision, work || busy || Fish.Busy || Fish.HasWorkNow)) return;
        if (TickNodeTrip(decision, busy)) return;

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
        // About to hand the character back to the expedition: no "back to gathering" line just before it.
        var announce = !WindowHandBackDue(decision, WantedWorker().Work || Fish.Busy || Fish.HasWorkNow);
        // The log can finish closing just as the player asks to pause.
        if (Crafter.Finished || Crafter.IsPaused)
        {
            if (Phase == RunPhase.Stopping) { Stop(pendingStop ?? L("Stopped."), pendingStopProblem, now: true); return; }
            if (Phase == RunPhase.Pausing) { Phase = RunPhase.Paused; Headline = L("Paused"); Detail = L("Resume to carry on."); Add(L("Paused."), false); return; }
            if (Crafter.Finished || yielding)
            {
                if (Phase == RunPhase.Running) HandBackToGathering(announce, interrupted: decision.Mode == GatherMode.Gather);
                return;
            }
        }

        if (Phase != RunPhase.Running || yielding) return;
        // The fisher wants to be at the water early (its lead, the predators for Fisher's Intuition).
        var fishCalls = Fish.HasWorkNow;
        if (decision.YieldCrafting(Crafter.CraftsTotal - Crafter.CraftsDone, Crafter.SynthesisUnderWay,
                fishCalls, Crafter.WaitingForReadyRecipe, Settings.CraftWhileWaiting))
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

    /// <summary>
    /// A run for an expedition that asked for it, with only closed timed nodes left and the next one opening well beyond
    /// the lead: it hands the character back rather than stand there (the expedition works on other entries meanwhile).
    /// </summary>
    private bool WindowHandBackDue(GatherDecision decision, bool workNow, bool standing = false)
        => hosted && HandBackForWindows && tripSpot == null && Phase == RunPhase.Running
           && HostedWait.ShouldHandBack(decision, workNow, HandBackLead(decision.NextWindow.GetValueOrDefault()), standing);

    private TimeSpan HandBackLead(TimeSpan next)
        => HostedWait.LeadBefore(next, WindowLead, fishWaits.Where(f => f.Value is { } w && w != TimeSpan.MaxValue && !Fish.Unreachable.Contains(f.Key))
            .Select(f => (f.Value!.Value, Fish.LeadFor(f.Key))));

    /// <summary>
    /// A scrip round with only closed timed nodes left, the next one opening well beyond the lead, and enough gathered to
    /// buy something with the scrips at hand: turned in early (see <see cref="ScripWait"/>).
    /// </summary>
    private bool ScripTurnInEarlyDue(GatherDecision decision, bool workNow)
    {
        if (!scripPhase || tripSpot != null || Phase != RunPhase.Running) return false;
        var lead = TimeSpan.FromMinutes(Settings.TimedLeadMinutes);
        // The mode and the wait first: the scrips and prices are only looked at while there is nothing else to do.
        if (!ScripWait.LongWait(decision, workNow, lead)) return false;
        // Gathered rounds only: a crafted one would go without crafting the materials it gathered.
        return plans.ScripPools.Any(p => p.Kinds.All(k => !k.Option.Crafted) && ScripWait.TurnInEarly(decision, workNow, lead, Core.Logic.Scrips.ScripPool.Earned(p, ScripBags),
            GameState.CurrencyCount(p.Currency), plans.CheapestScripBuy(p.Currency)));
    }

    private void TurnInEarly(TimeSpan wait)
    {
        // It earned scrips and buys with them: progress, like a round the bags cut short.
        scripCutShort = true;
        Add(L($"Every node left is closed (the next opens in {Core.Logic.Estimating.Estimator.Describe(wait)}); turning in what's gathered to buy with it meanwhile."), false);
        StartTurnIn();
    }

    private void HandBackForWindow(TimeSpan wait)
    {
        // The opening as a time, not a wait: the expedition may only look at it a while later.
        var opensAt = DateTimeOffset.UtcNow + wait;
        var dropped = GatherTargets.Results(Gather.Dropped, reduceFor);
        var open = Targets.Where(t => Left(t) > 0).DistinctBy(t => t.ItemId).ToLookup(t => !Reachable(t) && dropped.Contains(t.ItemId), t => t.ItemId);
        WindowHandBack = new(opensAt, open[false].ToList(), HandBackLead(wait)) { UsedUp = open[true].ToList() };
        var opens = opensAt.LocalDateTime.ToString("g", Provenance.Core.Logic.Text.Loc.Culture);
        StopRun(L($"Only closed timed nodes left; the next opens at {opens} local time. Handing back to the expedition meanwhile."), problem: false, now: false, handBack: true);
    }

    /// <summary>Back from crafting between windows (or a pause, a duty, a knock-out): whoever has work carries on.</summary>
    private void HandBackToGathering(bool log, bool interrupted = false)
    {
        logCraftPlace?.Reset();
        logTrip = null;
        var forSpace = orderSpace.Active;
        orderSpace.End(interrupted);
        if (placeBetween) { Home.Cancel(); placeBetween = false; }
        tripGear.Reset();
        craftingBetween = false;
        yielding = false;
        var (want, _) = WantedWorker();
        var next = want ?? worker;
        Activate(next);
        Headline = next == Worker.Fish ? L("Fishing") : L("Gathering");
        if (log) Add(next == Worker.Fish ? L("Back to fishing.") : forSpace ? L("Back to gathering.") : L("Back to gathering for the timed nodes."), false);
    }

    private GatherDecision Decide()
    {
        var catalog = core.Plans.Catalog!;
        var now = GameState.ScheduleNow;
        var free = orderSpace.Active ? Core.Data.Stock.FreeSlots() : 0;
        var allowed = !orderSpace.Active && Settings.CraftWhileWaiting && Crafter.HasReadyWork();
        return Interleave.Decide(workTargets.Select(Schedule), now, GatheringLead, allowed, orderSpace.Active);

        // Targets neither worker can get don't hold the stage in gathering (their worker reports them).
        ScheduledTarget Schedule(GatherTarget t)
        {
            var id = t.ItemId;
            var left = Reachable(t) ? WorkLeft(t) : 0;
            var timed = Timed(t);
            var fish = t.Supply == Supply.Fish;
            var wait = fish ? FishWait(id) : timed ? LandWait(id, now) ?? TimeSpan.MaxValue : (TimeSpan?)null;
            if (orderSpace.Active && fish && wait <= Fish.LeadFor(id)) wait = TimeSpan.Zero;
            // Both qualities share the count; an HQ result or a by-catch fish may still open a stack of its own.
            var hq = GameState.BagCount(id, true);
            var fits = orderSpace.Active && wait != null && left > 0
                && InventorySpace.WindowFits(left, new(GameState.BagCount(id, false) + hq, hq, Core.Data.Stock.StackLimit(id)), free, MinFreeSlots,
                    (MayComeHq(id) ? 1 : 0) + (fish ? 1 : 0));
            return new(id, fish ? Supply.Fish : timed ? Supply.GatherTimed : Supply.Gather,
                left, timed ? catalog.TimedMask(id) : 0, wait, fits, Resting: !timed && !fish && Gather.Resting(id));
        }
    }

    /// <summary>The timed item still to gather whose window opens first among those <paramref name="counts"/> (open now: zero), for the gatherer's GP reserve; null when none.</summary>
    private (uint ItemId, TimeSpan OpensIn)? NextTimedWindow(Func<uint, bool> counts)
    {
        var now = GameState.ScheduleNow;
        var windows = new List<(uint, TimeSpan)>();
        foreach (var t in workTargets)
            if (Timed(t) && Reachable(t) && WorkLeft(t) > 0 && LandWait(t.ItemId, now) is { } wait) windows.Add((t.ItemId, wait));
        return TimedGpReserve.Earliest(windows, counts);
    }

    private bool Reachable(GatherTarget t)
        => t.Supply switch
        {
            Supply.Fish => !Fish.Unreachable.Contains(t.ItemId),
            // An item from reduction: any of its collectables that a worker can still get.
            Supply.Reduce => workTargets.Any(w => reduceFor.TryGetValue(w.ItemId, out var r) && r.ItemId == t.ItemId && Reachable(w)),
            _ => Gather.Failure == null && !Gather.Unreachable.Contains(t.ItemId),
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
        var c = Services.Condition;
        if (!Interleave.MayGiveUp(DateTime.UtcNow - onlyUnreachableSince.Value,
                Gather.OpeningNode || c[ConditionFlag.Gathering] || c[ConditionFlag.ExecutingGatheringAction] || c[ConditionFlag.Fishing])) return false;
        var leftNames = string.Join(", ", left.Select(t => ItemName(t.ItemId)));
        FailedItems = left.Select(t => t.ItemId).ToArray();
        Stop(left.Count == 1 ? L($"Nothing left that the run can get: {leftNames}. Get it yourself, then start again.") : L($"Nothing left that the run can get: {leftNames}. Get them yourself, then start again."), true, now: true);
        return true;
    }
}
