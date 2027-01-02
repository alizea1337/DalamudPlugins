using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Game;
using Provenance.Core.Game;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Run;
using Provenance.Core.Logic.SavedPlaces;
using Step = Provenance.Core.Logic.Run.RetainerStep;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Workers;

/// <summary>
/// Takes items out of retainers: to a summoning bell, then for each retainer that holds something
/// the order needs: open it, "Entrust or withdraw items", move the stacks into the bags, dismiss.
/// Ticked on the framework thread.
/// </summary>
internal sealed unsafe class RetainerRun
{
    /// <summary>"Entrust or withdraw items" in the client languages.</summary>
    private static readonly string[] ItemsEntry = { "withdraw items", "Gegenstände", "objets", "アイテム" };

    private static readonly InventoryType[] RetainerPages =
    {
        InventoryType.RetainerPage1, InventoryType.RetainerPage2, InventoryType.RetainerPage3, InventoryType.RetainerPage4,
        InventoryType.RetainerPage5, InventoryType.RetainerPage6, InventoryType.RetainerPage7,
    };

    private static readonly InventoryType[] Bags = { InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4 };

    private readonly CoreContext core;
    private readonly Action<string, bool> log;
    private readonly Travel travel = new();
    private readonly Queue<(ulong Retainer, string Name, List<(uint Item, int Amount)> Items)> work = new();
    private (ulong Retainer, string Name, List<(uint Item, int Amount)> Items)? current;
    private Dictionary<uint, int> movedThisRetainer = new();
    /// <summary>
    /// The current retainer's place in the bell's list (1 = the first), which the log and the status name it by: they
    /// go into bug reports, which carry no retainer names.
    /// </summary>
    private int number;
    private sealed record StackMove(InventoryType Page, int Slot, uint Item, int Quantity,
        InventoryType Destination, int DestinationSlot, int BeforeDestination);
    private StackMove? pendingMove;
    private Step step = Step.Idle;
    private DateTime waitUntil;
    private DateTime deadline;
    /// <summary>When the bell's windows found the game busy (scene tasks pending), for <see cref="BusyFor"/>.</summary>
    private DateTime busySince;
    /// <summary>How long this step has waited on the busy game so far (its waits together are bounded by <see cref="BusyFor"/>).</summary>
    private TimeSpan busyWaited;
    private static readonly TimeSpan BusyFor = TimeSpan.FromSeconds(30);
    private int tries;
    /// <summary>This visit clicked the bell or called a retainer, so the list that is up is its own to close, not one the player opened.</summary>
    private bool bellTouched;
    private bool pauseRequested;
    private bool travelledByTeleport;
    private readonly Homecoming home;
    private EstateAddress? chosenHome;
    private bool lookedForHome;
    private bool listRetried;
    private readonly ArrivalLook arrival = new();

    public RetainerRun(CoreContext core, Action<string, bool> log)
    {
        this.core = core;
        this.log = log;
        home = new Homecoming(core, log);
    }

    public string Status { get; private set; } = "";
    public string? Failure { get; private set; }
    public bool NeedsReview { get; private set; }
    /// <summary>The order's own stock sources can become unavailable on the journey to the bell.</summary>
    public Func<bool>? StockReady { private get; init; }
    /// <summary>What to tell the player when <see cref="StockReady"/> stays false.</summary>
    public Func<string>? StockProblem { private get; init; }
    /// <summary>Recheck the order after new stock appears. Null from the check means the bags are unreadable.</summary>
    public Func<uint, bool?>? StillNeeded { private get; init; }
    public bool Finished => step is Step.Done or Step.Failed;
    /// <summary>A retainer of this visit couldn't be called: another one may hold what was asked of it.</summary>
    public bool Skipped { get; private set; }
    public bool IsPaused { get; private set; }
    /// <summary>The bell or a retainer's window is up: a stop lets the retainer at work finish first (<see cref="RequestPause"/>).</summary>
    public bool MustSettleFirst => !Finished && NeedsReviewOnStop;
    private bool NeedsReviewOnStop => Logic.Run.RetainerWithdrawal.NeedsReviewOnStop(step, tries > 0 && Failure == null,
        step is Step.Talk or Step.PickRetainer && Interact.IsOpen("RetainerList"), bellTouched, held: IsPaused);

