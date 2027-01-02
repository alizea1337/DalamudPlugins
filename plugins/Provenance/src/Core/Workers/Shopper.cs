using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Objects.Enums;
using ECommons.UIHelpers.AddonMasterImplementations;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Game.Quests;
using Provenance.Core.Logic.Run;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Workers;

/// <summary>One item to buy at one vendor.</summary>
internal sealed record Purchase(uint ItemId, int Amount, VendorOffer Offer);

/// <summary>
/// Buys from gil vendors, one NPC at a time: travel there, talk, pick the shop from the menu, buy,
/// check the bags, close. Ticked on the framework thread.
/// </summary>
internal sealed unsafe class Shopper
{
    private readonly FailureWindow failureWindow = new("Shop");
    private enum Step { Idle, Travel, Talk, Menu, Buying, Closing, Leaving, FailureCleanup, Done, Failed }

    private readonly CoreContext core;
    private readonly Action<string, bool> log;
    /// <summary>Gil this shopper may still spend (null: no limit), asked from whoever owns it before each purchase.</summary>
    private readonly Func<long?> gilBudget;
    private readonly VendorSpending? spending;
    /// <summary>Vendors stand in shops and under roofs: the buildings rules are on.</summary>
    private readonly Travel travel = new() { RoofAware = true };
    private readonly List<IGrouping<uint, Purchase>> stops = new();
    private int stopIndex;
    private Dictionary<uint, int> startCounts = new();
    private Step step = Step.Idle;
    private DateTime waitUntil;
    private int menuTry;
    private readonly VendorTalkBudget talkBudget = new();
    private readonly ArrivalLook arrival = new();
    private ulong talkActor;
    private bool pauseRequested;
    /// <summary>The pause asked for doesn't wait for the rest of this vendor's list.</summary>
    private bool pauseBeforeNext;
    /// <summary>The run-log line of the purchase sent, written once the shop's receipt arrives.</summary>
    private string? receiptLine;
    private int orderedAmount;
    private DateTime orderedAt;
    /// <summary>The can't-equip warning of the purchase under way got its Yes, which may have sent the purchase already.</summary>
    private bool warningAccepted;
    /// <summary>Leaving a vendor (its list is bought, it turned the shopper away, or a pause holds before the next purchase): its windows must be gone in time, else the shopper fails.</summary>
    private readonly WindowLeaving leaving = new();
    /// <summary>The failure came at the vendor, after it took a click: windows open since then can be that visit's.</summary>
    private bool failedAtVendor;

    /// <summary>Another vendor for an item, leaving out the NPCs named; null when there's none. Null: no other vendor is tried.</summary>
    private readonly Func<uint, IReadOnlySet<uint>, VendorOffer?>? otherVendor;
    /// <summary>NPCs that turned this shopper away (couldn't be reached, found or talked to), for as long as it lives.</summary>
    private readonly HashSet<uint> turnedAway = new();
    private readonly SecondTries again = new();

    /// <param name="gilBudget">Gil this shopper may still spend under its owner's limit (null: no limit).</param>
    /// <param name="otherVendor">
    /// Another vendor for an item, leaving out the NPCs given: when a vendor can't be reached, found or talked to, what it
    /// was to sell is bought there instead. Null: such a vendor fails the purchases.
    /// </param>
    public Shopper(CoreContext core, Action<string, bool> log, Func<long?> gilBudget, VendorSpending? spending = null,
        Func<uint, IReadOnlySet<uint>, VendorOffer?>? otherVendor = null)
    {
        this.core = core;
        this.log = log;
        this.gilBudget = gilBudget;
        this.spending = spending;
        this.otherVendor = otherVendor;
    }

    /// <summary>NPCs that turned this shopper away; a new plan prefers other vendors.</summary>
    public IReadOnlySet<uint> TurnedAway => turnedAway;

    /// <summary>A new run or session: every vendor gets its chance again.</summary>
    public void ForgetTurnedAway() => turnedAway.Clear();

    /// <summary>
    /// The items the failure belongs to: those the vendor that couldn't be reached, found or talked to was to sell (and no
    /// other vendor could). Empty when the failure isn't one vendor's (a question that isn't the shop's, a purchase the
    /// shop didn't confirm).
    /// </summary>
    public IReadOnlyCollection<uint> FailedItems { get; private set; } = [];

    public string Status { get; private set; } = "";

