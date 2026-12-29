using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Objects.Enums;
using ECommons.Automation;
using ECommons.Automation.UIInput;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Run;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Workers;

/// <summary>Something to buy at one exchange: a book or tome (one), or a material (as many as <paramref name="Amount"/>).</summary>
internal sealed record BookOrder(uint ItemId, ExchangeOffer Offer, int Amount = 1);

/// <summary>
/// Buys master books, folklore tomes and materials with scrips or tokens: travel to the exchange, talk, pick
/// the menu entry, then in the exchange window pick the page and subpage (scrip exchanges) or the row (plain
/// exchanges), confirm, and check the bags; for a material again until the amount is in (at most 99 at a time).
/// Everything sold in one window is bought in one visit (<see cref="ExchangeVisits"/>): the window stays open from one
/// thing to the next and closes once at the end.
/// Window handling follows GatherBuddy Reborn's Vulcan vendor code (Apache-2.0). Ticked on the framework thread.
/// </summary>
internal sealed unsafe class BookBuyer
{
    private enum Step { Idle, Destination, Travel, Talk, Menu, Window, Closing, Leaving, Done, Failed }

    private static readonly string[] Windows = { "InclusionShop", "ShopExchangeCurrency", "ShopExchangeItem" };
    private static readonly string[] Dialogs = { "ShopExchangeItemDialog", "ShopExchangeCurrencyDialog" };

    private readonly CoreContext core;
    private readonly Action<string, bool> log;
    /// <summary>Vendors stand in shops and under roofs: the buildings rules are on.</summary>
    private readonly Travel travel = new() { RoofAware = true };
    private IExchangeTrip? destination;
    private readonly Queue<BookOrder> orders = new();
    private Step step = Step.Idle;
    private DateTime waitUntil;
    private DateTime deadline;
    private int talkTries;
    private readonly ArrivalLook arrival = new();
    /// <summary>The exchange window is gone: the vendor's talk or menu may come back until the game lets the character go.</summary>
    private readonly WindowLeaving leaving = new();
    private int menuTry;
    private ExchangePurchase? purchase;
    /// <summary>Finds the page and subpage of the current order in a scrip exchange; a new one for each order and each newly opened window.</summary>
    private InclusionSearch? search;
    private int startCount;
    private long spent;
    /// <summary>The exchanges something couldn't be bought at since <see cref="ForgetTurnedAway"/>.</summary>
    private readonly HashSet<uint> turnedAway = new();
    /// <summary>How many of them this shopping list found out.</summary>
    private int refusals;
    private readonly SecondTries again = new();
    /// <summary>The current order's exchange window opened: from here on it is bought there or not at all.</summary>
    private bool windowOpened;
    /// <summary>The exchange window hands over at most this many in one go.</summary>
    private const int MaxPerExchange = 99;
    private bool pauseRequested;
    private bool settleOnly;
    /// <summary>What the bags held of the things still to buy when a pause took hold.</summary>
    private Dictionary<uint, int> heldAtPause = new();

    public BookBuyer(CoreContext core, Action<string, bool> log)
    {
        this.core = core;
        this.log = log;
    }

    public string Status { get; private set; } = "";
    public string? Failure { get; private set; }
    public bool Finished => step is Step.Done or Step.Failed;
    public bool NeedsReview { get; private set; }
    /// <summary>Held by a pause before the trip to another exchange.</summary>
    public bool IsPaused { get; private set; }
    /// <summary>A shop with an exact menu path may accept only the menu labels from its own game script.</summary>
    public bool ExactMenu { get; init; }
    /// <summary>Another exchange that sells the same for the same price, for an owner that lets the trip change; null when there is none.</summary>
    public Func<ExchangeOffer, IReadOnlySet<uint>, ExchangeOffer?>? OtherExchange { get; init; }
    /// <summary>Persists one expedition exchange. The visit ends after the confirmed trade so the owner can settle it.</summary>
    public Func<int, int, int, bool>? BeforeExchange { get; init; }
    /// <summary>Ordered units observed in the bags after a confirmed purchase, including multi-unit packs.</summary>
    public Action<uint, long>? Received { get; init; }