    public void Begin(IEnumerable<(ulong Retainer, string Name, List<(uint Item, int Amount)> Items)> retainers)
    {
        listRetried = false;
        Skipped = false;
        work.Clear();
        foreach (var r in retainers.Where(r => r.Items.Count > 0 && !Data.RetainerCache.WouldNotOpen(r.Retainer))) work.Enqueue(r);
        current = null;
        pendingMove = null;
        Failure = null;
        NeedsReview = false;
        IsPaused = false;
        pauseRequested = false;
        ResetBellSearch();
        waitUntil = default;
        busySince = default;
        busyWaited = TimeSpan.Zero;
        step = work.Count == 0 ? Step.Done : Step.FindBell;
    }

    /// <summary>
    /// The retainer at work is finished first. A character that sits on the way to a bell is held there: it can't travel, and the failed
    /// trip would end the run.
    /// </summary>
    public void RequestPause() => pauseRequested = true;

    public void Resume()
    {
        pauseRequested = false;
        if (!IsPaused) return;
        IsPaused = false;
        ResetBellSearch();
        step = Step.FindBell;
    }

    private void ResetBellSearch()
    {
        travelledByTeleport = lookedForHome = false;
        chosenHome = null;
        arrival.Reset();
    }

    public void Cancel()
    {
        if (Finished || step == Step.Idle) return;
        var atBell = NeedsReviewOnStop;
        NeedsReview |= atBell;
        var cancelled = step;
        step = Step.Idle;
        if (cancelled == Step.Withdraw && current is { } open) Data.RetainerCache.Capture(core.Config, open.Retainer);
        if (cancelled == Step.Home) home.Cancel();
        if (cancelled == Step.Talk) Interact.StopApproach();
        travel.Cancel();
        if (Scene.Busy || !atBell) return;
        var inventory = VisibleInventoryName();
        switch (RetainerWithdrawal.Cleanup(cancelled, inventory != null, inventory != null && WithRetainer(), bellTouched))
        {
            case RetainerCleanup.Inventory:
                Interact.Close(inventory!);
                break;
            case RetainerCleanup.List:
                Interact.Close("RetainerList");
                break;
        }
    }

    public void Tick()
    {
        if (Finished || IsPaused || DateTime.UtcNow < waitUntil) return;
        // The bell's windows take callbacks: never while the game has scene tasks pending. Their wait has its own bound, like
        // the other busy waits; past the talk's deadline the talk goes to its own way out (another bell, or the reason).
        if (Scene.Busy && (step is Step.PickRetainer or Step.RetainerMenu or Step.Dismiss || step == Step.Talk && DateTime.UtcNow <= deadline))
        {
            if (busySince == default) busySince = DateTime.UtcNow;
            if (busyWaited + (DateTime.UtcNow - busySince) > BusyFor) Fail(L("The summoning bell stayed busy."));
            else Wait(0.3);
            return;
        }
        // The step's own deadline is for the step, not for the game being busy: it starts again from where it stood.
        if (busySince != default)
        {
            var waited = DateTime.UtcNow - busySince;
            deadline += waited;
            busyWaited += waited;
            busySince = default;
        }
        if (pauseRequested && step is Step.Home or Step.City or Step.Travel
            && (Seat.Current() != null || (step == Step.Home ? home.SteeredAway : travel.SteeringConflict)))
        {
            if (step == Step.Home) home.Cancel();
            else travel.Cancel();
            Hold();
            return;
        }
        switch (step)
        {
            case Step.FindBell: FindBell(); return;
            case Step.Home:
                home.Tick();
                Status = home.Status;
                if (!home.Finished) return;
                if (home.Failure is { } problem)
                {
                    if (!home.PlaceUnavailable) { Fail(problem); return; }
                    log(problem, false);
                    StartCity();
                    return;
                }
                step = Step.FindBell;
                arrival.Begin(DateTime.UtcNow);
                return;
            case Step.City:
            case Step.Travel:
                travel.Tick();
                Status = travel.Status;
                if (travel.Current == Travel.State.Failed)
                {
                    if (chosenHome.HasValue && travel.SpotOutOfReach && !travel.StoppedByPlayer) StartCity();
                    else Fail(travel.Failure!);
                    return;
                }
                if (travel.Current != Travel.State.Arrived) return;
                if (step == Step.City)
                {
                    arrival.Begin(DateTime.UtcNow);
                    step = Step.FindBell;
                    return;
                }
                bellTouched = false;
                Go(Step.Talk, 15);
                return;
            case Step.Talk: Talk(); return;
            case Step.PickRetainer: PickRetainer(); return;
            case Step.RetainerMenu: RetainerMenu(); return;
            case Step.Withdraw: Withdraw(); return;
            case Step.Dismiss: Dismiss(); return;
            case Step.CloseList:
                if (bellTouched) Interact.Close("RetainerList");
                if (Interact.IsOpen("RetainerList"))
                {
                    if (DateTime.UtcNow >= deadline) Fail(L("Close the retainer list, then start again."));
                    else Wait(0.3);
                    return;
                }
                // Nothing left: done, also with a pause asked for (the run pauses at its next stop, not at a bell).
                if (current == null && work.Count == 0)
                {
                    step = Step.Done;
                    Status = L("Took everything out");
                    return;
                }
                if (pauseRequested) { Hold(); return; }
                ResetBellSearch();
                step = Step.FindBell;
                return;
        }
    }