    private long? BudgetLeft => gilBudget();
    /// <summary>An activity may refuse the outstanding quantity at the shop's actual price before any partial purchase.</summary>
    public Func<uint, int, uint, string?>? PurchaseBlocker { get; set; }
    /// <summary>Why what is held can't be counted right now (null: it can). Waited for a moment before every purchase.</summary>
    public Func<string?>? StockProblem { get; set; }
    private readonly Logic.Scrips.ScripBagWait stockWait = new();
    /// <summary>
    /// Why an item's order is for more than is still missing (null: it isn't), asked once more before each click that commits to it.
    /// Apart from <see cref="PurchaseBlocker"/>, which also gets the order ready.
    /// </summary>
    public Func<uint, int, string?>? OrderOutdated { get; set; }
    public Func<VendorPurchase, string?>? Ordered { get; set; }
    public string? RecoveryOwner { get; set; }
    public Action<bool>? Settled { get; set; }
    /// <summary>The game confirmed a purchase: the item and how many were ordered.</summary>
    public Action<uint, int>? Received { get; set; }
    /// <summary>The item of the purchase waiting for the game's confirmation, or 0.</summary>
    public uint OrderedItem => spending?.PendingFor(this) ?? 0;
    public Func<uint, int, uint, Logic.Text.QuestionShape?>? BindPurchase { get; set; }
    private VendorPurchase? boundPurchase;
    private VendorBuyWait buyWait = new();
    public string? BuyTimeout(long now)
    {
        // Preparation doesn't tick on busy frames. Failure cleanup has its own deadline.
        if (step == Step.FailureCleanup) return failureWindow.Expired ? Status : null;
        var busy = BindPurchase != null && step == Step.Buying && Scene.Busy;
        if (buyWait.Busy(now, busy && spending?.PendingItem == 0) && buyWait.Expired(now)
            || busy && spending?.ReceiptExpired(DateTime.UtcNow, this) == true)
            return L("The shop was busy for too long. Try again.");
        return null;
    }
    private bool OtherPurchasePending => spending?.PendingItem > 0 && spending.PendingFor(this) == 0;
    public string? Failure { get; private set; }
    /// <summary>A purchase said Yes to never showed up in the bags: it may still, so the player has to look.</summary>
    public bool Unsettled { get; private set; }
    /// <summary>A window of the visit stayed open past the time for leaving it.</summary>
    private bool windowLeft;
    /// <summary>The failure is one the player has to look at before anything else goes on: <see cref="Unsettled"/>, or a window in the way.</summary>
    public bool NeedsReview => Unsettled || windowLeft;
    /// <summary>Something was ordered on this visit and isn't settled, so a purchase question still open may be its own.</summary>
    private bool orderedHere;
    /// <summary>The trip to the vendor ended because the player moved the character, another plugin steered it, or a ticket question came up.</summary>
    public bool SteeredAway => travel.StoppedByPlayer || travel.SteeringConflict || ticketAsked;
    private bool ticketAsked;
    public bool Finished => step is Step.Done or Step.Failed;
    public bool IsPaused { get; private set; }
    public bool ExactMenu { get; set; }
    public bool AtVendor => step is Step.Talk or Step.Menu or Step.Buying or Step.Closing;
    public bool WithVendor => failureWindow.WithActor;
    /// <summary>
    /// What a stop asked for now has to see to first. Only on <see cref="StopShopping.EndNow"/> does the owner end the trip itself;
    /// otherwise it calls <see cref="RequestPause"/> with <c>beforeNextPurchase</c> and ticks on until <see cref="IsPaused"/> or <see cref="Finished"/>.
    /// </summary>
    public StopShopping OnStop => StopShoppingRule.For(step is not (Step.Idle or Step.Travel or Step.Done or Step.Failed), spending, this);
    /// <summary>A stop has to wait (<see cref="OnStop"/>), and the pause it asked for hasn't taken hold yet.</summary>
    public bool MustLeaveFirst => !IsPaused && OnStop != StopShopping.EndNow;
    public int StopsTotal => stops.Count;
    public int StopNumber => Math.Min(stopIndex + 1, stops.Count);
    /// <summary>The purchases of the vendor under way and of the ones after it, in order (full amounts: the bags aren't read).</summary>
    public IEnumerable<Purchase> Ahead => stops.Skip(stopIndex).SelectMany(g => g);

    public void Begin(IEnumerable<Purchase> purchases)
    {
        stops.Clear();
        // Bought counts an item's whole gain since here, so one item is one purchase: amounts of repeats add up (first vendor).
        stops.AddRange(purchases.Where(p => p.Amount > 0).GroupBy(p => p.ItemId).Select(g => g.First() with { Amount = g.Sum(p => p.Amount) })
            .GroupBy(p => p.Offer.NpcId));
        stopIndex = 0;
        buyWait = new();
        boundPurchase = null;
        receiptLine = null;
        equipTickedAt = null;
        Failure = null;
        Unsettled = windowLeft = false;
        FailedItems = [];
        again.Reset();
        IsPaused = false;
        pauseRequested = pauseBeforeNext = false;
        startCounts = stops.SelectMany(g => g).Select(p => p.ItemId).Distinct().ToDictionary(id => id, GameState.ReceivedCount);
        foreach (var id in startCounts.Keys) armouryBefore[id] = GameState.ArmouryCount(id);
        if (stops.Count == 0) { step = Step.Done; return; }
        if (core.Recovery.Blocker is { } blocked) { Failure = Status = blocked; step = Step.Failed; return; }
        StartStop();
    }

    /// <summary>
    /// Pauses once this vendor's list is bought, or, with <paramref name="beforeNextPurchase"/>, before anything more is ordered or
    /// paid for: an order without its Yes is declined, and the vendor's windows are left. A character that sits on the way or before
    /// the vendor has answered is held there (<see cref="StopShoppingRule.PauseHoldsNow"/>); a resume sets off again.
    /// </summary>
    public void RequestPause(bool beforeNextPurchase = false)
    {
        pauseRequested = true;
        pauseBeforeNext |= beforeNextPurchase;
    }

    public void Resume()
    {
        pauseRequested = pauseBeforeNext = false;
        if (!IsPaused) return;
        IsPaused = false;
        // Paused after the last vendor: nothing is left to buy.
        if (step == Step.Done) return;
        StartStop();
    }