    /// <summary>A new run: every exchange gets its chance again.</summary>
    public void ForgetTurnedAway() => turnedAway.Clear();

    public void Begin(IEnumerable<BookOrder> books)
    {
        var list = books.ToList();
        var elsewhere = VendorSwitch.Avoid(list.Select(b => (b.ItemId, b.Offer.NpcId)), turnedAway,
            item => OtherExchange?.Invoke(list.First(b => b.ItemId == item).Offer, turnedAway));
        orders.Clear();
        foreach (var b in InBuyingOrder(list.Select(b => elsewhere.TryGetValue(b.ItemId, out var offer) ? b with { Offer = offer } : b))) orders.Enqueue(b);
        refusals = 0;
        again.Reset();
        Failure = null;
        NeedsReview = false;
        IsPaused = pauseRequested = settleOnly = Unsettled = false;
        if (orders.Count == 0) { step = Step.Done; return; }
        StartOrder();
    }

    /// <summary>The order <see cref="Begin"/> buys a shopping list in: one visit per exchange window.</summary>
    public static List<BookOrder> InBuyingOrder(IEnumerable<BookOrder> books) => ExchangeVisits.Arrange(books, b => Stop(b.Offer));

    public void Cancel()
    {
        if (!Finished && step != Step.Idle) Interact.StopApproach();
        destination?.Cancel();
        destination = null;
        travel.Cancel();
        if (AtExchange) CloseWindows();
        // Nothing is closed under a question that isn't the exchange's.
        if (step == Step.Leaving && !Interact.IsOpen("SelectYesno")) CounterVisit.Close(CounterVisit.Vendor);
        if (!Finished) step = Step.Idle;
        IsPaused = pauseRequested = false;
    }

    /// <summary>
    /// What this exchange still sells is bought first; the trip to another one waits for <see cref="Resume"/>. A character that sits on
    /// the way is held there: it can't travel, and the failed trip would end the run.
    /// </summary>
    public void RequestPause() => pauseRequested = true;

    /// <summary>
    /// The exchange is open (one sent may not be answered yet), or it and the menu behind it are being left, or the game is too busy
    /// for a window to be closed: a stop asks for <see cref="SettleOnly"/> and ticks on until this ends (each has its own time limit),
    /// then cancels.
    /// </summary>
    public bool MustSettleFirst => step is Step.Window or Step.Closing or Step.Leaving || AtExchange && Scene.Busy;

    /// <summary>Nothing more is bought: an exchange not confirmed yet is declined, a confirmed one waited for, then the windows are left.</summary>
    public void SettleOnly() => settleOnly = true;

    /// <summary>A confirmed exchange never showed up in the bags: it may still, so the player has to look.</summary>
    public bool Unsettled { get; private set; }

    public void Resume()
    {
        pauseRequested = false;
        if (!IsPaused) return;
        IsPaused = false;
        var left = orders.Select(b => b with
        {
            Amount = ExchangeVisits.LeftAfterPause(b.Amount, heldAtPause.GetValueOrDefault(b.ItemId), GameState.ReceivedCount(b.ItemId),
                PlanService.BookLearned(b.ItemId, core.Plans.Catalog!) == true),
        }).Where(b => b.Amount > 0).ToList();
        orders.Clear();
        foreach (var b in left) orders.Enqueue(b);
        if (orders.Count == 0) { step = Step.Done; return; }
        StartOrder();
    }

    /// <summary>On from the exchange just left (or given up) to the next order, where no pause holds.</summary>
    private void GoOn(ExchangeOffer from)
    {
        if (ExchangeVisits.HoldsBefore(pauseRequested, Stop(from), Stop(Current.Offer))) Hold();
        else StartOrder();
    }

    /// <summary>To the pause, with nothing of the orders left bought yet: a resume counts what came into the bags meanwhile.</summary>
    private void Hold()
    {
        pauseRequested = false;
        IsPaused = true;
        heldAtPause = orders.Select(b => b.ItemId).Distinct().ToDictionary(id => id, GameState.ReceivedCount);
        step = Step.Travel; // this exchange is behind: a window opened during the pause is the player's
        Status = L("Paused");
    }

