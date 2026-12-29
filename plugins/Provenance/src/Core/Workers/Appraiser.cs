using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Objects.Enums;
using ECommons.Automation;
using ECommons.Automation.UIInput;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Inventory;
using Provenance.Core.Logic.Run;
using Provenance.Core.Logic.Scrips;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Workers;

/// <summary>
/// Turns collectables in for scrips at a collectable appraiser: travel there, talk, then in the
/// appraiser window pick the job tab, the item's row and submit, one collectable at a time. A yes/no
/// prompt right after submitting means a cap or limit: answer no and move on to another currency. The window
/// callbacks follow GatherBuddy Reborn's collectable turn-in (Apache-2.0). Ticked on the framework thread.
/// </summary>
internal sealed unsafe class Appraiser
{
    private readonly FailureWindow failureWindow = new(Window);
    private enum Step { Idle, CheckBags, Travel, Talk, Menu, Window, Closing, Leaving, FailureCleanup, Done, Failed }
    private const string Window = "CollectablesShop";

    private readonly CoreContext core;
    private readonly Action<string, bool> log;
    private readonly AppraisalVisit visit;
    /// <summary>Appraisers stand in shops and under roofs: the buildings rules are on.</summary>
    private readonly Travel travel = new() { RoofAware = true };
    private readonly List<uint> items = new();
    private readonly ScripBagWait bagWait = new();
    private GameCatalog.AppraiserNpc npc;
    /// <summary>Appraisers this visit couldn't reach, find or talk to: the next cheapest is tried instead.</summary>
    private readonly HashSet<uint> turnedAway = new();
    private readonly SecondTries again = new();
    /// <summary>Appraisers one visit tries in all.</summary>
    private const int MaxAppraisers = 3;
    /// <summary>The appraiser's window opened on this visit: collectables may have gone in, so no other appraiser is tried.</summary>
    private bool windowOpened;
    private bool pauseRequested;
    /// <summary>Why the last appraiser, or the way to it, was left while a pause holds the next trip.</summary>
    private string leftFor = "";
    private Step step = Step.Idle;
    private DateTime waitUntil;
    private DateTime deadline;
    private DateTime selectionBy;
    private readonly AppraisalCopies copies = new();
    private int talkTries;
    private readonly ArrivalLook arrival = new();
    private int menuTry;
    private int turnedIn;
    private int tries;
    private uint selectingItem;
    private ExchangeReceipt? receipt;
    private bool closingSent;
    private bool settleOnly;
    /// <summary>The appraiser's window is gone: the talk or menu may come back until the game lets the character go.</summary>
    private readonly WindowLeaving leaving = new();
    /// <summary>0: pick the tab, 1: pick the row, 2: submit.</summary>
    private int phase;
    private Func<uint, bool>? covered;
    private ScripStock stock = new();
    private readonly HashSet<uint> keptForSavedCopy = new();
    private DateTime limitDismissalBy;

    public Appraiser(CoreContext core, Action<string, bool> log, Func<uint, bool> protectedItem)
    {
        this.core = core;
        this.log = log;
        visit = new AppraisalVisit(protectedItem, message => log(message, true));
    }

    public string Status { get; private set; } = "";
    public string? Failure { get; private set; }
    public bool NeedsReview { get; private set; }
    public bool Finished => step is Step.Done or Step.Failed;
    /// <summary>Held by a pause before another trip.</summary>
    public bool IsPaused { get; private set; }
    public bool Capped { get; private set; }
    /// <summary>
    /// The appraiser's window is open (neither the bags nor the scrips may show the last hand-over yet), or it and the menu behind it are
    /// being left: a stop asks for <see cref="SettleOnly"/> and ticks on until this ends (each has its own time limit), then cancels.
    /// </summary>
    public bool MustSettleFirst => step is Step.Window or Step.Closing or Step.Leaving or Step.FailureCleanup;
    /// <summary>Nothing more is handed over: only what was already is waited for.</summary>
    public void SettleOnly() => settleOnly = true;
    /// <summary>A collectable handed over was never confirmed: the player has to look.</summary>
    public bool Unsettled { get; private set; }
    /// <summary>Collectables handed over this time.</summary>
    public int TurnedIn => turnedIn;
    /// <summary>Reasons some or all of the queue stayed in the bags.</summary>
    public string? Problem => visit.Problem;
    public bool Reported(string detail) => visit.Reported(detail);
    /// <summary>Items this visit left in the bags because the shop could take a saved copy instead of a new one.</summary>
    public IReadOnlyCollection<uint> KeptForSavedCopy => keptForSavedCopy;

