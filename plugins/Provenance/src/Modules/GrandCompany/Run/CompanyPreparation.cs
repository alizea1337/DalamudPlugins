using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Combat;
using Provenance.Core.Logic.Run;
using Provenance.Core.Workers;
using Provenance.Core.Workers.Fishing;
using Provenance.Core.Workers.Gathering;
using Provenance.Modules.GrandCompany.Game;
using Provenance.Modules.GrandCompany.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.GrandCompany.Run;

/// <summary>One expedition's independent production queue. Its parent owns the activity and the officer visit.</summary>
internal sealed partial class CompanyPreparation
{
    private enum Step { Idle, Plan, Exchange, Learn, Shop, Hunt, Gather, Fish, ReelIn, Travel, Craft, Finished }

    private readonly CoreContext core;
    private readonly Crafter crafter;
    private readonly Gatherer gatherer;
    private readonly Shopper shopper;
    private readonly CompanyPurchases equipment;
    private readonly Hunter hunter;
    private readonly BookBuyer exchange;
    private readonly BookReader reader = new();
    private readonly Homecoming travel;
    private Fisher? fisher;
    private Step step;
    private IReadOnlyList<CompanyRequest> requests = [];
    private Dictionary<uint, int> reserved = [];
    private IReadOnlyList<CraftJob> jobs = [];
    private List<GatherTarget> fieldWork = [];
    private HashSet<uint> keep = [];
    private readonly HashSet<uint> protectedCollectables = [];
    private CompanySourceRetries sourceRetries = new();
    private CompanyBaitRestocks baitRestocks = new();
    private readonly Dictionary<uint, GatherTarget> reductions = [];
    private readonly Dictionary<uint, string> blocked = [];
    private readonly HashSet<uint> inArmoury = [];
    /// <summary>Requested pieces the shop has confirmed on this expedition. Wherever one went since (worn, a gearset), none is bought again.</summary>
    private readonly HashSet<uint> boughtGear = [];
    private IReadOnlyDictionary<uint, string> skipped = new Dictionary<uint, string>();
    private readonly Dictionary<uint, int> targetCounts = [];
    private uint reading;
    private bool pauseRequested, returningToOfficer;
    /// <summary>A stop waits for the shopper to leave its vendor, within <see cref="StopShoppingRule.Within"/>.</summary>
    private bool leavingVendor;
    // The completed hunter remains responsible for combat across a deferred PlanWork.
    private bool CheckingHunt => step == Step.Hunt || step == Step.Plan && hunter.PostDrop;

    private Shopper? ActiveShopper => step == Step.Shop ? shopper : fisher?.ActiveShopper;
    public bool VerifyingTransfer => step == Step.Shop && equipment.Verifying;

    /// <summary>
    /// A craft, a catch, a fight or a visit to a vendor under way: a stop lets it end first (<see cref="PauseToStop"/>). Walking,
    /// travelling or going to a vendor, a trip for bait too, stops at once.
    /// </summary>
    public bool FinishesActionFirst => VerifyingTransfer || (ActiveShopper is { } buying ? buying.OnStop != StopShopping.EndNow
        : step is Step.Craft or Step.Fish or Step.ReelIn || CheckingHunt);
    /// <summary>A stop that waits for the vendor to be left can end now, on a second one: nothing is ordered any more.</summary>
    public bool CanEndNow => leavingVendor && !VerifyingTransfer && ActiveShopper is { } buying && StopShoppingRule.EndsOnSecondStop(buying.OnStop);
    private DateTime deadline, nextSafety, nextFieldCheck;
    private readonly VendorSpending spending = new();
    private long startGil;
    private string? fieldProblem, stopAfterAction;