    /// <summary>To the pause; a resume looks for a bell afresh.</summary>
    private void Hold()
    {
        IsPaused = true;
        pauseRequested = false;
        Status = L("Paused");
    }

    private IGameObject? Bell()
    {
        var catalog = core.Plans.Catalog!;
        var me = Services.Objects.LocalPlayer;
        if (me == null) return null;
        return Services.Objects.Where(o => o.IsTargetable &&
                (o.ObjectKind == ObjectKind.EventObj && catalog.SummoningBells.Contains(o.BaseId) || PlaceWatch.IsFurnishedBell(o, catalog)))
            .MinBy(o => Vector3.DistanceSquared(o.Position, me.Position));
    }

    private void FindBell()
    {
        var bell = Bell();
        var aetheryte = core.Config.Run.BellAetheryte;
        var row = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Aetheryte>().GetRowOrDefault(aetheryte);
        var at = Teleporter.Position(aetheryte);
        if (!lookedForHome && Services.Objects.LocalPlayer is { } me)
        {
            lookedForHome = true;
            var unlocked = Teleporter.Unlocked();
            var cityTime = double.PositiveInfinity;
            if (at is { } landing && row is { } city && unlocked.Any(d => d.AetheryteId == aetheryte))
            {
                var inCity = city.Territory.RowId == Services.ClientState.TerritoryType;
                // The exact city bell is only visible nearby. Allow a short walk from its configured aetheryte.
                cityTime = TripTime.Seconds(new Trip(Teleport: !inCity, WalkYalms: 35 + (inCity ? Vector3.Distance(me.Position, landing) : 0)));
            }
            var localTime = bell != null && Interact.Distance(bell) < 120
                ? TripTime.Seconds(new Trip(WalkYalms: Interact.Distance(bell))) : double.PositiveInfinity;
            if (core.Config.Places.HomeBells.TryGetValue(Services.PlayerState.ContentId, out var known) && known != null)
            {
                var homes = Teleporter.Homes(unlocked);
                var options = new List<(EstateAddress, double)>();
                foreach (var ticket in homes.Where(PlaceWatch.PersonalHome))
                {
                    if (ticket.Address is not { } address || !known.Contains(address) || core.PlaceWatch.BellDeferred(address) || address.World != me.CurrentWorld.RowId) continue;
                    var place = PlaceCapture.FromHome(ticket, address.World);
                    if (PlaceReach.InPlace(place)) continue; // Its actual bell is already included in the local walk.
                    var (why, trip) = PlaceReach.TripTo(core, place, core.Plans.Catalog, me, unlocked, homes);
                    if (why == null) options.Add((address, TripTime.Seconds(trip) + 2.5)); // walking inside to the bell
                }
                chosenHome = HomeBellChoice.Closest(known, options, localTime, cityTime);
                if (chosenHome is { } picked)
                {
                    var dest = homes.First(t => t.Address == picked);
                    if (home.BeginSpot(PlaceCapture.FromHome(dest, picked.World)))
                    {
                        Status = home.Status;
                        step = Step.Home;
                        return;
                    }
                    core.PlaceWatch.DeferBell(picked);
                    chosenHome = null;
                }
            }
            if (cityTime < localTime) bell = null;
        }
        if (arrival.Waiting(bell != null, DateTime.UtcNow)) { Wait(0.3); return; }
        if (bell != null && Interact.Distance(bell) < 120)
        {
            var pos = bell.Position;
            travel.GoTo(L("the summoning bell"), Services.ClientState.TerritoryType, new Vector2(pos.X, pos.Z), 2.5f, () => Bell()?.Position, variedEnd: true);
            step = Step.Travel;
            return;
        }
        StartCity();
    }