    /// <summary>Turns in collectables of these items until the bags or the round have enough.</summary>
    public void Begin(IEnumerable<uint> collectables, Func<uint, bool>? enoughOfCurrency, ScripStock snapshot)
    {
        failureWindow.Reset();
        covered = enoughOfCurrency;
        stock = snapshot;
        limitDismissalBy = default;
        items.Clear();
        Failure = null;
        NeedsReview = false;
        visit.Reset();
        keptForSavedCopy.Clear();
        turnedAway.Clear();
        again.Reset();
        windowOpened = false;
        IsPaused = pauseRequested = settleOnly = Unsettled = false;
        Capped = false;
        turnedIn = 0;
        receipt = null;
        items.AddRange(collectables.Distinct());
        waitUntil = default;
        bagWait.Reset();
        step = Step.CheckBags;
        CheckBags();
    }

    /// <summary>
    /// The turn-in under way is finished first; another trip waits for <see cref="Resume"/>. A character that sits on the way is held
    /// there: it can't travel, and the failed trip would end the run.
    /// </summary>
    public void RequestPause() => pauseRequested = true;

    public void Resume()
    {
        pauseRequested = false;
        if (!IsPaused) return;
        IsPaused = false;
        GoOn(leftFor);
    }

    private void CheckBags()
    {
        switch (bagWait.Check(DateTime.UtcNow, Stock.BagsReady(verifyCollectables: true)))
        {
            case ScripBagStep.Wait:
                Status = L("Waiting for your bags to load");
                Wait(0.25);
                return;
            case ScripBagStep.Stop:
                Fail(L("Wait for your bags to finish loading."));
                return;
        }
        var catalog = core.Plans.Catalog!;
        var low = new List<string>();
        var held = new List<string>();
        var saved = new List<string>();
        var candidates = items.ToArray();
        items.Clear();
        foreach (var item in candidates)
        {
            if (visit.KeepForOrder(item)) continue;
            var have = GameState.Collectables(item);
            if (have.Count == 0) continue;
            var min = catalog.Collectable(item)?.LowCollectability ?? 0;
            var good = have.Count(c => c >= min);
            if (Eligible(item) > 0)
            {
                if (SavedCopyAtRisk(item))
                {
                    saved.Add(catalog.ItemName(item));
                    keptForSavedCopy.Add(item);
                }
                else items.Add(item);
            }
            // Only the player's own copies are good enough to trade: they stay, and nothing needs saying.
            else if (good > 0 && Reservations.For(core.Config).HeldCollectables(item) == 0) continue;
            else if (good > 0)
                held.Add(L($"{catalog.ItemName(item)} is held for {core.Reservations.HolderOf(item, collectable: true)}"));
            else low.Add(L($"{catalog.ItemName(item)} reached collectability {have.Max()}, the appraiser wants {min}"));
        }
        var problems = new List<string>();
        if (low.Count > 0) problems.Add(L($"Collectability too low to turn in: {string.Join("; ", low)}."));
        if (held.Count > 0) problems.Add(L($"Not turned in, as these are reserved: {string.Join("; ", held)}."));
        if (saved.Count > 0) problems.Add(SavedCopies(saved));
        if (problems.Count > 0) visit.Report(string.Join(" ", problems));
        if (items.Count == 0) { step = Step.Done; return; }
        if (!SetOff()) Fail(L("No collectable appraiser you can teleport to is known."));
    }