    private BookOrder Current => orders.Peek();
    private static ExchangeStop Stop(ExchangeOffer o) => new(o.NpcId, o.TerritoryId, o.InclusionShopId, o.SpecialShopId, o.CategoryId, o.SubPage);
    private string Name(uint item) => core.Plans.Catalog?.ItemName(item) ?? "item " + item;

    private bool OfferFits => Current.Offer is var o && o.ItemId == Current.ItemId && o.Cost > 0 && o.Units != 0;

    private void StartOrder()
    {
        var o = Current.Offer;
        if (!OfferFits) { Fail(L("The exchange offer does not match the requested item.")); return; }
        if (Services.ClientState.TerritoryType != o.TerritoryId && o.StartTrip != null)
        {
            if (o.DestinationOpen?.Invoke() == false) { Fail(L($"The route to {o.PlaceName} is locked.")); return; }
            destination = o.StartTrip();
            deadline = DateTime.UtcNow.AddMinutes(6);
            step = Step.Destination;
            return;
        }
        Approach();
    }

    private void Approach()
    {
        var o = Current.Offer;
        travel.GoTo(L($"{o.NpcName} in {o.PlaceName}"), o.TerritoryId, o.Position, 3.5f,
            () => Interact.Nearest(ObjectKind.EventNpc, id => id == o.NpcId)?.Position, o.Height, variedEnd: true, heightFromTable: true);
        talkTries = 0;
        menuTry = 0;
        windowOpened = false;
        purchase = null;
        search = null;
        startCount = GameState.ReceivedCount(Current.ItemId);
        spent = 0;
        step = Step.Travel;
    }

    public void Tick()
    {
        if (Finished || IsPaused || step == Step.Idle || DateTime.UtcNow < waitUntil) return;
        if (step == Step.Destination && destination != null)
        {
            if (DateTime.UtcNow >= deadline) { Cancel(); Fail(L("Travel to the exchange took too long.")); return; }
            destination.Tick();
            Status = destination.Status;
            if (!destination.Finished) return;
            var problem = destination.Failure;
            destination = null;
            if (problem != null || Services.ClientState.TerritoryType != Current.Offer.TerritoryId)
                Fail(problem ?? L("The expedition exchange is in a different area."));
            else Approach();
            return;
        }
        // Leaving has a time limit of its own.
        if (step is not (Step.Travel or Step.Leaving))
        {
            if (DateTime.UtcNow >= deadline)
            {
                if (Dialogs.Any(Interact.IsOpen) || Interact.IsOpen("SelectYesno")) LeaveConfirmation("the visit ran out of time with a confirmation open");
                else Fail(L($"The exchange did not finish buying {Name(Current.ItemId)}."));
                return;
            }
            if (Scene.Busy) return;
        }
        switch (step)
        {
            case Step.Travel:
                if (pauseRequested && (Seat.Current() != null || travel.SteeringConflict)) { travel.Cancel(); Hold(); return; }
                travel.Tick();
                Status = travel.Status;
                if (travel.Current == Travel.State.Failed) { TripFailed(); return; }
                if (travel.Current == Travel.State.Arrived) { arrival.Begin(DateTime.UtcNow); step = Step.Talk; deadline = DateTime.UtcNow.AddSeconds(60); }
                return;
            case Step.Talk: Talk(); return;
            case Step.Menu: Menu(); return;
            case Step.Window: Window(); return;
            case Step.Closing:
                CloseWindows();
                if (step == Step.Failed) return;
                if (Windows.Any(Interact.IsOpen) || Dialogs.Any(Interact.IsOpen)) { Wait(0.3); return; }
                leaving.Begin(DateTime.UtcNow, WindowLeaving.AfterTrade, WindowLeaving.MenuBackWithin);
                step = Step.Leaving;
                return;
            case Step.Leaving:
                if (CounterVisit.Leave(leaving, CounterVisit.Vendor) is LeavingStep.Close or LeavingStep.Wait) { Wait(0.3); return; }
                // An expedition's owner settles its exchange itself, whatever stays open.
                if (BeforeExchange == null && CounterVisit.AnyOpen(CounterVisit.Vendor))
                {
                    Fail(L("A window of the last vendor stayed open; check it before resuming."), leaveWindows: true);
                    return;
                }
                if (settleOnly) { step = Step.Done; return; }
                var bought = orders.Dequeue();
                if (orders.Count == 0) { step = Step.Done; Status = BeforeExchange == null ? L("Bought everything") : L("Exchange complete"); return; }
                GoOn(bought.Offer);
                Wait(0.5);
                return;
        }
    }