    public CompanyPreparation(CoreContext core)
    {
        this.core = core;
        crafter = new Crafter(core, Log) { AvailableIngredient = SpareIngredient };
        // The player can edit their saved order in the field. Check protection before each reduction.
        gatherer = new Gatherer(core, Log, automaticReduction: false);
        shopper = new Shopper(core, Log, GilLeft, spending, (item, leaveOut) => MaterialStops.OtherVendor(core, item, leaveOut));
        equipment = new CompanyPurchases(core);
        shopper.StockProblem = () => Stock.CurrencyReady() && Stock.BagsReady(verifyCollectables: true) ? null
            : L("Could not read the supplies for the next step.");
        shopper.PurchaseBlocker = (id, count, price) =>
            equipment.Before(id, count, price, reserved.GetValueOrDefault(id) == 1, boughtGear.Contains(id)) switch
            {
                GearPurchase.InChest => ArmouryMessage([id]),
                GearPurchase.InGearset => $"{Catalog.ItemName(id)}: {GearsetReason}",
                GearPurchase.Unreadable => L("Could not read the supplies for the next step."),
                _ => null,
            };
        shopper.Received = (id, count) =>
        {
            if (reserved.GetValueOrDefault(id) == 1 && CompanyOfficer.IsEquipment(id)) boughtGear.Add(id);
            // Finish this vendor's list and close its windows before handling newly bought gear.
            if (equipment.Received(id, count)) shopper.RequestPause();
        };
        hunter = new Hunter(core, Log, Usable);
        exchange = new BookBuyer(core, Log) { OtherExchange = core.Plans.OtherExchange };
        travel = new Homecoming(core, Log);
    }

    public bool Finished => step == Step.Finished;
    public bool Paused { get; private set; }
    public bool NeedsReview { get; private set; }
    public string? Failure { get; private set; }
    public string Status { get; private set; } = "";
    private GameCatalog Catalog => core.Plans.Catalog!;
    private static int InBags(uint id) => GameState.BagCount(id, false) + GameState.BagCount(id, true);
    private static void Log(string text, bool problem) => DebugLog.Write("grandcompany", (problem ? "[!] " : "") + text);
    private long? GilLeft() => spending.Remaining(core.Config.Security.MaxGilPerRun, startGil - GameState.BagCount(1));

    // Returning to the officer and replanning still belong to the same expedition.
    public void StartExpedition()
    {
        spending.Reset(core.Config.Security.MaxGilPerRun);
        boughtGear.Clear();
        shopper.ForgetTurnedAway();
        exchange.ForgetTurnedAway();
    }

    public void Begin(IReadOnlyList<CompanyRequest> fullRequests, int startingGil)
    {
        Cancel();
        requests = fullRequests;
        reserved = requests.GroupBy(r => r.ItemId).ToDictionary(g => g.Key, g => g.Sum(r => r.Quantity));
        blocked.Clear();
        inArmoury.Clear();
        sourceRetries = new();
        baitRestocks = new();
        skipped = new Dictionary<uint, string>();
        Failure = null;
        NeedsReview = false;
        startGil = startingGil;
        nextSafety = default;
        stopAfterAction = null;
        Set(Step.Plan, L("Checking the items in your bags"), TimeSpan.FromMinutes(1));
    }