    /// <summary>The trip to the cheapest appraiser that hasn't turned this visit away; false when there is none.</summary>
    private bool SetOff()
    {
        var reachable = core.Plans.Catalog!.Appraisers.Where(a => !turnedAway.Contains(a.NpcId) && Teleporter.CanReach(a.Place.Territory)).ToList();
        if (reachable.Count == 0) return false;
        // Here (or elsewhere in this city) first, then the city the teleport costs the least to.
        var unlocked = Teleporter.Unlocked();
        npc = reachable.OrderBy(a => Teleporter.TripCost(a.Place.Territory, unlocked) ?? long.MaxValue).First();
        Depart();
        return true;
    }

    private void Depart()
    {
        var place = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(npc.Place.Territory)?.PlaceName.ValueNullable?.Name.ExtractText() ?? "";
        travel.GoTo(L($"the collectable appraiser in {place}"), npc.Place.Territory, npc.Place.Position, 3.5f,
            () => Interact.Nearest(ObjectKind.EventNpc, id => id == npc.NpcId)?.Position, npc.Place.Height, variedEnd: true, heightFromTable: true);
        talkTries = 0;
        menuTry = 0;
        phase = 0;
        selectingItem = 0;
        tries = 0;
        step = Step.Travel;
    }

    /// <summary>
    /// This appraiser couldn't be reached, found or talked to: the collectables go to the next cheapest one, at most
    /// <see cref="MaxAppraisers"/> in all. With none left, or once the window has opened, the visit fails.
    /// </summary>
    /// <param name="passing">The way was refused for a passing reason: this appraiser is tried once more first.</param>
    private void TurnedAway(string message, bool passing = false)
    {
        if (!again.Take(npc.NpcId, passing, travel.AskedForTicket)) turnedAway.Add(npc.NpcId);
        if (windowOpened || turnedAway.Count >= MaxAppraisers) { Fail(message); return; }
        Interact.StopApproach();
        travel.Cancel();
        failureWindow.Reset();
        // The next trip can cost a teleport to another city: a pause holds before it.
        if (pauseRequested) Hold(message);
        else GoOn(message);
    }

    private void Hold(string why)
    {
        pauseRequested = false;
        IsPaused = true;
        step = Step.Travel; // an appraiser given up is behind: a collectables window opened during the pause is the player's
        leftFor = why;
        Status = L("Paused");
    }

    /// <summary>The same appraiser once more, unless it turned this visit away: then the next one, or the visit fails with the reason.</summary>
    private void GoOn(string message)
    {
        if (!turnedAway.Contains(npc.NpcId))
        {
            DebugLog.Write("scrips", $"asking for the way to appraiser {npc.NpcId} once more ({message})");
            Depart();
            return;
        }
        if (!SetOff()) { Fail(message); return; }
        log(L($"{message.TrimEnd('.')}; turning in at another appraiser instead."), false);
    }

    public void Cancel()
    {
        if (!Finished && step != Step.Idle) Interact.StopApproach();
        travel.Cancel();
        if (step is Step.Talk or Step.Menu or Step.Window or Step.Closing or Step.FailureCleanup) Interact.Close(Window);
        // A question open now isn't the appraiser's: nothing is closed under it.
        if (step == Step.Leaving && !Interact.IsOpen("SelectYesno")) CounterVisit.Close(CounterVisit.Vendor);
        if (!Finished) step = Step.Idle;
        IsPaused = pauseRequested = false;
    }