    /// <summary>
    /// As the <see cref="Shopper"/>'s: the way refused for a passing reason is asked for once more, not after a ticket question. A
    /// pause asked for meanwhile still waits for what this exchange sells.
    /// </summary>
    private void TripFailed()
    {
        var npc = Current.Offer.NpcId;
        var outOfReach = travel.SpotOutOfReach && !travel.StoppedByPlayer;
        if (outOfReach && again.Take(npc, travel.PassingRefusal, travel.AskedForTicket))
        {
            Trace($"asking for the way to exchange vendor {npc} once more ({travel.Failure})");
            Approach();
            return;
        }
        FailAtExchange(travel.Failure!, outOfReach ? VendorStopFailure.OutOfReach : VendorStopFailure.Other);
    }

    private bool WindowOpen => Windows.Any(w => Interact.Ready(w) != null);
    /// <summary>The visit's own windows may be open: a Yes/No in the way of closing them may be the exchange's. On the way there, and once all is bought, it isn't.</summary>
    private bool AtExchange => step is Step.Talk or Step.Menu or Step.Window or Step.Closing;

    private void Talk()
    {
        var o = Current.Offer;
        if (WindowOpen) { OpenedWindow(); return; }
        // A menu entry opened something else (a gil shop): close it, the next talk tries the next entry.
        if (Interact.Ready("Shop") != null) { Interact.Close("Shop"); menuTry = Math.Max(menuTry, 1); Wait(0.6); return; }
        if (Interact.Menu() != null) { step = Step.Menu; return; }
        if (Interact.SkipTalk()) { Wait(0.3); return; }
        var npc = Interact.Nearest(ObjectKind.EventNpc, id => id == o.NpcId);
        if (arrival.Waiting(npc != null, DateTime.UtcNow)) { Wait(0.3); return; }
        if (npc == null) { FailAtExchange(L($"Couldn't find {o.NpcName} here."), VendorStopFailure.Refused); return; }
        Status = L($"Talking to {o.NpcName}");
        if (Interact.RefusalOnFoot(npc) is { } why) { FailAtExchange(L($"Couldn't talk to {o.NpcName}: {why}."), VendorStopFailure.Refused); return; }
        if (talkTries >= VendorTalkBudget.MaxClicks) { FailAtExchange(L($"Couldn't talk to {o.NpcName}."), VendorStopFailure.Refused); return; }
        // Only clicks sent count: while the character steps to a better spot, none goes out.
        var sent = Interact.TryStart(npc);
        if (sent.HasValue) talkTries++;
        Wait(sent.HasValue ? 1 : 0.3);
    }

    /// <summary>Picks the entry by name; when nothing matches, tries the entries one by one.</summary>
    private void Menu()
    {
        if (WindowOpen) { OpenedWindow(); return; }
        var menu = Interact.Menu();
        if (menu == null) { step = Step.Talk; Wait(0.3); return; }
        if (ExactMenu || Current.Offer.ExactMenu)
        {
            var matches = menu.Where(m => Current.Offer.MenuLabels.Any(label => MenuText.Same(m.Text, label))).ToArray();
            if (matches.Length != 1) { Fail(L($"The expected exchange is unavailable at {Current.Offer.NpcName}.")); return; }
            matches[0].Select();
            Wait(0.6);
            return;
        }
        if (menuTry == 0 && Interact.Choose(Current.Offer.MenuLabels)) { menuTry = 1; Wait(0.6); return; }
        var index = Math.Max(0, menuTry - 1);
        if (index >= menu.Count - 1) { Fail(L($"Couldn't find the exchange at {Current.Offer.NpcName}.")); return; }
        menu[index].Select();
        menuTry = index + 2;
        Wait(0.6);
    }