    public void Tick()
    {
        if (step is Step.Idle or Step.Finished || Paused) return;
        // A sent move has its own ten-second deadline. Check both ends even if the destination
        // filled the last allowed slot. No new move or shop action on this update.
        if (VerifyingTransfer)
        {
            equipment.Observe();
            if (equipment.Tick() == GearMoveStep.Stop) TransferFailed();
            nextSafety = default;
            return;
        }
        var postDrop = CheckingHunt && hunter.ObserveDrops();
        var now = DateTime.UtcNow;
        // Only asked once the deadline has passed: it scans the object table.
        var defending = !postDrop && CheckingHunt && now >= deadline && hunter.Defending;
        var limit = CompanyHunt.Deadline(postDrop,
            postDrop && hunter.CheckDeadline(Scene.Busy ? CalmInterruption.Unobserved : null), now, deadline, defending);
        if (limit == CompanyDeadline.CombatTimeout) { End(hunter.Failure, review: true); return; }
        if (limit == CompanyDeadline.DefenceTimeout)
        {
            hunter.GiveUpDefence();
            End(hunter.Failure, review: true);
            return;
        }
        if (limit == CompanyDeadline.PreparationTimeout)
        {
            // The stop's own limit (PauseToStop): still that stop, not a preparation that took too long.
            if (leavingVendor) { FinishWorkerPause(); return; }
            if (step == Step.Learn && !pauseRequested) { Block(reading, L("the book could not be read.")); Replan(); return; }
            var timeout = L($"Timed out while preparing supplies ({Status}).");
            if (!pauseRequested && !Scene.Busy)
            {
                if (step is Step.Shop or Step.Exchange or Step.Hunt) { BoughtOrHunted(timeout); return; }
                if (step == Step.Gather) { EndField(timeout); return; }
                if (step == Step.Fish) { ReelIn(timeout); return; }
            }
            End(timeout, review: step == Step.Craft && crafter.MidCraft || LeftUnderAttack);
            return;
        }
        // Continue observing both sides during scene tasks. Only the transfer waits for an idle frame.
        if (step == Step.Shop)
        {
            // A late item can still settle the vendor's accounts. It cannot grant permission to move equipment.
            equipment.Observe(spending.ReceiptExpired(now, shopper));
            // The shopper normally settles on the item count alone. Give this same order
            // the rest of its receipt window for the matching gil debit, never a new timeout.
            if (!pauseRequested && equipment.AwaitingDebit(shopper.OrderedItem)) return;
        }
        if (Scene.Busy) return;
        if (CheckingHunt)
        {
            hunter.Tick();
            Status = hunter.Status;
            if (hunter.UnsafeToContinue) { End(hunter.Failure, review: true); return; }
            switch (CompanyHunt.AfterTick(hunter.Finished, hunter.IsPaused, pauseRequested, returningToOfficer))
            {
                case CompanyHuntAction.VisitOfficer:
                    // Resume rereads today's requests. Manual deliveries may already be off the board.
                    Cancel();
                    step = Step.Finished;
                    return;
                case CompanyHuntAction.Pause: FinishWorkerPause(); return;
                case CompanyHuntAction.Wait when step == Step.Plan || pauseRequested: return;
            }
        }
        if (pauseRequested) { TickPause(); return; }
        if (step is not (Step.Plan or Step.Learn or Step.ReelIn) && DateTime.UtcNow >= nextSafety)
        {
            nextSafety = DateTime.UtcNow.AddSeconds(2);
            if (Stock.FreeSlots() <= core.Config.Security.MinFreeSlots)
            {
                stopAfterAction = L("The bags reached the free-slot limit in Security.");
                if (ActiveShopper?.OnStop == StopShopping.EndNow) End(stopAfterAction);
                else PauseToStop();
                return;
            }
        }

        switch (step)
        {
            case Step.Plan: PlanWork(); break;
            case Step.Exchange:
                exchange.Tick();
                Status = exchange.Status;
                if (exchange.Finished) BoughtOrHunted(exchange.Failure);
                break;
            case Step.Learn: TickBook(); break;
            case Step.Shop:
                shopper.Tick();
                Status = shopper.Status;
                // Also when the rest of the list failed: the piece already bought is fetched all the same.
                if (shopper.IsPaused || shopper.Finished)
                {
                    if (equipment.NextItem is > 0 and var item)
                    {
                        if (shopper.StillLeaving()) return;
                        var name = Catalog.ItemName(item);
                        Status = CompanyPurchases.HeldUpBy(name) ?? L($"Moving {name} into your bags");
                        var result = equipment.Tick();
                        if (result == GearMoveStep.Stop) { TransferFailed(); return; }
                        if (result != GearMoveStep.Done) return;
                    }
                    if (shopper.IsPaused) shopper.Resume();
                }
                if (shopper.Finished) BoughtOrHunted(shopper.Failure);
                break;
            case Step.Hunt:
                if (hunter.Finished) BoughtOrHunted(hunter.Failure);
                break;
            case Step.Gather:
                gatherer.Tick();
                Status = gatherer.Status;
                if (gatherer.NeedsReview) { End(gatherer.Failure, review: true); return; }
                if (gatherer.OnNode || gatherer.UpkeepBusy || !TimeToCheckField()) break;
                if (gatherer.Failure != null || gatherer.Waiting && gatherer.ReduceBlocked != null ||
                    !fieldWork.Any(t => StillInField(t) && !gatherer.Unreachable.Contains(t.ItemId)))
                    EndField(gatherer.Failure ?? gatherer.ReduceBlocked);
                break;
            case Step.Fish:
                fisher!.Tick();
                Status = fisher.Status;
                if (fisher.RestockBait is var bait and not 0)
                {
                    baitRestocks.Request(bait);
                    ReelIn(null);
                    break;
                }
                if (fisher.UpkeepBusy || !TimeToCheckField()) break;
                if (fisher.Failure != null || !fisher.Running && fisher.ReduceBlocked != null ||
                    !fieldWork.Any(t => StillInField(t) && !fisher.Unreachable.Contains(t.ItemId)))
                    ReelIn(fisher.Failure ?? fisher.ReduceBlocked);
                break;
            case Step.ReelIn:
                fisher!.Tick();
                if (fisher.Busy) break;
                if (baitRestocks.Pending == 0) EndField(fieldProblem);
                else { ReleaseWorker(); Replan(); }
                break;
            case Step.Travel:
                travel.Tick();
                Status = travel.Status;
                if (!travel.Finished) break;
                if (travel.Failure != null || travel.Dropped)
                    End(travel.Failure ?? L("The saved crafting place changed during the trip."));
                else StartCrafting();
                break;
            case Step.Craft:
                crafter.Tick();
                Status = crafter.Status;
                if (crafter.Finished)
                {
                    var problem = crafter.Failure ?? crafter.History.FirstOrDefault(h => h.Skipped != null).Skipped;
                    End(problem, review: crafter.ResultNeedsReview);
                }
                break;
        }
    }