    public void Tick()
    {
        if (step == Step.FailureCleanup)
        {
            if (failureWindow.Finished())
            {
                Failure = Status;
                step = Step.Failed;
            }
            return;
        }
        if (Finished || IsPaused || step == Step.Idle || DateTime.UtcNow < waitUntil) return;
        if (step == Step.CheckBags) { CheckBags(); return; }
        // An edit on the way can make even the teleport unnecessary. Once contacted, let the
        // shop open and close normally, including any receipt or cap question still in flight.
        if ((step == Step.Travel || step == Step.Talk && talkTries == 0) && !visit.StillNeeded(items, receipt != null))
        {
            travel.Cancel();
            Status = L("Nothing to turn in");
            step = Step.Done;
            return;
        }
        // Leaving has a time limit of its own.
        if (step is not (Step.Travel or Step.Leaving))
        {
            if (DateTime.UtcNow >= deadline)
            { Fail(L("The appraiser did not finish the exchange."), leaveWindow: step == Step.Window && receipt == null); return; }
            if (Scene.Busy) return;
        }
        switch (step)
        {
            case Step.Travel:
                if (pauseRequested && (Seat.Current() != null || travel.SteeringConflict)) { travel.Cancel(); Hold("paused on the way"); return; }
                travel.Tick();
                Status = travel.Status;
                if (travel.Current == Travel.State.Failed)
                {
                    // A trip the player stopped or a teleport that failed says nothing about this appraiser.
                    if (travel.SpotOutOfReach && !travel.StoppedByPlayer) TurnedAway(travel.Failure!, travel.PassingRefusal);
                    else Fail(travel.Failure!);
                    return;
                }
                if (travel.Current == Travel.State.Arrived) { arrival.Begin(DateTime.UtcNow); step = Step.Talk; deadline = DateTime.UtcNow.AddSeconds(60); }
                return;
            case Step.Talk: Talk(); return;
            case Step.Menu: Menu(); return;
            case Step.Window: Trade(); return;
            case Step.Closing:
                if (Interact.IsOpen(Window))
                {
                    if (!closingSent && Interact.Ready(Window) is var open && open != null && !Scene.Busy)
                    {
                        closingSent = true;
                        Callback.Fire(open, true, -1);
                    }
                    else Interact.Close(Window);
                    Wait(0.5);
                    return;
                }
                leaving.Begin(DateTime.UtcNow, WindowLeaving.AfterTrade, WindowLeaving.MenuBackWithin);
                step = Step.Leaving;
                return;
            case Step.Leaving:
                if (CounterVisit.Leave(leaving, CounterVisit.Vendor) is LeavingStep.Close or LeavingStep.Wait) { Wait(0.3); return; }
                if (CounterVisit.AnyOpen(CounterVisit.Vendor))
                {
                    Fail(L("A window of the last vendor stayed open; check it before resuming."), leaveWindow: true);
                    return;
                }
                step = Step.Done;
                Status = turnedIn > 0 ? L($"Turned in {turnedIn} collectables") : L("Nothing to turn in");
                return;
        }
    }

    private void Talk()
    {
        if (failureWindow.Open()) { step = Step.Window; return; }
        if (Interact.Menu() != null) { step = Step.Menu; return; }
        if (Interact.SkipTalk()) { Wait(0.3); return; }
        var target = Interact.Nearest(ObjectKind.EventNpc, id => id == npc.NpcId);
        if (arrival.Waiting(target != null, DateTime.UtcNow)) { Wait(0.3); return; }
        if (target == null) { TurnedAway(L($"Couldn't find the {npc.Name} here.")); return; }
        Status = L($"Talking to the {npc.Name}");
        if (Interact.RefusalOnFoot(target) is { } why) { TurnedAway(L($"Couldn't talk to the {npc.Name}: {why}.")); return; }
        if (talkTries >= VendorTalkBudget.MaxClicks) { Fail(L($"Couldn't talk to the {npc.Name}.")); return; }
        // Only clicks sent count: while the character steps to a better spot, none goes out.
        var sent = Interact.TryStart(target);
        if (sent.HasValue) talkTries++;
        if (sent == true) failureWindow.Contacted(target.GameObjectId);
        Wait(sent.HasValue ? 1 : 0.3);
    }