    /// <summary>A fresh window starts on its own page: the search starts again.</summary>
    private void OpenedWindow()
    {
        step = Step.Window;
        windowOpened = true;
        search = null;
    }

    private void Window()
    {
        var order = Current;
        var o = order.Offer;
        var name = Name(order.ItemId);

        var owned = GameState.ReceivedCount(order.ItemId);
        var state = purchase?.Read(owned, DateTime.UtcNow);
        if (Interact.IsOpen("SelectYesno") || Dialogs.All(Interact.IsOpen)) { LeaveConfirmation(Interact.IsOpen("SelectYesno") ? "a Yes/No question is open" : "both confirmations are open"); return; }
        foreach (var d in Dialogs)
        {
            if (!Interact.IsOpen(d)) continue;
            var dialog = Interact.Ready(d);
            if (dialog == null) return;
            if (purchase == null || state == ExchangeState.TimedOut) { LeaveConfirmation(purchase == null ? $"{d} open with no purchase sent" : $"{d}: the purchase timed out"); return; }
            if (DialogMismatch(purchase, d, dialog) is { } mismatch)
            {
                // It may still be filling in: look again for a moment, never clicking meanwhile.
                if (purchase.MayRecheck(DateTime.UtcNow)) { Wait(0.1); return; }
                LeaveConfirmation($"{d}: {mismatch}");
                return;
            }
            purchase.ChecksPassed();
            if (settleOnly && !purchase.Confirmed)
            {
                if (!Scene.Busy && PressCancel(d, dialog)) purchase.CancelPressed();
                return;
            }
            var button = d == "ShopExchangeItemDialog" ? new AddonMaster.ShopExchangeItemDialog(dialog).ExchangeButton
                : new AddonMaster.ShopExchangeCurrencyDialog(dialog).ExchangeButton;
            if (state == ExchangeState.Waiting && purchase.TryConfirm(DateTime.UtcNow, Scene.Busy, Interact.ButtonReady(button))) button->ClickAddonButton(dialog);
            return;
        }
        purchase?.DialogClosed();
        if (state != ExchangeState.Received && settleOnly && purchase is { Declined: true })
        {
            purchase = null;
            if (BeforeExchange == null) core.Recovery.Confirm(this);
        }
        else if (state == ExchangeState.TimedOut)
        {
            Fail(L($"The exchange did not hand over {name}."));
            return;
        }
        if (state == ExchangeState.Received)
        {
            var received = purchase!;
            purchase = null;
            spent += received.Cost;
            Received?.Invoke(order.ItemId, received.Outputs);
            if (BeforeExchange == null) core.Recovery.Confirm(this);
            search?.Bought();
            deadline = DateTime.UtcNow.AddSeconds(60);
        }
        if (purchase != null || Scene.Busy) return;
        if (settleOnly) { step = Step.Closing; deadline = DateTime.UtcNow.AddSeconds(10); return; }
        var got = Math.Max(0, owned - startCount);
        if (ExchangePurchase.VisitComplete(order.Amount, got, spent, BeforeExchange != null))
        {
            log(got == 1 ? L($"Bought {name} for {spent:N0} {o.CurrencyName}.")
                : L($"Bought {got:N0} {name} for {spent:N0} {core.Plans.Catalog?.ItemNamePlural(o.CurrencyItemId) ?? o.CurrencyName}."), false);
            if (ExchangeVisits.StaysOpen(BeforeExchange != null, Stop(o), orders.Count > 1 ? Stop(orders.ElementAt(1).Offer) : null)) { NextInWindow(); return; }
            step = Step.Closing;
            deadline = DateTime.UtcNow.AddSeconds(10);
            return;
        }
        var have = GameState.CurrencyCount(o.CurrencyItemId);
        if (have < o.Cost) { Fail(L($"{name} costs {o.Cost:N0} {o.CurrencyName}; you have {have:N0}.")); return; }
        // As many as are still wanted, what the scrips at hand pay for, and the window takes at once.
        Status = order.Amount == 1 ? L($"Buying {name} for {o.Cost:N0} {o.CurrencyName}") : L($"Buying {name} ({got:N0} of {order.Amount:N0})");

        if (Interact.Ready("InclusionShop") is var shop && shop != null)
        {
            // The game takes page and tab numbers without checking them; only numbers the live window lists are sent.
            if (o.InclusionShopId == 0 || o.CategoryId == 0 || o.SubPage < 1)
            {
                Trace($"InclusionShop open, but the offer for item {order.ItemId} has no page in one (shop {o.InclusionShopId}, category {o.CategoryId}, subpage {o.SubPage})");
                Fail(L($"Couldn't find {name} in the exchange at {o.NpcName}."));
                return;
            }
            search ??= new InclusionSearch(new(o.InclusionShopId, o.CategoryId, o.SubPage));
            var view = ExchangeWindow.InclusionView(shop);
            var move = search.Next(view);
            switch (move.Action)
            {
                case InclusionAction.Wait:
                    // The first wait for a tab's list says what the window lists, so a report shows why it didn't agree.
                    if (search.ListWaits == 1 && move.Value > 0)
                        Trace($"InclusionShop {o.InclusionShopId}, item {order.ItemId}: waiting, {move.Why} (shop subpage index {ExchangeWindow.SelectedSubPageIndex()}): "
                            + InclusionSearch.Describe(ExchangeWindow.InclusionRows(shop), order.ItemId));
                    Wait(0.3);
                    return;
                case InclusionAction.Fail:
                    Trace($"InclusionShop {o.InclusionShopId}, item {order.ItemId}: stopped, {move.Why}");
                    Fail(L($"Couldn't find {name} in the exchange at {o.NpcName}."));
                    return;
                case InclusionAction.SelectCategory:
                    Trace($"InclusionShop {o.InclusionShopId}, item {order.ItemId}: callback 12 (page) {move.Value}: {move.Why}");
                    Callback.Fire(shop, true, 12, (uint)move.Value);
                    Wait(0.8);
                    return;
                case InclusionAction.SelectTab:
                    Trace($"InclusionShop {o.InclusionShopId}, item {order.ItemId}: callback 13 (subpage tab) {move.Value}: {move.Why}");
                    Callback.Fire(shop, true, 13, (uint)move.Value);
                    Wait(0.8);
                    return;
            }
            if (ExchangeWindow.Find(ExchangeShop.Inclusion, shop, o, core.Plans.Catalog!) is not { } row || !InclusionSearch.RowListed(view, row.Index))
            {
                Trace($"InclusionShop {o.InclusionShopId}, item {order.ItemId}: not on tab {move.Value} ({move.Why}): "
                    + InclusionSearch.Describe(ExchangeWindow.InclusionRows(shop), order.ItemId));
                search.NotOnThisTab();
                return;
            }
            if (ExchangeWindow.InclusionRows(shop) is { } rows)
                foreach (var r in rows)
                    if (r.Position == row.Index && r.EntryCurrency != o.CurrencyItemId)
                        Trace($"InclusionShop {o.InclusionShopId}, item {order.ItemId}: note, the shop entry's cost reads as item {r.EntryCurrency}, the window shows {r.Currency}");
            Submit(row, shop, owned, got, have);
            return;
        }

        foreach (var kind in new[] { ExchangeShop.Currency, ExchangeShop.Item })
        {
            var exchange = Interact.Ready(ExchangeWindow.Name(kind));
            if (exchange == null) continue;
            if (ExchangeWindow.Find(kind, exchange, o, core.Plans.Catalog!) is not { } row)
            { CloseWindows(); step = Step.Talk; menuTry = Math.Max(menuTry, 1); Wait(0.8); return; }
            Submit(row, exchange, owned, got, have);
            return;
        }
        // The window closed while the visit went on (the game or the player): talk again; a new window is searched afresh.
        if (!Windows.Any(Interact.IsOpen) && ExchangeVisits.ReopensClosedWindow(BeforeExchange != null))
        {
            Trace($"the exchange window closed before item {order.ItemId} was bought; talking to {o.NpcName} again");
            step = Step.Talk;
            menuTry = 0;
            Wait(0.5);
            return;
        }
        Wait(0.3);
    }

