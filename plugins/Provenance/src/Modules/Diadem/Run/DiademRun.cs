using System.Collections.Generic;
using System;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Run;
using Provenance.Core.Workers;
using Provenance.Core.Workers.Fishing;
using Provenance.Modules.Diadem.Data;
using Provenance.Modules.Diadem.Game;
using Provenance.Modules.Diadem.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Diadem.Run;

internal sealed class DiademRun : IActivity
{
    private enum Step { Idle, Choose, Equip, Enter, Gather, Leave, Inspect, Shop, Fortune, Stopping }

    public const string Key = "diadem";
    private readonly CoreContext core;
    private readonly DiademAccess access = new();
    private readonly DiademInspection inspection = new();
    private readonly DiademGatherer gatherer;
    private readonly RestorationBuyer buyer;
    public KupoRun Fortune { get; }
    private Step step;
    private DiademGoal goal;
    private FortuneStamp stamp;
    private uint recipe, selectedItem;
    private DiademTarget? target;
    private int quantity, goalCount, beforeInspection, rawAtStart, inspectLimit;
    private bool gathered, inspect, stoppingFortune;
    private ulong character;
    private DateTime started, loadingBy, equipBy, nextEquip, stopBy;
    private string stopReason = "";
    private bool stopProblem;

    public DiademRun(CoreContext core)
    {
        this.core = core;
        buyer = new RestorationBuyer(core);
        gatherer = new DiademGatherer(core);
        Fortune = new KupoRun(core);
    }

    private DiademSettings Settings => core.Config.Diadem;
    public string Name => Key;
    public string BusyMessage => L("The Diadem expedition is running.");
    public bool Active => step != Step.Idle;
    public bool Paused => false;
    public bool Working => Active;
    /// <summary>Gathering a fish fishes (AutoHook is paused for it); the other goals don't.</summary>
    public RunWork Work => Active ? WorkOf(goal, target) : RunWork.None;
    private static RunWork WorkOf(DiademGoal goal, DiademTarget? target)
        => goal == DiademGoal.Gather && target?.Job == FishAccess.Fisher ? RunWork.Fishing : RunWork.None;
    public bool ReelingIn => gatherer.ReelingIn;
    public string? StatusLine => Active ? Status : null;
    public string Status { get; private set; } = "";
    public string ActivityName => goal switch { DiademGoal.Shopping => L("Shopping list"), DiademGoal.Fortune => L("Kupo of Fortune"), _ => L("Gathering") };
    public bool Problem { get; private set; }
    public int Scrips => GameState.CurrencyCount(RestorationShop.Scrip);
    /// <summary>What the run gathers, while it gathers.</summary>
    public DiademTarget? Target => Active ? target : null;
    /// <summary>How many of the target the run set out to gather.</summary>
    public int GoalCount => goalCount;
    /// <summary>How long the run has been going.</summary>
    public TimeSpan Elapsed => Active ? DateTime.UtcNow - started : TimeSpan.Zero;

    public void ReviewPurchase()
    {
        if (Active || Settings.PendingPurchase == null || !Services.PlayerState.IsLoaded ||
            Settings.PurchaseOwner != Services.PlayerState.ContentId) return;
        if (buyer.Settle() == null) return;
        Settings.PendingPurchase = null;
        Settings.PurchaseOwner = 0;
        core.Config.Save();
        Status = L("Receipt cleared. Check the remaining shopping quantities before starting.");
    }