    private void Menu()
    {
        if (failureWindow.Open()) { step = Step.Window; return; }
        var menu = Interact.Menu();
        if (menu == null) { step = Step.Talk; Wait(0.3); return; }
        if (menuTry == 0 && Interact.Choose(new[] { "collectable", "Sammlerstück", "collector", "収集品" })) { menuTry = 1; Wait(0.6); return; }
        var index = Math.Max(0, menuTry - 1);
        if (index >= menu.Count - 1) { Fail(L($"Couldn't open the appraiser's window at the {npc.Name}.")); return; }
        menu[index].Select();
        menuTry = index + 2;
        Wait(0.6);
    }

    /// <summary>"You are unable to carry any more … Proceed with the transaction?" (Addon 5452) and the weekly-limit one (5451).</summary>
    public static readonly uint[] QuestionRows = { 5452, 5451 };

    private static readonly Lazy<IReadOnlyList<Logic.Text.QuestionShape>> CapQuestion = new(() => Questions.Addon(QuestionRows));

    private void Trade()
    {
        windowOpened = true;
        var catalog = core.Plans.Catalog!;
        // The game's question when the scrips are capped (Addon 5452, or 5451 for a weekly limit): no, and turning in
        // stops. Any other Yes/No is left for the player, and turning in stops with the reason.
        var question = Interact.Ready("SelectYesno");
        if (limitDismissalBy != default)
        {
            if (Interact.IsOpen("SelectYesno"))
            {
                if (DateTime.UtcNow >= limitDismissalBy)
                    Fail(L($"Stopped turning in: {Questions.UnclickableReason}."), leaveWindow: true);
                else Wait(0.3);
                return;
            }
            limitDismissalBy = default;
        }
        if (question != null)
        {
            if (receipt == null) { Fail(L($"Stopped turning in: {Questions.NotOursReason}."), leaveWindow: true); return; }
            if (Scene.Busy || !Interact.ButtonReady(((AddonSelectYesno*)question)->NoButton)) return;
            switch (Questions.Answer(CapQuestion.Value, yes: false))
            {
                case QuestionAnswer.Answered:
                    Capped = true;
                    // The refused submission is no longer pending. Leave that currency's items in the bags;
                    // another currency can still pay and may be the one that frees enough slots.
                    var refused = items[0];
                    var currency = catalog.Collectable(refused)?.Currency;
                    items.RemoveAll(i => i == refused || currency is { } blocked && catalog.Collectable(i)?.Currency == blocked);
                    core.Recovery.Confirm(this);
                    receipt = null;
                    phase = 0;
                    selectingItem = 0;
                    tries = 0;
                    visit.Report(L("The appraiser reached a scrip cap or weekly limit for one currency."));
                    limitDismissalBy = DateTime.UtcNow.AddSeconds(8);
                    Wait(0.5);
                    return;
                case QuestionAnswer.NotOurs: Fail(L($"Stopped turning in: {Questions.NotOursReason}."), leaveWindow: true); return;
                case QuestionAnswer.Unclickable: Fail(L($"Stopped turning in: {Questions.UnclickableReason}."), leaveWindow: true); return;
            }
        }
        // The submitted item stays first until both the bags and wallet confirm the trade.
        if (receipt != null)
        {
            var submitted = items[0];
            int? left = Stock.BagsReady(verifyCollectables: true) ? GameState.Collectables(submitted).Count : null;
            int? balance = catalog.Collectable(submitted) is { } rowPaid ? ScripBalance(rowPaid.Currency) : null;
            switch (receipt.Read(left, DateTime.UtcNow, balance))
            {
                case ExchangeState.Waiting: Wait(0.3); return;
                case ExchangeState.TimedOut:
                    Fail(L("Couldn't confirm the turn-in. Check your bags and scrip balance."));
                    return;
            }
            core.Recovery.Confirm(this);
            receipt = null;
            turnedIn++;
            tries = 0;
            phase = left > 0 ? 1 : 0;
            deadline = DateTime.UtcNow.AddSeconds(60);
        }
        if (settleOnly) { Close(); return; }
        if (!Stock.BagsReady(verifyCollectables: true) || !Stock.CurrencyReady()) return;
        var window = Interact.Ready(Window);
        if (window == null)
        {
            phase = 0;
            step = Step.Talk;
            return;
        }

        // An order edit can protect a row while the appraiser is open. Check after reading any pending receipt:
        // newly protected stock alone is never evidence that a previous submission went through.
        items.RemoveAll(i => visit.KeepForOrder(i) || Eligible(i) == 0 ||
            catalog.Collectable(i) is { } candidate && covered?.Invoke(candidate.Currency) == true);
        // A trade can take the last new copy matching a saved one. Leave the item before the shop could take the saved copy.
        var atRisk = items.Where(SavedCopyAtRisk).ToList();
        if (atRisk.Count > 0)
        {
            items.RemoveAll(atRisk.Contains);
            keptForSavedCopy.UnionWith(atRisk);
            visit.Report(SavedCopies(atRisk.Select(catalog.ItemName)));
        }
        if (items.Count == 0) { Close(); return; }
        var item = items[0];
        if (selectingItem != item) { selectingItem = item; phase = 0; tries = 0; }
        var option = catalog.Collectable(item);
        var name = catalog.ItemName(item);
        Status = L($"Turning in {name} ({Eligible(item)} left)");
        if (option == null) { items.RemoveAt(0); return; }

        if (Scene.Busy) return;
        switch (phase)
        {
            case 0:
                Callback.Fire(window, false, 14, (uint)option.Tab);
                phase = 1;
                Wait(0.6);
                return;
            case 1:
                var tree = ItemTree(window);
                var row = RowOf(tree, item);
                if (row is not { } target)
                {
                    if (++tries > 4) { Fail(L($"Couldn't identify a single row for {name}. The appraiser is open for manual turn-in."), leaveWindow: true); return; }
                    phase = 0;
                    Wait(0.8);
                    return;
                }
                if (Scene.Busy) return;
                tree->SelectItem(target.TreeIndex, dispatchEvent: false);
                if (Scene.Busy) return;
                Callback.Fire(window, false, 12, target.CallbackIndex);
                selectionBy = DateTime.UtcNow.AddSeconds(8);
                copies.Reset();
                phase = 2;
                Wait(0.6);
                return;
            default:
                var selectedTree = ItemTree(window);
                var currentRow = RowOf(selectedTree, item);
                var offered = OfferedItems(window, out var ratings);
                var have = GameState.Collectables(item);
                var pick = selectedTree != null && AppraisalSelection.CanTrade(item, currentRow, selectedTree->SelectedItemIndex, offered)
                    && DateTime.UtcNow < selectionBy ? CheckCopies(window, option, have, ratings) : AppraisalCopyStep.Wait;
                if (pick == AppraisalCopyStep.Review)
                {
                    Fail(L($"The appraiser could take a saved copy of {name}. Choose the copy and turn it in by hand."), leaveWindow: true);
                    return;
                }
                if (pick != AppraisalCopyStep.Trade)
                {
                    Status = L($"Waiting for the appraiser to show {name}.");
                    if (DateTime.UtcNow >= selectionBy)
                    { Fail(L($"Couldn't confirm {name} in the appraiser's selection. The window is open for manual turn-in."), leaveWindow: true); return; }
                    Wait(0.12);
                    return;
                }
                var button = new AddonMaster.CollectablesShop(window).TradeButton;
                if (Scene.Busy || !Interact.ButtonReady(button)) { Wait(0.3); return; }
                var before = have.Count;
                var pending = ExchangeReceipt.ForAppraisal(before, ScripBalance(option.Currency), DateTime.UtcNow);
                if (pending == null) { Wait(0.3); return; }
                if (!core.Recovery.Record(this, ActionKind.Appraisal, item, 1, before))
                {
                    Fail(ActionReview.CouldNotRecord);
                    return;
                }
                receipt = pending;
                deadline = ExchangeReceipt.VisitUntil(deadline, DateTime.UtcNow);
                button->ClickAddonButton(window);
                Wait(1.0);
                return;
        }
    }