    public void Pause()
    {
        if (step is Step.Idle or Step.Finished || Paused || pauseRequested) return;
        pauseRequested = true;
        if (step == Step.Craft) crafter.RequestYield();
        if (step == Step.Fish) fisher!.RequestPause();
        if (step == Step.Shop) shopper.RequestPause();
        if (CheckingHunt) hunter.RequestPause();
        Status = L("Finishing the current action before pausing");
    }

    /// <summary>
    /// <see cref="Pause"/> for a stop: a vendor's list isn't bought to its end, nothing more is paid for. Also after a pause of the
    /// player's that would still have bought it.
    /// </summary>
    public void PauseToStop()
    {
        Pause();
        if (VerifyingTransfer || leavingVendor || ActiveShopper is not { } buying) return;
        buying.RequestPause(beforeNextPurchase: true);
        // The step's own limit is far longer, and a game that stays busy keeps the shopper from ending by itself.
        leavingVendor = true;
        deadline = DateTime.UtcNow + StopShoppingRule.Within;
    }

    private void TickPause()
    {
        switch (step)
        {
            case Step.Craft:
                crafter.Tick();
                if (crafter.ResultNeedsReview) { End(crafter.Failure, true); return; }
                if (!crafter.IsPaused && !crafter.Finished) return;
                break;
            case Step.Fish:
            case Step.ReelIn:
                fisher!.Tick();
                if (fisher.Busy || step == Step.Fish && !fisher.IsPaused && fisher.Failure == null) return;
                break;
            case Step.Gather when gatherer.NeedsReview:
                End(gatherer.Failure, review: true);
                return;
            case Step.Gather when gatherer.Failure == null && (gatherer.NodeUnderWay || gatherer.UpkeepBusy):
                gatherer.Tick();
                return;
            case Step.Shop:
                shopper.Tick();
                if (!shopper.IsPaused && !shopper.Finished) return;
                break;
        }
        FinishWorkerPause();
    }

    // The hunter's fight limit ran out under a pause after the deadline, and it stopped beside a monster still attacking.
    private bool LeftUnderAttack => CompanyHunt.PauseNeedsReview(CheckingHunt && hunter.IsPaused && hunter.PausedUnderAttack,
        DateTime.UtcNow, deadline);

    private void FinishWorkerPause()
    {
        if (LeftUnderAttack)
        {
            End(stopAfterAction ?? L("Stopped beside a monster that was still attacking you. Check the fight before starting again."), review: true);
            return;
        }
        if (stopAfterAction != null) { End(stopAfterAction); return; }
        if (!CheckingHunt || !hunter.PostDrop) ReleaseWorker();
        step = Step.Plan;
        Paused = true;
        Status = L("Paused");
    }

    public static string TransferProblem => L("Couldn't confirm the equipment transfer. Check your bags and Armoury Chest before restarting.");

    private void TransferFailed() => End(TransferProblem, review: true);