    /// <summary>
    /// The next thing is sold in the window already open (0.37.1 report: every tome was its own visit, the window closing
    /// and opening again each time): it is bought there, from the page and tab still shown when they are its own.
    /// </summary>
    private void NextInWindow()
    {
        orders.Dequeue();
        if (!OfferFits) { Fail(L("The exchange offer does not match the requested item.")); return; }
        var o = Current.Offer;
        Trace($"staying in the window for item {Current.ItemId} (shop {o.InclusionShopId}, category {o.CategoryId}, subpage {o.SubPage}, special shop {o.SpecialShopId})");
        purchase = null;
        search = o.InclusionShopId != 0 ? InclusionSearch.InSameVisit(new(o.InclusionShopId, o.CategoryId, o.SubPage)) : null;
        startCount = GameState.ReceivedCount(Current.ItemId);
        spent = 0;
        deadline = DateTime.UtcNow.AddSeconds(60);
        // The window redraws its list after a purchase: a moment before reading it for the next one.
        Wait(0.5);
    }

    private void Submit(ExchangeRow row, AtkUnitBase* shop, int owned, int got, int have)
    {
        if (Scene.Busy) return;
        var transactions = ((long)Current.Amount - got + row.Units - 1) / row.Units;
        var perStack = Math.Max(1, GameState.StackSize(row.Item) / Math.Max(1, (int)row.Units));
        var amount = (int)Math.Min(Math.Min(transactions, Math.Min(MaxPerExchange, perStack)), have / row.Price);
        if (amount <= 0) return;
        bool Record()
        {
            // Expeditions with a BeforeExchange callback already keep a persistent receipt of their own.
            if (BeforeExchange != null)
            {
                if (BeforeExchange(owned, have, amount)) return true;
                Fail(L("Review the previous exchange before spending again."));
            }
            else
            {
                if (core.Recovery.Record(this, ActionKind.Exchange, row.Item, (long)amount * row.Units, owned)) return true;
                Fail(ActionReview.CouldNotRecord);
            }
            return false;
        }
        if (row.Shop == ExchangeShop.Inclusion)
        {
            if (!Record()) return;
            Sent(row, amount, owned);
            Trace($"InclusionShop: callback 14 (buy) row {row.Index}, {amount} time(s), item {row.Item} for {row.Price} of {row.Currency} each");
            Callback.Fire(shop, true, 14, (uint)row.Index, (uint)amount);
        }
        else
        {
            if (!ExchangeWindow.SubmitDirect(shop, row, amount, Record)) return;
            Sent(row, amount, owned);
            Trace($"{ExchangeWindow.Name(row.Shop)}: callback 0 (buy) row {row.Index}, {amount} time(s), item {row.Item} for {row.Price} of {row.Currency} each");
        }
    }