    private AppraisalCopyStep CheckCopies(AtkUnitBase* window, CollectableOption option, IReadOnlyList<int> have, int[] ratings)
    {
        var available = stock.Available(option.ItemId, core.Config.Stock.Inventory, have);
        if (available.Count == 0) return AppraisalCopyStep.Wait;
        if (available.Count == have.Count && ratings.All(r => r >= option.LowCollectability))
            return AppraisalCopyStep.Trade;
        Span<bool> disabled = stackalloc bool[ratings.Length];
        var list = CopyList(window, disabled);
        if (list == null || list->IsScrollRefreshPending) return AppraisalCopyStep.Wait;
        var visible = ratings.All(r => r >= option.LowCollectability) ? null : RowRatings(list, visibleOnly: true);
        if (Scene.Busy) return AppraisalCopyStep.Wait;
        var pick = copies.Read(ratings, visible, disabled, list->SelectedItemIndex, have, available, option.LowCollectability);
        if (Scene.Busy) return AppraisalCopyStep.Wait;
        if (pick.Step == AppraisalCopyStep.Scroll)
            list->CenterScrollOnItem((short)pick.Index);
        else if (pick.Step == AppraisalCopyStep.Select)
            list->DispatchItemEvent(pick.Index, AtkEventType.ListItemClick);
        return pick.Step;
    }