    private IGrouping<uint, Purchase> Stop => stops[stopIndex];

    private void StartStop()
    {
        orderedHere = false;
        unreadySince = null;
        stockWait.Reset();
        core.VendorLeaving.End();
        var offer = Stop.First().Offer;
        travel.GoTo(L($"{offer.NpcName} in {offer.PlaceName}"), offer.TerritoryId, offer.Position, 3.5f,
            () => Interact.Nearest(ObjectKind.EventNpc, id => id == offer.NpcId)?.Position, offer.Height, variedEnd: true, heightFromTable: true);
        failureWindow.Reset();
        menuTry = 0;
        StopTalkApproach();
        step = Step.Travel;
    }

    private readonly Dictionary<uint, int> armouryBefore = new();

    /// <summary>
    /// The game put what was last bought of this item in the Armoury Chest, and it is still there. A plan that goes by the bags still
    /// misses it: bought again, it would go the same way.
    /// </summary>
    public bool WentToArmoury(uint item) => armouryBefore.TryGetValue(item, out var before) && GameState.ArmouryCount(item) > before;

    /// <summary>What to tell the player about <see cref="WentToArmoury"/>.</summary>
    public static string InArmoury(string name) => L($"{name} is in your Armoury Chest. Move it to your bags, then start again.");

    private int Bought(uint item) => GameState.ReceivedCount(item) - startCounts.GetValueOrDefault(item);

    private Purchase? NextToBuy() => Stop.FirstOrDefault(p => Bought(p.ItemId) < p.Amount);

    public void Tick()
    {
        if (step == Step.FailureCleanup)
        {
            if (failureWindow.Finished(OtherPurchasePending))
            {
                EndFailed(Status);
            }
            return;
        }
        if (Finished || IsPaused || DateTime.UtcNow < waitUntil) return;
        // Before anything else at the vendor: a talk that runs out of tries now would set off for another one.
        // A trip that gave way to another plugin can't go on either.
        var held = pauseRequested && (step is Step.Travel or Step.Talk && Seat.Current() != null || step == Step.Travel && travel.SteeringConflict);
        if (StopShoppingRule.PauseHoldsNow(pauseBeforeNext, held, OnStop))
        {
            if (step == Step.Travel) { travel.Cancel(); SetOff(); return; }
            if (AtVendor) LeaveVendor();
        }
        if ((step is Step.Talk or Step.Menu) && talkBudget.Expired(DateTime.UtcNow) && !failureWindow.Open())
        {
            // A game busy with its scenes the whole time didn't turn the shopper away: no switch to another vendor for that.
            FailAtStop(L($"{Stop.First().Offer.NpcName} didn't answer."), Scene.Busy ? VendorStopFailure.Other : VendorStopFailure.Refused);
            return;
        }
        // Talking and menu entries wait out the game's scene tasks (a menu entry is a callback); the talk budget bounds it.
        // With the shop already open the step moves on to buying, which waits for itself.
        if ((step is Step.Talk or Step.Menu) && Scene.Busy && !failureWindow.Open()) { Wait(0.3); return; }
        switch (step)
        {
            case Step.Travel:
                travel.Tick();
                Status = travel.Status;
                if (travel.Current == Travel.State.Failed) { TripFailed(); return; }
                if (travel.Current == Travel.State.Arrived) { talkBudget.Start(DateTime.UtcNow); arrival.Begin(DateTime.UtcNow); step = Step.Talk; }
                return;

            case Step.Talk:
                Talk();
                return;

            case Step.Menu:
                Menu();
                return;

            case Step.Buying:
                Buy();
                return;

            case Step.Closing:
                if (!Left(CounterVisit.Leave(leaving, CounterVisit.Vendor), CounterVisit.AnyOpen(CounterVisit.Vendor))) return;
                stopIndex++;
                if (pauseRequested) { LeaveBehind(); IsPaused = true; Status = L("Paused"); pauseRequested = false; if (stopIndex >= stops.Count) step = Step.Done; return; }
                if (stopIndex >= stops.Count) { step = Step.Done; Status = L("Bought everything"); return; }
                StartStop();
                Wait(0.5);
                return;

            case Step.Leaving:
                Leave();
                return;
        }
    }

    /// <summary>
    /// After a vendor turned the shopper away, before the trip to the next one, or before a pause that doesn't wait for the rest
    /// of the list: no window of that visit may stay open (a talk, a menu, the shop, the shop's own purchase question). Talk is
    /// skipped, menus and the shop are closed, the purchase question is answered no; any other Yes/No is left alone. Bounded:
    /// windows still open when <see cref="leaving"/> runs out of time fail the shopper.
    /// </summary>
    private void Leave()
    {
        var question = Interact.IsOpen("SelectYesno");
        var open = question || CounterVisit.AnyOpen(CounterVisit.Vendor);
        var next = leaving.Next(DateTime.UtcNow, open, GameState.Occupied, Scene.Busy);
        // With nothing ordered here, a question is the player's own: it is left alone, and so are the windows under it.
        if (next == LeavingStep.Close && (!question || orderedHere))
        {
            if (question) AnswerOrder(yes: false);
            CounterVisit.Close(CounterVisit.Vendor);
        }
        if (Left(next, open)) SetOff();
    }