    private void Sent(ExchangeRow row, int amount, int owned)
    {
        purchase = new ExchangePurchase(row, amount, owned, DateTime.UtcNow);
        deadline = ExchangeReceipt.VisitUntil(deadline, DateTime.UtcNow);
    }

    /// <summary>Every callback and search decision goes to the debug log, so a report shows what the window was sent.</summary>
    private static void Trace(string line) => DebugLog.Write("exchange", line);

    private string? DialogMismatch(ExchangePurchase ticket, string name, AtkUnitBase* dialog)
        => core.Plans.Catalog is { } catalog ? ExchangeWindow.Mismatch(ticket, dialog, name == "ShopExchangeCurrencyDialog", Current.Offer, catalog) : "the catalogue isn't loaded";

    /// <summary>Leaves the confirmation for the player; the debug log says which check failed.</summary>
    private void LeaveConfirmation(string why)
    {
        Trace($"confirmation for item {Current.ItemId} left open: {why}");
        LeaveConfirmation();
    }

    private void LeaveConfirmation() => Fail(L($"The exchange confirmation for {Name(Current.ItemId)} could not be verified. Check the open window."), leaveWindows: true);

    private static bool PressCancel(string name, AtkUnitBase* dialog)
    {
        var button = name == "ShopExchangeItemDialog" ? new AddonMaster.ShopExchangeItemDialog(dialog).CancelButton
            : new AddonMaster.ShopExchangeCurrencyDialog(dialog).CancelButton;
        if (!Interact.ButtonReady(button)) return false;
        button->ClickAddonButton(dialog);
        return true;
    }