    internal static int? ScripBalance(uint currency) => Stock.CurrencyReady() ? GameState.CurrencyCount(currency) : null;

    /// <summary>
    /// Collectables of an item in the bags at or above the appraiser's minimum, as many as may go while the ones reserved
    /// for an activity (a relic's components) stay, after removing the player's starting copies by rating.
    /// </summary>
    private int Eligible(uint item)
    {
        var min = core.Plans.Catalog?.Collectable(item)?.LowCollectability ?? 0;
        var spare = stock.Available(item, core.Config.Stock.Inventory, GameState.Collectables);
        return ItemReservations.Spendable(spare.Count(c => c >= min), spare.Count, Reservations.For(core.Config).HeldCollectables(item));
    }

    /// <summary>The shop could take a saved copy instead of a new one (see <see cref="AppraisalCopies.SavedCopyAtRisk"/>).</summary>
    private bool SavedCopyAtRisk(uint item)
    {
        var have = GameState.Collectables(item);
        var min = core.Plans.Catalog?.Collectable(item)?.LowCollectability ?? 0;
        return AppraisalCopies.SavedCopyAtRisk(have, stock.Available(item, core.Config.Stock.Inventory, have), min);
    }

    private static string SavedCopies(IEnumerable<string> names)
        => L($"Kept in your bags, and not made again this run: {string.Join("; ", names)}. The appraiser could take your saved copy instead of a new one, as their collectability differs. Turn these in yourself.");

    internal static AtkComponentTreeList* ItemTree(AtkUnitBase* window)
    {
        var node = window->GetNodeById(28);
        return node == null ? null : node->GetAsAtkComponentTreeList();
    }

    internal static AppraisalRow? RowOf(AtkComponentTreeList* tree, uint wanted)
    {
        if (tree == null || tree->LayoutRefreshPending || tree->Items.LongCount is <= 0 or > 300) return null;
        var rows = new List<AppraisalRow>();
        for (var i = 0; i < tree->Items.LongCount; i++)
        {
            var leaf = tree->Items[i].Value;
            if (leaf == null) return null;
            if ((leaf->Type & (TreeListItemType.Group | TreeListItemType.SectionHeader)) != 0) continue;
            if (leaf->UIntValues.LongCount < 3) return null;
            // The game supplies each leaf's callback index and item ID, even when headers or sorting change its position.
            rows.Add(new AppraisalRow(i, leaf->UIntValues[1], leaf->UIntValues[2]));
        }
        return AppraisalSelection.Find(wanted, rows);
    }