    public string? Start()
    {
        if (Active) return BusyMessage;
        // Like Logbook crafting, a Kupo recipe can buy ingredients through the hosted order run.
        // Check before leaving. Redeeming vouchers alone never starts a recipe.
        var chosenGoal = Settings.Goal;
        var chosenRecipe = chosenGoal == DiademGoal.Fortune ? Settings.FortuneRecipe : 0;
        if (core.Activities.Blocker(this, usesJournal: chosenRecipe != 0) is { } busy) return busy;
        if (OtherPlugins.StartBlocker(lookFirst: true) is { } other) return other;
        if (core.PlaceTest.Running) return L("Finish the trip on the Places page first.");
        if (!Services.ClientState.IsLoggedIn || !Services.PlayerState.IsLoaded || Services.PlayerState.ContentId == 0
            || Loading || Services.Objects.LocalPlayer is not { IsDead: false }) return L("Wait for your character to finish loading.");
        if (InOtherDuty) return L("Leave your current duty before starting the Diadem expedition.");
        if (Fisher.GearInUse || core.Angler.Active || core.Activities.All.Any(a => a.ReelingIn)) return L("Put away your fishing gear first.");
        if (core.Plans.Catalog is not { } catalog) return L("The game data is still loading.");
        if (Navigator.CantMove is { } cantMove) return cantMove;
        if (chosenGoal == DiademGoal.Shopping && buyer.Settle() is { } receipt) return receipt;
        if (chosenGoal == DiademGoal.Shopping && Settings.Shopping.Count == 0) return L("Add an item to your shopping list first.");
        goal = chosenGoal;
        selectedItem = Settings.GatherItem;
        target = DiademGatherer.Targets(catalog).FirstOrDefault(t => t.ItemId == selectedItem);
        if (goal == DiademGoal.Gather && target == null) return L("Choose an item to gather first.");
        if (goal == DiademGoal.Gather && target != null && !CanEquip(target)) return L("The selected item needs a higher level or a saved gathering gearset.");
        if (goal == DiademGoal.Gather && target != null && !HasBait(target))
            return L($"Bring {catalog.ItemName(target.Bait)} before setting off for {target.Name}.");
        // Only now is it known whether the expedition fishes (AutoHook must then answer, to be paused).
        if (WorkOf(goal, target) != RunWork.None && OtherPlugins.StartBlocker(WorkOf(goal, target)) is { } hook) return hook;
        rawAtStart = target == null ? 0 : GameState.BagCount(target.ItemId, false);
        if (Stock.FreeSlots() <= core.Config.Security.MinFreeSlots && goal != DiademGoal.Shopping)
            return L("Your bags have reached the free-slot limit in Settings.");
        character = Services.PlayerState.ContentId;
        goalCount = Math.Clamp(Settings.GatherCount, 1, 9999);
        stamp = Settings.Stamp;
        recipe = chosenRecipe;
        inspect = Settings.InspectAfterGathering;
        gathered = false;
        Problem = false;
        loadingBy = default;
        started = DateTime.UtcNow;
        lines.Clear();
        Travel.AdvancedUnstuck = core.Config.Security.AdvancedUnstuck;
        Travel.StuckAfter = TimeSpan.FromSeconds(Math.Clamp(core.Config.Security.StuckSeconds, 3, 30));
        core.Config.LastLoop = Key;
        core.Config.Save();
        DebugLog.BeginSession(Key);
        Move(Step.Choose, L($"Preparing {ActivityName}"));
        return null;
    }

    private static bool Loading => Services.Condition[ConditionFlag.BetweenAreas] || Services.Condition[ConditionFlag.BetweenAreas51];
    private static bool InOtherDuty => !DiademAccess.Inside && (Services.Condition[ConditionFlag.BoundByDuty] ||
        Services.Condition[ConditionFlag.BoundByDuty56] || Services.Condition[ConditionFlag.BoundByDuty95]);

    public void Tick()
    {
        if (!Active) return;
        var now = DateTime.UtcNow;
        if (!Services.ClientState.IsLoggedIn || Services.Condition[ConditionFlag.LoggingOut] ||
            Services.PlayerState.IsLoaded && Services.PlayerState.ContentId != 0 && Services.PlayerState.ContentId != character)
        { Stop(L("The character changed or logged out."), true, true); return; }
        if (Loading || !Services.PlayerState.IsLoaded || Services.Objects.LocalPlayer == null)
        {
            if (loadingBy == default) loadingBy = now.AddMinutes(2);
            if (now >= loadingBy) Stop(L("The area did not finish loading."), true, true);
            return;
        }
        loadingBy = default;
        if (step == Step.Stopping) { WindDown(); return; }
        var minutes = core.Config.Security.MaxRunMinutes;
        if (minutes > 0 && now - started >= TimeSpan.FromMinutes(minutes)) { Stop(L("The expedition reached your run time limit.")); return; }
        if ((InOtherDuty && !access.Entering) || Services.Objects.LocalPlayer.IsDead) { Stop(L("Your character can no longer continue this expedition."), true, true); return; }
        switch (step)
        {
            case Step.Choose: Choose(); break;
            case Step.Equip: Equip(); break;
            case Step.Enter:
            case Step.Leave:
                access.Tick();
                Status = access.Status;
                if (access.Failure is { } why) { Stop(why, true); break; }
                if (!access.Done) break;
                if (step == Step.Enter) Gather();
                else Move(Step.Choose, L("Back in the Firmament"));
                break;
            case Step.Gather:
                gatherer.Tick();
                Status = gatherer.Status;
                if (!gatherer.Finished) break;
                if (gatherer.Failure is { } failure) { Stop(failure, true); break; }
                gathered = true;
                Move(Step.Choose, L("Finished gathering"));
                break;
            case Step.Inspect:
                inspection.Tick();
                Status = inspection.Status;
                if (inspection.Failure is { } error) { Stop(error, true); break; }
                if (!inspection.Done) break;
                if (goal == DiademGoal.Shopping && Scrips <= beforeInspection)
                { Stop(L("Inspection awarded no more scrips. The shopping list is saved."), true); break; }
                if (goal == DiademGoal.Gather) Stop(L("Gathering and inspection complete."));
                else { gathered = false; Move(Step.Choose, L("Inspection complete")); }
                break;
            case Step.Shop:
                buyer.Tick();
                Status = buyer.Status;
                if (!buyer.Done) break;
                var unsettled = buyer.Settle();
                if (unsettled != null || buyer.Failure != null) { Stop(unsettled ?? buyer.Failure!, true); break; }
                Move(Step.Choose, L("Purchase received"));
                break;
            case Step.Fortune:
                Fortune.Tick();
                Status = Fortune.Status;
                if (Fortune.Done) Stop(Fortune.Failure ?? Fortune.Status, Fortune.Failure != null);
                break;
        }
    }