    private void StartCity()
    {
        // The talk can run out in the middle of a step nearer: the teleport's cast would break on the walk.
        if (step == Step.Talk) Interact.StopApproach();
        if (chosenHome is { } inaccessible) core.PlaceWatch.DeferBell(inaccessible);
        chosenHome = null;
        arrival.Reset();
        if (travelledByTeleport) { Fail(L("There's no summoning bell near the aetheryte set in Settings; pick another one.")); return; }
        var aetheryte = core.Config.Run.BellAetheryte;
        var row = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Aetheryte>().GetRowOrDefault(aetheryte);
        var at = Teleporter.Position(aetheryte);
        if (row == null || at == null) { Fail(L("The aetheryte set for summoning bells isn't known; pick another one in Settings.")); return; }
        travelledByTeleport = true;
        travel.GoTo(L("the summoning bell"), row.Value.Territory.RowId, new Vector2(at.Value.X, at.Value.Z), 15f, null, height: at.Value.Y);
        step = Step.City;
    }

    private void Talk()
    {
        if (Interact.Ready("RetainerList") != null) { Go(Step.PickRetainer, 10); return; }
        // Past the deadline the busy wait above lets the talk through: no click while the game is busy, only the way out.
        if (!Scene.Busy && Interact.SkipTalk()) { Wait(0.3); return; }
        if (DateTime.UtcNow > deadline)
        {
            if (chosenHome.HasValue) StartCity();
            else Fail(L("The summoning bell didn't open."));
            return;
        }
        var bell = Bell();
        if (bell == null) { StartCity(); return; }
        Status = L("Using the summoning bell");
        if (Interact.RefusalOnFoot(bell) is { } why)
        {
            if (chosenHome.HasValue) StartCity();
            else Fail(L($"Couldn't use the summoning bell: {why}."));
            return;
        }
        if (tries >= 5)
        {
            if (chosenHome.HasValue) StartCity();
            else Fail(L("Couldn't use the summoning bell."));
            return;
        }
        var taken = Interact.TryStart(bell);
        if (taken.HasValue) tries++;
        bellTouched |= taken == true;
        Wait(1.2);
    }

    private void PickRetainer()
    {
        if (pauseRequested)
        {
            if (bellTouched) Go(Step.CloseList, 10);
            else Hold();
            return;
        }
        if (current == null)
        {
            if (!work.TryDequeue(out var next)) { Go(Step.CloseList, 10); return; }
            current = next;
            number = 0;
            movedThisRetainer = new Dictionary<uint, int>();
        }
        var list = Interact.Ready("RetainerList");
        if (list == null)
        {
            if (DateTime.UtcNow > deadline)
            {
                if (listRetried) { Fail(L("The summoning bell didn't open.")); return; }
                listRetried = true;
                ResetBellSearch();
                step = Step.FindBell;
            }
            Wait(0.3);
            return;
        }
        listRetried = false;
        var rm = RetainerManager.Instance();
        for (uint i = 0; i < rm->GetRetainerCount(); i++)
        {
            var r = rm->GetRetainerBySortedIndex(i);
            if (r == null || r->RetainerId != current.Value.Retainer) continue;
            number = (int)i + 1;
            Status = L($"Calling retainer {number}");
            new AddonMaster.RetainerList((nint)list).Retainers[i].Select();
            bellTouched = true;
            Go(Step.RetainerMenu, 10);
            Wait(1);
            return;
        }
        Skipped = true;
        Data.RetainerCache.DidNotOpen(current.Value.Retainer);
        log(L("One of the retainers wasn't found at the bell; skipped."), true);
        current = null;
    }