    /// <summary>The selected item's turn-in list. Read every offered bag slot afresh because the player can choose any copy.</summary>
    internal static IReadOnlyList<uint> OfferedItems(AtkUnitBase* window, out int[] ratings)
    {
        ratings = [];
        // CollectablesShop publishes 5,146 values. Its detail refresh supplies the count, then up to 100 ratings, bags and slots.
        const int valueCount = 5146, countAt = 4843, bagsAt = 4946, slotsAt = 5046;
        var values = window->AtkValues;
        if (values == null || window->AtkValuesCount != valueCount || values[countAt].Type != AtkValueType.UInt) return [];
        var count = values[countAt].UInt;
        if (count is 0 or > 100) return [];
        var inventory = InventoryManager.Instance();
        if (inventory == null) return [];
        var offered = new uint[count];
        var valuesBySlot = new int[count];
        var slots = new HashSet<(uint Bag, uint Slot)>();
        for (var i = 0; i < count; i++)
        {
            if (values[bagsAt + i].Type != AtkValueType.UInt || values[slotsAt + i].Type != AtkValueType.UInt) return [];
            var bagId = values[bagsAt + i].UInt;
            var slotId = values[slotsAt + i].UInt;
            if (bagId > (uint)InventoryType.Inventory4 || !slots.Add((bagId, slotId))) return [];
            var bag = inventory->GetInventoryContainer((InventoryType)bagId);
            if (bag == null || !bag->IsLoaded || slotId >= bag->Size) return [];
            var slot = bag->GetInventorySlot((int)slotId);
            if (slot == null || slot->IsSymbolic || (uint)slot->Container != bagId || slot->Slot != slotId
                || !slot->IsCollectable() || slot->GetQuantity() == 0) return [];
            valuesBySlot[i] = slot->GetCollectability();
            offered[i] = slot->GetBaseItemId();
        }
        ratings = valuesBySlot;
        return offered;
    }

    internal static AtkComponentList* CopyList(AtkUnitBase* window, Span<bool> disabled)
    {
        var list = window->GetComponentListById(31);
        if (list == null || list->ListLength != disabled.Length || list->IsUpdatePending || Scene.Busy) return null;
        for (var i = 0; i < disabled.Length; ++i) disabled[i] = list->GetItemDisabledState(i);
        return list;
    }

    // CollectablesShop. List 31 uses renderer 1016, with the narrow numeric column at text node 3.
    // Never read a recycled renderer. Relic exchanges still require the whole list in one frame.
    internal static int[]? RowRatings(AtkComponentList* list, bool visibleOnly = false)
    {
        if (list->VirtualTable == null || list->VirtualTable->GetItemRenderer == null) return null;
        var rows = new int[list->ListLength];
        for (var i = 0; i < rows.Length; ++i)
        {
            if (!list->IsItemVisible(i))
            {
                if (!visibleOnly) return null;
                rows[i] = AppraisalSelection.OffScreen;
                continue;
            }
            var renderer = list->GetItemRenderer(i);
            if (renderer == null || renderer->ListItemIndex != i) return null;
            var rating = renderer->GetTextNodeById(3);
            if (rating == null || Logic.Text.GameText.Collectability(rating->NodeText.ToString()) is not { } value) return null;
            rows[i] = value;
        }
        return rows;
    }

    private void Close()
    {
        step = Step.Closing;
        closingSent = false;
        deadline = DateTime.UtcNow.AddSeconds(10);
    }

    private void Fail(string message, bool leaveWindow = false)
    {
        NeedsReview = leaveWindow;
        Unsettled |= receipt != null;
        Interact.StopApproach();
        travel.Cancel();
        Status = message;
        if (!leaveWindow && failureWindow.Begin())
        {
            step = Step.FailureCleanup;
            return;
        }
        Failure = message;
        step = Step.Failed;
    }

    private void Wait(double seconds) => waitUntil = DateTime.UtcNow.AddSeconds(seconds);
}