    /// <summary>The current stop's trip: to the next vendor, or to this one again. A pause asked for meanwhile holds here until the resume.</summary>
    private void SetOff()
    {
        if (pauseRequested) { LeaveBehind(); IsPaused = true; pauseRequested = false; Status = L("Paused"); return; }
        StartStop();
        Wait(0.5);
    }

    /// <summary>
    /// The way refused for a passing reason is asked for once more before the vendor counts as one that can't be reached; not after
    /// a ticket question, as the trip could ask for a payment again.
    /// </summary>
    private void TripFailed()
    {
        var npc = Stop.First().Offer.NpcId;
        var outOfReach = travel.SpotOutOfReach && !travel.StoppedByPlayer;
        if (outOfReach && again.Take(npc, travel.PassingRefusal, travel.AskedForTicket))
        {
            DebugLog.Write("shop", $"asking for the way to vendor {npc} once more ({travel.Failure})");
            SetOff();
            return;
        }
        FailAtStop(travel.Failure!, outOfReach ? VendorStopFailure.OutOfReach : VendorStopFailure.Other);
    }

    /// <summary>
    /// The visit's windows are gone. Held for something else past the time for leaving, the character is no reason to fail; a window
    /// still <paramref name="open"/> then is.
    /// </summary>
    private bool Left(LeavingStep step, bool open)
    {
        if (step is LeavingStep.Close or LeavingStep.Wait) { Wait(0.3); return false; }
        if (step == LeavingStep.Done || !open && !Scene.Busy) return true;
        FailedItems = [];
        windowLeft = open;
        Fail(L("A window of the last vendor stayed open; check it before resuming."));
        return false;
    }

    /// <summary>Since when the shop has been open without being ready.</summary>
    private DateTime? unreadySince;

    /// <summary>To the pause asked for through <see cref="Leave"/>. The stop stays this one, so a resume buys the rest of its list.</summary>
    private void LeaveVendor()
    {
        StopTalkApproach();
        leaving.Begin(DateTime.UtcNow, WindowLeaving.AfterTrade);
        step = Step.Leaving;
    }

    private void Talk()
    {
        var offer = Stop.First().Offer;
        if (failureWindow.Open()) { StopTalkApproach(); step = Step.Buying; return; }
        if (Interact.Menu() != null) { StopTalkApproach(); step = Step.Menu; return; }
        if (Interact.SkipTalk()) { StopTalkApproach(); Wait(0.3); return; }
        var npc = Interact.Nearest(ObjectKind.EventNpc, id => id == offer.NpcId);
        if (arrival.Waiting(npc != null, DateTime.UtcNow)) { Wait(0.3); return; }
        if (npc == null) { FailAtStop(L($"Couldn't find {offer.NpcName} here."), VendorStopFailure.Refused); return; }
        Status = L($"Talking to {offer.NpcName}");
        if (Interact.RefusalOnFoot(npc) is { } why) { FailAtStop(L($"Couldn't talk to {offer.NpcName}: {why}."), VendorStopFailure.Refused); return; }
        if (talkBudget.ClicksUsed) { FailAtStop(L($"Couldn't talk to {offer.NpcName}."), VendorStopFailure.Refused); return; }
        if (talkActor != npc.GameObjectId)
        {
            StopTalkApproach();
            talkActor = npc.GameObjectId;
        }
        var result = Interact.TryStart(npc);
        talkBudget.Observe(result);
        if (result == true) failureWindow.Contacted(npc.GameObjectId);
        Wait(result.HasValue ? 1 : 0.3);
    }

    private void StopTalkApproach()
    {
        if (talkActor != 0) Interact.StopApproach(talkActor);
        talkActor = 0;
    }

    /// <summary>Picks the shop by name; when the names don't match, tries the entries one by one.</summary>
    private void Menu()
    {
        if (failureWindow.Open()) { step = Step.Buying; return; }
        var menu = Interact.Menu();
        if (menu == null) { step = Step.Talk; Wait(0.3); return; }
        var labels = Stop.First().Offer.MenuLabels;
        if (ExactMenu)
        {
            var entry = VendorTalkBudget.ExactEntry(menu.Select(m => m.Text).ToArray(), labels, menuTry);
            if (entry < 0) { Fail(L($"Couldn't find the right shop at {Stop.First().Offer.NpcName}.")); return; }
            menuTry++;
            menu[entry].Select();
            Wait(0.6);
            return;
        }
        if (menuTry == 0 && Interact.Choose(labels)) { menuTry = 1; Wait(0.6); return; }
        // Name didn't match: try each entry (the last is usually "Cancel").
        var index = Math.Max(0, menuTry - 1);
        if (index >= menu.Count - 1) { FailAtStop(L($"Couldn't find the right shop at {Stop.First().Offer.NpcName}."), VendorStopFailure.Refused); return; }
        menu[index].Select();
        menuTry = index + 2;
        Wait(0.6);
    }

    /// <summary>The shop's own question, "Purchase … for … gil?" (Addon 3406): the only Yes/No buying answers.</summary>
    public static readonly uint[] QuestionRows = { 3406 };

    private static readonly Lazy<IReadOnlyList<Logic.Text.QuestionShape>> PurchaseQuestion = new(() => Questions.Addon(QuestionRows));