    private void RetainerMenu()
    {
        if (Interact.Ready("InventoryRetainerLarge") != null || Interact.Ready("InventoryRetainer") != null) { Go(Step.Withdraw, 30); return; }
        // Before the menu: an entry that does nothing would otherwise be chosen again without end.
        if (DateTime.UtcNow > deadline)
        {
            // A menu that is up but has no known entry is Provenance's trouble, not the retainer's.
            if (Interact.Menu() != null) { Fail(L($"Retainer {number}'s menu didn't open.")); return; }
            Skipped = true;
            Data.RetainerCache.DidNotOpen(current!.Value.Retainer);
            log(L($"Retainer {number} couldn't be called, so it was skipped. Its items don't count until you open it at a summoning bell."), true);
            current = null;
            Go(Step.PickRetainer, 10);
            return;
        }
        if (Interact.SkipTalk()) { Wait(0.3); return; }
        if (Interact.Choose(ItemsEntry)) { Wait(1); return; }
        Wait(0.3);
    }

    /// <summary>Moves whole stacks of each wanted item into the bags until the amount is covered.</summary>
    private void Withdraw()
    {
        var items = current!.Value.Items;
        var inv = BagReader.Manager;
        if (inv == null || !WithRetainer())
        {
            if (DateTime.UtcNow >= deadline) Fail(L("Could not read the retainer inventory."));
            return;
        }
        if (pendingMove is { } move)
        {
            var page = inv->GetInventoryContainer(move.Page);
            var slot = BagReader.Slot(page, move.Page, move.Slot);
            var dest = inv->GetInventoryContainer(move.Destination);
            var arrival = BagReader.Slot(dest, move.Destination, move.DestinationSlot);
            var moved = slot == null || arrival == null || slot->ItemId != 0 && slot->ItemId != move.Item || arrival->ItemId != move.Item
                ? 0 : Logic.Run.RetainerWithdrawal.Confirmed(move.Quantity, slot->Quantity, move.BeforeDestination, arrival->Quantity);
            if (moved == 0)
            {
                if (DateTime.UtcNow >= deadline) Fail(L("Could not confirm the withdrawal from the retainer."));
                return;
            }
            movedThisRetainer[move.Item] = movedThisRetainer.GetValueOrDefault(move.Item) + moved;
            log(L($"Took {moved}× {core.Plans.Catalog!.ItemName(move.Item)} from retainer {number}."), false);
            pendingMove = null;
        }
        // A previous move must settle first. Never send another from a partial inventory.
        if (Scene.Busy || !(StockReady?.Invoke() ?? Data.Stock.BagsReady(verifyCollectables: true))) { WaitForBags(); return; }
        foreach (var (item, amount) in items)
        {
            if (movedThisRetainer.GetValueOrDefault(item) >= amount) continue;
            if (StillNeeded != null)
            {
                var needed = StillNeeded(item);
                if (needed == null) { WaitForBags(); return; }
                if (!needed.Value) continue;
            }
            var crystal = Items.IsCrystal(item);
            var pages = crystal ? new[] { InventoryType.RetainerCrystals } : RetainerPages;
            foreach (var page in pages)
            {
                var c = inv->GetInventoryContainer(page);
                if (!BagReader.Ready(c, page))
                {
                    if (DateTime.UtcNow >= deadline) Fail(L("Could not read the retainer inventory."));
                    return;
                }
                for (var s = 0; s < c->Size; s++)
                {
                    var slot = BagReader.Slot(c, page, s);
                    if (slot == null)
                    {
                        if (DateTime.UtcNow >= deadline) Fail(L("Could not read the retainer inventory."));
                        return;
                    }
                    if (slot->ItemId != item || slot->Quantity == 0) continue;
                    var (dstType, dstSlot) = crystal ? (InventoryType.Crystals, (int)item - 2) : EmptyBagSlot();
                    if (dstSlot < 0) { Fail(L("Your bags are full; make room and start again.")); return; }
                    Status = L($"Taking {core.Plans.Catalog!.ItemName(item)} from retainer {number}");
                    var qty = slot->Quantity;
                    var dest = inv->GetInventoryContainer(dstType);
                    var arrival = BagReader.Slot(dest, dstType, dstSlot);
                    if (arrival == null || arrival->Container != dstType || arrival->Slot != dstSlot
                        || arrival->ItemId != 0 && (!crystal || arrival->ItemId != item))
                    {
                        Fail(L("Could not read the destination bag slot."));
                        return;
                    }
                    var before = arrival->Quantity;
                    inv->MoveItemSlot(page, (ushort)s, dstType, (ushort)dstSlot, true);
                    pendingMove = new(page, s, item, qty, dstType, dstSlot, before);
                    deadline = DateTime.UtcNow.AddSeconds(10);
                    Wait(0.6);
                    return; // one move per tick, so the game keeps up
                }
            }
            // Nothing (more) of it here: remembered contents were out of date.
            movedThisRetainer[item] = amount;
        }
        if (!Data.RetainerCache.Capture(core.Config, current.Value.Retainer))
        {
            if (DateTime.UtcNow >= deadline) Fail(L("Could not confirm the items left on the retainer."));
            return;
        }
        Go(Step.Dismiss, 15);

        void WaitForBags()
        {
            if (DateTime.UtcNow >= deadline) Fail(StockProblem?.Invoke() ?? L("Wait for your bags to finish loading."));
        }
    }