    private void Choose()
    {
        if (goal == DiademGoal.Fortune)
        {
            if (DiademAccess.Inside) { Leave(); return; }
            Move(Step.Fortune, L("Going to the Kupo of Fortune counter"));
            Fortune.Begin(stamp, recipe);
            return;
        }
        var catalog = core.Plans.Catalog!;
        if (goal == DiademGoal.Shopping)
        {
            if (Settings.Shopping.Count == 0) { Stop(L("Bought everything on the shopping list.")); return; }
            var wish = Settings.Shopping[0];
            var ware = catalog.Part<RestorationShop>().Wares.FirstOrDefault(w => w.Offer.ItemId == wish.ItemId);
            if (ware == null) { Stop(L("Enie no longer offers the next item. Review your shopping list."), true); return; }
            var batch = RestorationShopping.Batch(wish.Count, (int)ware.Offer.Units, ware.Offer.Cost, Scrips);
            if (batch.Items > 0)
            {
                if (DiademAccess.Inside) { Leave(); return; }
                if (buyer.Settle() is { } pending) { Stop(pending, true); return; }
                if (Stock.FreeSlots() <= core.Config.Security.MinFreeSlots) { Stop(L("Make room in your bags before buying from Enie."), true); return; }
                Move(Step.Shop, L($"Buying {ware.Name}"));
                buyer.Begin(ware, batch.Items);
                return;
            }
            if (target == null || !CanEquip(target) || !HasBait(target) && !DiademInspection.HasBatch(target.ItemId) || DiademInspection.ScripsFor(target.ItemId) <= 0)
                target = DiademGatherer.Targets(catalog).Where(t => t.Weather == 0 && CanEquip(t) && (HasBait(t) || DiademInspection.HasBatch(t.ItemId)) &&
                        DiademInspection.BatchFor(t.ItemId) > 0 && DiademInspection.ScripsFor(t.ItemId) > 0)
                    .OrderBy(t => t.Job == GameState.CurrentJob ? 0 : 1)
                    .ThenByDescending(t => (double)DiademInspection.ScripsFor(t.ItemId) / DiademInspection.BatchFor(t.ItemId))
                    .ThenBy(t => t.ItemId).FirstOrDefault();
            if (target == null) { Stop(L("No unlocked gathering target can earn scrips for this purchase."), true); return; }
            var units = DiademInspection.BatchFor(target.ItemId);
            var paid = DiademInspection.ScripsFor(target.ItemId);
            if (units <= 0 || paid <= 0) { Stop(L("The inspection reward could not be read."), true); return; }
            var shortfall = Math.Max(1L, (long)ware.Offer.Cost * ((wish.Count + (long)ware.Offer.Units - 1) / ware.Offer.Units) - Scrips);
            // Return regularly, preserving stock beyond this purchase and the scrip cap.
            var sets = Math.Min((shortfall + paid - 1) / paid, Math.Min(Math.Max(1, 100 / units), Math.Max(0, 10_000 - Scrips) / paid));
            inspectLimit = (int)sets * units;
            if (inspectLimit == 0) { Stop(L("Spend some Skybuilders’ Scrips before gathering for this purchase."), true); return; }
            if (DiademInspection.HasBatch(target.ItemId)) { Inspect(); return; }
            if (gathered) { Stop(L("Gathering did not produce an inspectable batch."), true); return; }
            quantity = Math.Max(1, inspectLimit
                - Math.Min(units - 1, GameState.BagCount(target.ItemId)));
        }
        else
        {
            if (gathered)
            {
                if (inspect && target != null)
                {
                    inspectLimit = InspectionReceipt.Quantity(GameState.BagCount(target.ItemId, false) - rawAtStart, goalCount, DiademInspection.BatchFor(target.ItemId));
                    if (inspectLimit > 0) { Inspect(); return; }
                }
                Stop(inspect ? L("Gathering complete. No full inspection batch is left.") : L("Gathering complete."));
                return;
            }
            quantity = goalCount;
        }
        if (Stock.FreeSlots() <= core.Config.Security.MinFreeSlots) { Stop(L("Your bags have reached the free-slot limit in Settings."), true); return; }
        equipBy = DateTime.UtcNow.AddSeconds(25);
        nextEquip = default;
        Move(Step.Equip, L("Preparing gathering gear"));
    }