    /// <summary>
    /// The shop's warning for an item the current class can't wear, "You cannot currently equip this item. Proceed with the
    /// transaction?" and "You will never be able to equip this item. …" (Addon 11502, 11503): its Yes waits for the box
    /// "Purchase despite being unable to equip." (11504). The item is on the list for another class, so the box is ticked.
    /// </summary>
    public static readonly uint[] CannotEquipRows = { 11502, 11503 };

    private static readonly Lazy<IReadOnlyList<Logic.Text.QuestionShape>> CannotEquipQuestion = new(() => Questions.Addon(CannotEquipRows));

    // A replacement worker may only decline a saved order. Never replay a purchase or a Yes after a restart.
    public static bool DeclinePending(VendorPurchase order, Func<uint, int, uint, Logic.Text.QuestionShape?> bind)
        => AnswerBound(order, bind, null) == QuestionAnswer.Answered;

    private QuestionAnswer AnswerOrder(bool yes) => BindPurchase == null ? Questions.Answer(PurchaseQuestion.Value, yes)
        : AnswerBound(boundPurchase, BindPurchase, yes ? this : null);

    private static QuestionAnswer AnswerBound(VendorPurchase? order, Func<uint, int, uint, Logic.Text.QuestionShape?> bind,
        Shopper? buyer)
    {
        var dialog = Interact.Ready("SelectYesno");
        if (dialog == null) return QuestionAnswer.None;
        if (order == null || Scene.Busy || !order.CanDecline(FailureWindow.CurrentActor(), Interact.VisibleWindow("Shop"),
            GameState.ReceivedCount(order.Item), dialog->Id)) return QuestionAnswer.NotOurs;
        order.Dialog = dialog->Id;
        var exact = order.Bind(bind);
        var prompt = Questions.Prompt();
        if (exact == null || !exact.Fits(prompt))
        {
            LogMismatch(prompt);
            return QuestionAnswer.NotOurs;
        }
        var answer = QuestionAnswer.Unclickable;
        bool Click()
        {
            if (Scene.Busy || Interact.VisibleWindow("SelectYesno") != order.Dialog) return false;
            answer = Questions.Answer([exact], buyer != null);
            return answer == QuestionAnswer.Answered;
        }
        if (buyer == null) Click();
        else buyer.spending?.ConfirmBound(DateTime.UtcNow, buyer, order, buyer.core.Config.Save, Click);
        if (answer == QuestionAnswer.NotOurs) LogMismatch(Questions.Prompt());
        return answer;
    }

    private static void LogMismatch(string? prompt) => DebugLog.Write("shop",
        $"Yes/No left alone: purchase, prompt {VendorPurchase.Describe(prompt, PurchaseQuestion.Value)}");

    private void Settle(bool refunded)
    {
        if (boundPurchase != null) Settled?.Invoke(refunded);
        boundPurchase = null;
        orderedHere = false;
        core.Recovery.Confirm(this);
    }

    /// <summary>Yes to the shop's purchase question; another Yes/No is left alone and buying stops with the reason. True when a Yes/No was up.</summary>
    private bool AnswerPurchase()
    {
        if (spending != null && Interact.Ready("SelectYesno") != null)
        {
            if (spending.PendingFor(this) == 0) { Fail(L("A purchase question was already open before buying.")); return true; }
            if (pauseBeforeNext && OnStop == StopShopping.DeclineOrder) { DeclineOrder(); return true; }
            if (spending.CanDecline(this) && !spending.WithinLimit(core.Config.Security.MaxGilPerRun))
            {
                var name = core.Plans.Catalog!.ItemName(spending.PendingItem);
                var declined = !Scene.Busy && AnswerOrder(yes: false) == QuestionAnswer.Answered;
                if (declined)
                {
                    spending.Cancel(declined: true, this);
                    Settle(refunded: true);
                }
                Fail(declined
                    ? L($"The run reached its gil limit (Security tab) before buying {name}.")
                    : L($"The run reached its gil limit before buying {name}. Check the open question before continuing."));
                return true;
            }
            var unreadable = StockProblem?.Invoke();
            var outdated = unreadable == null ? OrderOutdated?.Invoke(spending.PendingItem, orderedAmount) : null;
            switch (StopShoppingRule.BeforeYes(spending.CanDecline(this), unreadable == null, outdated != null, DateTime.UtcNow - orderedAt))
            {
                case LastLook.Hold: Wait(0.3); return true;
                case LastLook.Decline:
                    if (TakeBack()) Fail(outdated ?? unreadable!);
                    return true;
            }
            if (BindPurchase == null && AnswerCannotEquip()) return true;
            // Before the purchase's one confirmation is used up.
            if (Questions.YesHeld()) { Wait(0.3); return true; }
            if (BindPurchase == null ? !spending.TryConfirm(DateTime.UtcNow, Scene.Busy, this)
                : Scene.Busy || boundPurchase?.ConfirmationAttempted == true)
            {
                Wait(0.3);
                return true;
            }
        }
        else if (spending == null && AnswerCannotEquip()) return true;
        switch (AnswerOrder(yes: true))
        {
            case QuestionAnswer.Answered: Wait(0.5); return true;
            case QuestionAnswer.Held: Wait(0.3); return true;
            case QuestionAnswer.NotOurs: Fail(L($"Stopped buying: {Questions.NotOursReason}.")); return true;
            case QuestionAnswer.Unclickable: Fail(L($"Stopped buying: {Questions.UnclickableReason}.")); return true;
            default: return false;
        }
    }