    private bool WithRetainer()
        => current is { } expected && BagReader.Manager != null && ActiveRetainer() is { } active && active != 0 && active == expected.Retainer;

    /// <summary>The retainer called at the bell: 0 for none, null when that can't be read.</summary>
    private static ulong? ActiveRetainer()
    {
        var manager = RetainerManager.Instance();
        if (manager == null) return null;
        var active = manager->GetActiveRetainer();
        return active == null ? 0 : active->RetainerId;
    }

    private static string? VisibleInventoryName()
        => Interact.IsOpen("InventoryRetainerLarge") ? "InventoryRetainerLarge"
            : Interact.IsOpen("InventoryRetainer") ? "InventoryRetainer" : null;

    private void Dismiss()
    {
        var inventory = VisibleInventoryName();
        if (inventory == null && Interact.Ready("RetainerList") != null) { current = null; Go(Step.PickRetainer, 10); return; }
        // Before the menu: an entry that does nothing would otherwise be chosen again without end.
        if (DateTime.UtcNow > deadline) { Fail(L("Couldn't dismiss the retainer.")); return; }
        if (!WithRetainer())
        {
            if (RetainerWithdrawal.ClicksFarewell(inventory != null, ActiveRetainer())) Interact.SkipTalk();
            Wait(0.3);
            return;
        }
        if (inventory != null) { Interact.Close(inventory); Wait(0.3); return; }
        if (Interact.SkipTalk()) { Wait(0.3); return; }
        var menu = Interact.Menu();
        if (menu != null && menu.Count > 0) { menu[^1].Select(); Wait(1); return; } // last entry: Quit
        Wait(0.3);
    }

    private static (InventoryType, int) EmptyBagSlot()
    {
        var inv = BagReader.Manager;
        if (inv == null) return (InventoryType.Inventory1, -1);
        foreach (var bag in Bags)
        {
            var c = inv->GetInventoryContainer(bag);
            if (!BagReader.Ready(c, bag)) break;
            for (var s = 0; s < c->Size; s++)
                if (BagReader.Slot(c, bag, s) is var slot && slot != null && slot->ItemId == 0) return (bag, s);
        }
        return (InventoryType.Inventory1, -1);
    }

    private void Go(Step next, double seconds)
    {
        step = next;
        deadline = DateTime.UtcNow.AddSeconds(seconds);
        tries = 0;
        busySince = default;
        busyWaited = TimeSpan.Zero;
    }

    private void Fail(string message)
    {
        Failure = message;
        Status = message;
        Cancel();
        step = Step.Failed;
    }

    private void Wait(double seconds) => waitUntil = DateTime.UtcNow.AddSeconds(seconds);
}