    public void InterruptQuiet()
    {
        equipment.Interrupt();
        if (CheckingHunt) hunter.InterruptQuiet();
    }

    public bool ResumeForOfficer()
    {
        if (!Paused || !hunter.PostDrop) return false;
        returningToOfficer = true;
        Paused = pauseRequested = false;
        hunter.Resume();
        Set(Step.Hunt, hunter.Status, TimeSpan.FromMinutes(1));
        return true;
    }

    public void Cancel()
    {
        ReleaseWorker();
        step = Step.Idle;
        returningToOfficer = false;
        Paused = pauseRequested = false;
    }

    private void ReleaseWorker()
    {
        equipment.Clear();
        leavingVendor = false;
        switch (step)
        {
            case Step.Exchange: exchange.Cancel(); break;
            case Step.Shop: shopper.Cancel(); break;
            case Step.Plan when hunter.PostDrop:
            case Step.Hunt: hunter.Cancel(); break;
            case Step.Gather: gatherer.Stop(); break;
            case Step.Fish:
            case Step.ReelIn:
                fisher?.Stop();
                fisher?.Dispose();
                fisher = null;
                break;
            case Step.Travel: travel.Cancel(); break;
            case Step.Craft: crafter.Release(L("the Grand Company preparation ended")); break;
        }
    }

    private void End(string? problem = null, bool review = false)
    {
        // What was just crafted may have landed in the Armoury Chest, as a purchase can.
        if (step == Step.Craft)
            inArmoury.UnionWith(jobs.Where(j => Requested(j.Recipe.ItemId) && CompanyPurchases.InChest(j.Recipe.ItemId, j.Hq).Blocks).Select(j => j.Recipe.ItemId));
        ReleaseWorker();
        var reasons = new List<string>();
        var chest = new List<uint>();
        if (!string.IsNullOrWhiteSpace(problem)) reasons.Add(problem);
        foreach (var request in requests)
        {
            var stock = CompanyOfficer.Stock(request.ItemId);
            if (stock.LargestStack >= request.Quantity) continue;
            if (inArmoury.Contains(request.ItemId)) { chest.Add(request.ItemId); continue; }
            var name = core.Plans.Catalog?.ItemName(request.ItemId) ?? L($"item {request.ItemId}");
            if (stock.NormalQuality + stock.HighQuality >= request.Quantity)
                reasons.Add(L($"{name} needs one stack of the same quality for hand-in."));
            else if (skipped.TryGetValue(request.ItemId, out var why)) reasons.Add(why);
            else reasons.Add(L($"Still short of {name} in your bags ({stock.LargestStack} of {request.Quantity})."));
        }
        if (chest.Count > 0) reasons.Add(ArmouryMessage(chest));
        Failure = reasons.Count > 0 ? string.Join(" ", reasons.Distinct()) : null;
        NeedsReview = review || CompanyPlan.OnlyArmouryLeft(requests, inArmoury, CompanyOfficer.HandInQuantity);
        Paused = pauseRequested = false;
        step = Step.Finished;
        Status = Failure ?? L("The requested items are ready");
    }

    public string? ArmouryProblem(IReadOnlyCollection<CompanyRequest> remaining)
        => CompanyPlan.OnlyArmouryLeft(remaining, inArmoury, CompanyOfficer.HandInQuantity)
            ? ArmouryMessage(remaining.Select(r => r.ItemId)) : null;

    private string ArmouryMessage(IEnumerable<uint> items)
    {
        var names = string.Join(", ", items.Distinct().Select(Catalog.ItemName));
        return L($"Check your Armoury Chest for {names}. Move only the pieces you want to hand in to your bags, then start again.");
    }

    private void Replan() => Set(Step.Plan, L("Checking the items in your bags"), TimeSpan.FromMinutes(1));

    private bool TimeToCheckField()
    {
        if (DateTime.UtcNow < nextFieldCheck) return false;
        nextFieldCheck = DateTime.UtcNow.AddMilliseconds(500);
        return true;
    }

    private void Set(Step next, string status, TimeSpan limit)
    {
        if (step == Step.Plan && hunter.PostDrop && next != Step.Plan && !returningToOfficer)
            hunter.Cancel();
        step = next;
        deadline = DateTime.UtcNow + limit;
        Status = status;
    }
}