    /// <summary>
    /// No to the order's question before its Yes: nothing is paid. The can't-equip warning is declined as well, as its Yes could
    /// send the purchase without another question. False when neither took the No now.
    /// </summary>
    private bool SayNo() => !Scene.Busy && (AnswerOrder(yes: false) == QuestionAnswer.Answered
        || BindPurchase == null && !warningAccepted && Questions.Answer(CannotEquipQuestion.Value, yes: false) == QuestionAnswer.Answered);

    /// <summary>
    /// Declines the order after a stop. Whatever doesn't take the No now is asked again until the purchase's own time limit ends
    /// it, with its price still counted.
    /// </summary>
    private void DeclineOrder()
    {
        if (TakeBack()) LeaveVendor();
    }

    private bool TakeBack()
    {
        if (!SayNo()) { Wait(0.3); return false; }
        spending!.Cancel(declined: true, this);
        Settle(refunded: true);
        receiptLine = null;
        Wait(0.5);
        return true;
    }

    /// <summary>
    /// The warning for an item the current class can't wear, while this shopper's purchase waits: the box ticked, then Yes.
    /// It comes before the purchase question (if that follows), so it doesn't count as the purchase's one confirmation.
    /// True when it was up.
    /// </summary>
    private bool AnswerCannotEquip()
    {
        var window = Interact.Ready("SelectYesno");
        if (window == null || !Logic.Text.QuestionShape.AnyFits(Questions.Prompt(), CannotEquipQuestion.Value))
        {
            equipTickedAt = null;
            return false;
        }
        if (Scene.Busy) { Wait(0.3); return true; }
        // A tick older than a purchase may take belongs to a warning closed some other way (No, or the purchase timed out).
        if (equipTickedAt is not { } tickedAt || DateTime.UtcNow - tickedAt > EquipTickLasts)
        {
            // Once per window: a second click would untick the box.
            equipTickedAt = DateTime.UtcNow;
            DebugLog.Write("shop", Interact.TickConfirm(window) ? "can't-equip question: box ticked" : "can't-equip question: no box to tick");
            Wait(0.3);
            return true;
        }
        // The game enables the Yes button once the box is ticked. If it hasn't after a moment, the button is pressed as
        // ECommons presses one (enabled, then clicked): the box only gates the button on this side, and this question is
        // the shop's own for the purchase under way. The purchase's own time limit (12 s) ends it all.
        var forced = DateTime.UtcNow - tickedAt > TimeSpan.FromSeconds(1.5);
        if (forced ? Interact.Yes(window) : QuestSteps.Yes())
        {
            DebugLog.Write("shop", forced ? "can't-equip question: Yes pressed (its button was still greyed out)" : "can't-equip question: Yes pressed");
            equipTickedAt = null;
            warningAccepted = true;
            Wait(0.5);
        }
        else Wait(0.3);
        return true;
    }

    /// <summary>When the can't-equip warning's box was ticked (null: not yet for the warning up now).</summary>
    private DateTime? equipTickedAt;
    /// <summary>A purchase's own time limit: a tick older than this belongs to an earlier warning.</summary>
    private static readonly TimeSpan EquipTickLasts = TimeSpan.FromSeconds(12);