    private static bool CanEquip(DiademTarget t) => PlanService.JobLevel(t.Job) >= t.Level &&
        (GameState.CurrentJob == t.Job || GameState.BestGearset(t.Job) >= 0);

    private static bool HasBait(DiademTarget target) => target.Bait == 0 || GameState.BagCount(target.Bait) > 0;

    private void Equip()
    {
        if (target == null) { Stop(L("The gathering target is unavailable."), true); return; }
        if (GameState.CurrentJob == target.Job)
        {
            if (DiademAccess.Inside) Gather();
            else { Move(Step.Enter, L("Going to Aurvael")); access.StartEntry(); }
            return;
        }
        var now = DateTime.UtcNow;
        if (now >= equipBy) { Stop(L("Could not change to the gathering job."), true); return; }
        if (now < nextEquip || Scene.Busy) return;
        var set = GameState.BestGearset(target.Job);
        if (set < 0) { Stop(L("Save a gearset for the selected gathering job first."), true); return; }
        GameState.EquipGearset(set);
        nextEquip = now.AddSeconds(3);
    }

    private void Gather()
    {
        if (target == null || !DiademAccess.Inside) { Stop(L("Could not enter the Diadem."), true); return; }
        Move(Step.Gather, L($"Gathering {target.Name}"));
        gatherer.Start(target, quantity);
    }

    private void Inspect()
    {
        if (DiademAccess.Inside) { Leave(); return; }
        beforeInspection = Scrips;
        Move(Step.Inspect, L("Going to Flotpassant for inspection"));
        inspection.Start(target!.ItemId, inspectLimit);
    }

    private void Leave()
    {
        Move(Step.Leave, L("Returning to the Firmament"));
        access.StartExit();
    }

    private void Move(Step next, string status) { step = next; Status = status; Note(status); }
    private readonly List<(DateTime At, string Text, bool Problem)> lines = new();

    /// <summary>What the run did, oldest first (the last 50 lines), for the page and the compact card.</summary>
    public IReadOnlyList<(DateTime At, string Text, bool Problem)> Lines => lines;

    public void Note(string text)
    {
        DebugLog.Write(Key, text);
        if (lines.Count > 0 && lines[^1].Text == text) return;
        lines.Add((DateTime.UtcNow, text, Problem));
        if (lines.Count > 50) lines.RemoveAt(0);
    }

    public void Stop(string? reason = null, bool problem = false, bool now = false)
    {
        if (!Active) return;
        reason ??= L("Expedition stopped.");
        if (step == Step.Stopping && !now) return;
        if (step is Step.Enter or Step.Leave && access.Stop() is { } reminder) reason += " " + reminder;
        if (step == Step.Inspect) inspection.Stop();
        if (step == Step.Shop) buyer.Stop();
        if (step is Step.Gather or Step.Fortune or Step.Stopping)
        {
            if (step != Step.Stopping) stoppingFortune = step == Step.Fortune;
            if (stoppingFortune) Fortune.Stop(now); else gatherer.Stop(now);
            if (!now && (stoppingFortune ? !Fortune.Done : !gatherer.Finished))
            {
                stopReason = reason; stopProblem = problem;
                stopBy = DateTime.UtcNow.AddSeconds(50);
                Move(Step.Stopping, L("Finishing the current action"));
                return;
            }
        }
        Problem = problem;
        Move(Step.Idle, reason);
    }

    private void WindDown()
    {
        if (DateTime.UtcNow >= stopBy) { Stop(L("The current action did not finish. Check your character before restarting."), true, true); return; }
        if (stoppingFortune) Fortune.Tick(); else gatherer.Tick();
        if (stoppingFortune ? Fortune.Done : gatherer.Finished) { Problem = stopProblem; Move(Step.Idle, stopReason); }
    }

    public void Unload() => Stop(L("Provenance was unloaded."), true, true);
}