    private void CloseWindows()
    {
        if (Interact.IsOpen("SelectYesno") || Dialogs.All(Interact.IsOpen)) { LeaveConfirmation(Interact.IsOpen("SelectYesno") ? "a Yes/No question is open" : "both confirmations are open"); return; }
        foreach (var d in Dialogs)
        {
            if (!Interact.IsOpen(d)) continue;
            var dialog = Interact.Ready(d);
            if (Scene.Busy || dialog == null || purchase == null) { LeaveConfirmation($"{d} open while closing (scene busy {Scene.Busy}, loaded {dialog != null}, purchase sent {purchase != null})"); return; }
            if (DialogMismatch(purchase, d, dialog) is { } mismatch) { LeaveConfirmation($"{d} open while closing: {mismatch}"); return; }
            PressCancel(d, dialog);
            return;
        }
        if (Scene.Busy) return;
        foreach (var w in Windows) Interact.Close(w);
        Interact.Close("SelectIconString");
        Interact.Close("SelectString");
    }

    /// <summary>
    /// The exchange can't be bought at (<see cref="VendorSwitch"/>): everything still to buy there goes to another that sells it for
    /// the same price, or the purchase fails. An expedition's exchange stays the one its owner settles with, and a conversation
    /// that still holds the character is not walked away from.
    /// </summary>
    private void FailAtExchange(string message, VendorStopFailure why)
    {
        var o = Current.Offer;
        if (OtherExchange == null || ExactMenu || BeforeExchange != null || o.ExactMenu || o.StartTrip != null || GameState.Occupied) { Fail(message); return; }
        if (why != VendorStopFailure.Other) { turnedAway.Add(o.NpcId); refusals++; }
        var here = orders.Where(b => b.Offer.NpcId == o.NpcId).ToList();
        var plan = VendorSwitch.Exchange(here.Select(b => b.ItemId).ToList(),
            item => OtherExchange(here.First(b => b.ItemId == item).Offer, turnedAway), why, refusals, windowOpened);
        if (!plan.Switch) { Fail(message); return; }
        Interact.StopApproach();
        travel.Cancel();
        var offers = plan.Moved.ToDictionary(m => m.Item, m => m.Offer);
        var instead = here.Select(b => b with { Offer = offers[b.ItemId] }).ToList();
        var names = string.Join(", ", instead.Select(b => Name(b.ItemId)).Distinct());
        // Exchanges in different cities share their name.
        var others = string.Join(", ", instead.Select(b => L($"{b.Offer.NpcName} in {b.Offer.PlaceName}")).Distinct());
        log(L($"{message.TrimEnd('.')}; buying {names} from {others} instead."), false);
        var rest = InBuyingOrder(instead.Concat(orders.Where(b => b.Offer.NpcId != o.NpcId)));
        orders.Clear();
        foreach (var b in rest) orders.Enqueue(b);
        GoOn(o);
    }

    private void Fail(string message, bool leaveWindows = false)
    {
        var close = AtExchange && !leaveWindows;
        NeedsReview = leaveWindows;
        Unsettled |= purchase is { Confirmed: true };
        Failure = message;
        Status = message;
        step = Step.Failed;
        Interact.StopApproach();
        travel.Cancel();
        if (close) CloseWindows();
    }

    private void Wait(double seconds) => waitUntil = DateTime.UtcNow.AddSeconds(seconds);
}