    private void Buy()
    {
        if (OtherPurchasePending) { Fail(L("Another vendor purchase is still pending.")); return; }
        if (spending?.PendingFor(this) is > 0 and var item)
        {
            var sent = !spending.CanDecline(this);
            var receipt = boundPurchase == null ? spending.Read(GameState.ReceivedCount(item), DateTime.UtcNow, this)
                : spending.ReadBound(boundPurchase, Stock.BagsReady() ? GameState.ReceivedCount(item) : null,
                    Stock.CurrencyReady() ? GameState.BagCount(1) : null, DateTime.UtcNow, this);
            if (receipt == ExchangeState.TimedOut)
            {
                // The can't-equip warning's Yes can send the purchase without another question.
                Unsettled = sent || warningAccepted;
                // Leave the saved order for a final check after our own shop has closed.
                if (boundPurchase is { ConfirmationAttempted: true } && !Interact.IsOpen("SelectYesno"))
                    boundPurchase = null;
                Fail(L($"The shop did not confirm the purchase of {core.Plans.Catalog!.ItemName(item)}."));
                return;
            }
            if (receipt == ExchangeState.Received)
            {
                if (receiptLine != null) log(receiptLine, false);
                receiptLine = null;
                Settle(refunded: false);
                Received?.Invoke(item, orderedAmount);
            }
        }
        if (AnswerPurchase()) return;
        if (spending?.PendingItem > 0) { Wait(0.3); return; }
        // The last order is settled: nothing more is bought.
        if (pauseBeforeNext) { LeaveVendor(); return; }
        // Before anything is counted: what is missing is worked out afresh once the bags can be read.
        var unreadable = StockProblem?.Invoke();
        switch (stockWait.Check(DateTime.UtcNow, unreadable == null))
        {
            case Logic.Scrips.ScripBagStep.Wait: Status = L("Waiting for your bags to load"); Wait(0.3); return;
            case Logic.Scrips.ScripBagStep.Stop: Fail(unreadable!); return;
        }
        var next = NextToBuy();
        // Before the menu behind a shop closed by hand: with the list bought, no entry of it is wanted any more.
        if (next == null) { leaving.Begin(DateTime.UtcNow, WindowLeaving.AfterTrade); step = Step.Closing; return; }
        var shopAddon = Interact.Ready("Shop");
        if (shopAddon != null || !Interact.IsOpen("Shop")) unreadySince = null;
        if (shopAddon == null)
        {
            if (Interact.Menu() != null)
            {
                talkBudget.ReturnedToMenu(menuTry, DateTime.UtcNow);
                step = Step.Menu;
                return;
            }
            if (Interact.IsOpen("Shop"))
            {
                if (DateTime.UtcNow - (unreadySince ??= DateTime.UtcNow) > WindowLeaving.AfterTrade)
                    FailAtStop(L($"{Stop.First().Offer.NpcName} didn't answer."), VendorStopFailure.Other);
                else Wait(0.2);
                return;
            }
            // The shop closed with nothing behind it (the player's Escape, or the game): talk to the vendor again, its menu
            // from the first entry.
            if (!talkBudget.ShopClosed(DateTime.UtcNow))
            {
                FailAtStop(L($"{Stop.First().Offer.NpcName}'s shop kept closing."), VendorStopFailure.Other);
                return;
            }
            menuTry = 0;
            step = Step.Talk;
            Wait(0.3);
            return;
        }

        var shop = new AddonMaster.Shop((nint)shopAddon);
        var items = shop.ShopItems;
        var index = Array.FindIndex(items, i => i.ItemId == next.ItemId);
        if (index < 0)
        {
            // Wrong shop of this NPC: close it and try the next menu entry.
            if (!talkBudget.TryAnotherShop(menuTry, DateTime.UtcNow))
            {
                FailAtStop(L($"Couldn't find the right shop at {Stop.First().Offer.NpcName}."), VendorStopFailure.Refused);
                return;
            }
            Interact.Close("Shop");
            step = Step.Talk;
            Wait(0.8);
            return;
        }

        var left = next.Amount - Bought(next.ItemId);
        var amount = VendorPurchase.AtOnce(left, GameState.StackSize(next.ItemId));
        if (spending != null && core.Config.Buying.VendorMaxPrice is var cap and > 0 && items[index].CostAmount > cap)
        {
            Fail(L($"The price of {core.Plans.Catalog!.ItemName(next.ItemId)} exceeds your vendor price cap."));
            return;
        }
        long gil = GameState.BagCount(1);
        if (BudgetLeft is { } budget) gil = Math.Min(gil, budget);
        if (PurchaseBlocker?.Invoke(next.ItemId, left, checked((uint)items[index].CostAmount)) is { } why)
        {
            Fail(why);
            return;
        }
        var cost = (long)items[index].CostAmount * amount;
        if (cost > gil)
        {
            amount = (int)Math.Min(amount, gil / Math.Max(1, items[index].CostAmount));
            if (amount <= 0)
            {
                Fail(BudgetLeft is { } budgetLeft && budgetLeft < GameState.BagCount(1)
                    ? L($"The run reached its gil limit (Security tab) before buying {core.Plans.Catalog!.ItemName(next.ItemId)}.")
                    : L($"Not enough gil for {core.Plans.Catalog!.ItemName(next.ItemId)}."));
                return;
            }
        }
        Status = L($"Buying {amount}× {core.Plans.Catalog!.ItemName(next.ItemId)}");
        var held = GameState.ReceivedCount(next.ItemId);
        VendorPurchase? order = null;
        // The purchase is a callback: never while the game has scene tasks pending, and not for longer than the wait allows.
        var now = Environment.TickCount64;
        if (buyWait.Busy(now, Scene.Busy))
        {
            if (buyWait.Expired(now)) Fail(L("The shop was busy for too long. Try again."));
            else Wait(0.2);
            return;
        }
        if (BindPurchase != null)
        {
            order = new VendorPurchase(next.ItemId, amount, checked((uint)items[index].CostAmount), held,
                FailureWindow.CurrentActor(), shopAddon->Id, GameState.BagCount(1));
            if (!WithVendor || order.Shop == 0 || spending == null || Ordered == null || !Stock.BagsReady()
                || !Stock.CurrencyReady() || order.Bind(BindPurchase) == null)
            {
                Fail(L("The purchase question could not be verified."));
                return;
            }
        }
        if (spending != null && !core.Recovery.Record(this, ActionKind.Purchase, next.ItemId, amount, held,
            (long)amount * items[index].CostAmount, activity: RecoveryOwner))
        {
            Fail(ActionReview.CouldNotRecord);
            return;
        }
        if (order != null && Ordered?.Invoke(order) is { } problem)
        {
            core.Recovery.Confirm(this);
            Fail(problem);
            return;
        }
        boundPurchase = order;
        orderedAmount = amount;
        orderedAt = DateTime.UtcNow;
        warningAccepted = false;
        spending?.Order(next.ItemId, held, amount, items[index].CostAmount, DateTime.UtcNow, this);
        if (boundPurchase != null && buyWait.Busy(Environment.TickCount64, Scene.Busy))
        {
            spending?.Cancel(declined: true, this);
            Settle(refunded: true);
            Wait(0.2);
            return;
        }
        orderedHere = true;
        items[index].Select(amount);
        buyWait.Sent();
        // With a receipt to wait for, the line waits for it: a declined or unconfirmed purchase bought nothing.
        var bought = L($"Bought {amount}× {core.Plans.Catalog!.ItemName(next.ItemId)} from {next.Offer.NpcName}.");
        if (spending == null) log(bought, false);
        else receiptLine = bought;
        Wait(1.2);
    }

    public void Cancel()
    {
        StopTalkApproach();
        travel.Cancel();
        var mayClose = !ExactMenu || Services.ClientState.IsLoggedIn && !Scene.Busy && WithVendor;
        if (spending?.PendingFor(this) > 0)
        {
            var declined = mayClose && spending.CanDecline(this) && Services.ClientState.IsLoggedIn && SayNo();
            spending.Cancel(declined, this);
            if (declined) Settle(refunded: true);
        }
        if (mayClose && !OtherPurchasePending && boundPurchase == null && !IsPaused)
        {
            if (AtVendor) Interact.Close("Shop");
            if (AtVendor || step == Step.Leaving
                || failedAtVendor && (step == Step.FailureCleanup || step == Step.Failed && !leaving.Late(DateTime.UtcNow))) LeaveBehind();
        }
        step = Step.Idle;
    }

    /// <summary>
    /// Nobody ticks the shopper from here on: what this visit leaves open, or what comes back, is <see cref="VendorLeaving"/>'s to
    /// close. A shop with an exact menu path (a relic's) stays as it is for the player to check.
    /// </summary>
    private void LeaveBehind()
    {
        if (!ExactMenu && failureWindow.HadContact) core.VendorLeaving.Begin(failureWindow.Actor, step == Step.Talk ? waitUntil : null);
    }

    /// <summary>
    /// This stop failed (0.36.1 report: the game kept refusing the talk to Pasdevillet across his stall's counter). When the
    /// vendor is to blame (<see cref="VendorSwitch"/>) and every item still to buy there has another vendor, those are bought
    /// there instead, once this visit's windows are gone; otherwise the shopper fails, and the failure belongs only to the items
    /// no other vendor sells (none for a failure any trip could meet: the player stopping it, a teleport, a timeout).
    /// </summary>
    private void FailAtStop(string message, VendorStopFailure why)
    {
        StopTalkApproach();
        var npc = Stop.First().Offer;
        var left = Stop.Where(p => Bought(p.ItemId) < p.Amount).ToList();
        if (why != VendorStopFailure.Other) turnedAway.Add(npc.NpcId);
        var plan = VendorSwitch.Plan(left.Select(p => p.ItemId).ToList(), item => otherVendor?.Invoke(item, turnedAway), why);
        // An exact menu path's windows stay for the player to check (LeaveBehind), so nothing is bought elsewhere while one is open.
        if (plan.Switch && !(spending?.PendingFor(this) > 0) && !(ExactMenu && CounterVisit.AnyOpen(CounterVisit.Vendor)))
        {
            travel.Cancel();
            var offers = plan.Moved.ToDictionary(m => m.Item, m => m.Offer);
            var instead = left.Select(p => p with { Offer = offers[p.ItemId] }).ToList();
            var names = string.Join(", ", left.Select(p => core.Plans.Catalog!.ItemName(p.ItemId)).Distinct());
            var others = string.Join(", ", instead.Select(p => p.Offer.NpcName).Distinct());
            log(L($"{message.TrimEnd('.')}; buying {names} from {others} instead."), false);
            // The stops after this one stay; one of them may be the new vendor already.
            var rest = instead.Concat(stops.Skip(stopIndex + 1).SelectMany(g => g)).GroupBy(p => p.Offer.NpcId).ToList();
            stops.RemoveRange(stopIndex, stops.Count - stopIndex);
            stops.AddRange(rest);
            leaving.Begin(DateTime.UtcNow, WindowLeaving.Within);
            step = Step.Leaving;
            return;
        }
        FailedItems = plan.Stranded;
        Fail(message);
    }

    private void Fail(string message)
    {
        StopTalkApproach();
        spending?.Cancel(declined: false, this);
        ticketAsked = travel.TicketFailure != null; // forgotten once the trip is cancelled
        travel.Cancel();
        Status = message;
        failedAtVendor = AtVendor && failureWindow.HadContact;
        if (boundPurchase == null && failureWindow.Begin())
        {
            step = Step.FailureCleanup;
            return;
        }
        EndFailed(message);
    }

    private void EndFailed(string message)
    {
        Failure = message;
        step = Step.Failed;
        leaving.Begin(DateTime.UtcNow, WindowLeaving.Within);
    }

    /// <summary>
    /// After a failure at the vendor, for an owner that goes on without the purchase: true while that visit's talk, menu or shop is still
    /// being left or the game holds the character, for <see cref="WindowLeaving.Within"/> at most (what is open then stays open). A question is
    /// never answered here. Before the vendor took a click nothing is touched: a window open then isn't this visit's.
    /// </summary>
    public bool StillLeaving()
    {
        if (step != Step.Failed || !failedAtVendor || leaving.Late(DateTime.UtcNow)) return false;
        if (DateTime.UtcNow < waitUntil) return true;
        if (CounterVisit.Leave(leaving, CounterVisit.Vendor) is LeavingStep.Done or LeavingStep.TimedOut) return false;
        Wait(0.3);
        return true;
    }

    private void Wait(double seconds) => waitUntil = DateTime.UtcNow.AddSeconds(seconds);
}
