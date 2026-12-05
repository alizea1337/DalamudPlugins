using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Objects.Enums;
using ECommons.UIHelpers.AddonMasterImplementations;
using Provenance.Core.Data;
using Provenance.Core.Game;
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
    private enum Step { Idle, Travel, Talk, Menu, Buying, Closing, FailureCleanup, Done, Failed }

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
    private DateTime deadline;
    private int menuTry;
    private int talkTries;
    private bool pauseRequested;

    /// <param name="gilBudget">Gil this shopper may still spend under its owner's limit (null: no limit).</param>
    public Shopper(CoreContext core, Action<string, bool> log, Func<long?> gilBudget, VendorSpending? spending = null)
    {
        this.core = core;
        this.log = log;
        this.gilBudget = gilBudget;
        this.spending = spending;
    }

    public string Status { get; private set; } = "";

    private long? BudgetLeft => gilBudget();
    private bool OtherPurchasePending => spending?.PendingItem > 0 && spending.PendingFor(this) == 0;
    public string? Failure { get; private set; }
    public bool Finished => step is Step.Done or Step.Failed;
    public bool IsPaused { get; private set; }
    public int StopsTotal => stops.Count;
    public int StopNumber => Math.Min(stopIndex + 1, stops.Count);

    public void Begin(IEnumerable<Purchase> purchases)
    {
        stops.Clear();
        stops.AddRange(purchases.Where(p => p.Amount > 0).GroupBy(p => p.Offer.NpcId));
        stopIndex = 0;
        Failure = null;
        IsPaused = false;
        pauseRequested = false;
        startCounts = stops.SelectMany(g => g).Select(p => p.ItemId).Distinct().ToDictionary(id => id, GameState.BagCount);
        if (stops.Count == 0) { step = Step.Done; return; }
        StartStop();
    }

    public void RequestPause() => pauseRequested = true;

    public void Resume()
    {
        pauseRequested = false;
        if (!IsPaused) return;
        IsPaused = false;
        StartStop();
    }

    private IGrouping<uint, Purchase> Stop => stops[stopIndex];

    private void StartStop()
    {
        var offer = Stop.First().Offer;
        travel.GoTo(L($"{offer.NpcName} in {offer.PlaceName}"), offer.TerritoryId, offer.Position, 3.5f,
            () => Interact.Nearest(ObjectKind.EventNpc, id => id == offer.NpcId)?.Position, variedEnd: true);
        failureWindow.Reset();
        menuTry = 0;
        talkTries = 0;
        step = Step.Travel;
    }

    private int Bought(uint item) => GameState.BagCount(item) - startCounts.GetValueOrDefault(item);

    private Purchase? NextToBuy() => Stop.FirstOrDefault(p => Bought(p.ItemId) < p.Amount);

    public void Tick()
    {
        if (step == Step.FailureCleanup)
        {
            if (failureWindow.Finished(OtherPurchasePending))
            {
                Failure = Status;
                step = Step.Failed;
            }
            return;
        }
        if (Finished || IsPaused || DateTime.UtcNow < waitUntil) return;
        switch (step)
        {
            case Step.Travel:
                travel.Tick();
                Status = travel.Status;
                if (travel.Current == Travel.State.Failed) { Fail(travel.Failure!); return; }
                if (travel.Current == Travel.State.Arrived) { step = Step.Talk; deadline = DateTime.UtcNow.AddSeconds(15); }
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
                Interact.Close("Shop");
                Interact.Close("SelectIconString");
                Interact.Close("SelectString");
                if (Interact.IsOpen("Shop")) { Wait(0.3); return; }
                stopIndex++;
                if (pauseRequested) { IsPaused = true; Status = L("Paused"); pauseRequested = false; if (stopIndex >= stops.Count) step = Step.Done; return; }
                if (stopIndex >= stops.Count) { step = Step.Done; Status = L("Bought everything"); return; }
                StartStop();
                Wait(0.5);
                return;
        }
    }

    private void Talk()
    {
        var offer = Stop.First().Offer;
        if (failureWindow.Open()) { step = Step.Buying; return; }
        if (Interact.Menu() != null) { step = Step.Menu; return; }
        if (Interact.SkipTalk()) { Wait(0.3); return; }
        if (DateTime.UtcNow > deadline) { Fail(L($"{offer.NpcName} didn't answer.")); return; }
        var npc = Interact.Nearest(ObjectKind.EventNpc, id => id == offer.NpcId);
        if (npc == null) { Fail(L($"Couldn't find {offer.NpcName} here.")); return; }
        Status = L($"Talking to {offer.NpcName}");
        if (Interact.Refusal(npc) is { } why) { Fail(L($"Couldn't talk to {offer.NpcName}: {why}.")); return; }
        if (++talkTries > 6) { Fail(L($"Couldn't talk to {offer.NpcName}.")); return; }
        if (Interact.With(npc)) failureWindow.Contacted(npc.GameObjectId);
        Wait(1);
    }

    /// <summary>Picks the shop by name; when the names don't match, tries the entries one by one.</summary>
    private void Menu()
    {
        if (failureWindow.Open()) { step = Step.Buying; return; }
        var menu = Interact.Menu();
        if (menu == null) { step = Step.Talk; Wait(0.3); return; }
        var labels = Stop.First().Offer.MenuLabels;
        if (menuTry == 0 && Interact.Choose(labels)) { menuTry = 1; Wait(0.6); return; }
        // Name didn't match: try each entry (the last is usually "Cancel").
        var index = Math.Max(0, menuTry - 1);
        if (index >= menu.Count - 1) { Fail(L($"Couldn't find the right shop at {Stop.First().Offer.NpcName}.")); return; }
        menu[index].Select();
        menuTry = index + 2;
        Wait(0.6);
    }

    /// <summary>The shop's own question, "Purchase … for … gil?" (Addon 3406): the only Yes/No buying answers.</summary>
    public static readonly uint[] QuestionRows = { 3406 };

    private static readonly Lazy<IReadOnlyList<Logic.Text.QuestionShape>> PurchaseQuestion = new(() => Questions.Addon(QuestionRows));

    /// <summary>Yes to the shop's purchase question; another Yes/No is left alone and buying stops with the reason. True when a Yes/No was up.</summary>
    private bool AnswerPurchase()
    {
        if (spending != null && Interact.Ready("SelectYesno") != null)
        {
            if (spending.PendingFor(this) == 0) { Fail(L("A purchase question was already open before buying.")); return true; }
            if (!spending.TryConfirm(DateTime.UtcNow, Scene.Busy, this)) { Wait(0.3); return true; }
        }
        switch (Questions.Answer(PurchaseQuestion.Value))
        {
            case QuestionAnswer.Answered: Wait(0.5); return true;
            case QuestionAnswer.NotOurs: Fail(L($"Stopped buying: {Questions.NotOursReason}.")); return true;
            case QuestionAnswer.Unclickable: Fail(L($"Stopped buying: {Questions.UnclickableReason}.")); return true;
            default: return false;
        }
    }

    private void Buy()
    {
        if (OtherPurchasePending) { Fail(L("Another vendor purchase is still pending.")); return; }
        if (spending?.PendingFor(this) is > 0 and var item && spending.Read(GameState.BagCount(item), DateTime.UtcNow, this) == ExchangeState.TimedOut)
        {
            Fail(L($"The shop did not confirm the purchase of {core.Plans.Catalog!.ItemName(item)}."));
            return;
        }
        if (AnswerPurchase()) return;
        if (spending?.PendingItem > 0) { Wait(0.3); return; }
        var shopAddon = Interact.Ready("Shop");
        if (shopAddon == null)
        {
            if (Interact.Menu() != null) { step = Step.Menu; return; }
            Wait(0.2);
            return;
        }
        var next = NextToBuy();
        if (next == null) { step = Step.Closing; return; }

        var shop = new AddonMaster.Shop((nint)shopAddon);
        var items = shop.ShopItems;
        var index = Array.FindIndex(items, i => i.ItemId == next.ItemId);
        if (index < 0)
        {
            // Wrong shop of this NPC: close it and try the next menu entry.
            Interact.Close("Shop");
            step = Step.Talk;
            deadline = DateTime.UtcNow.AddSeconds(15);
            Wait(0.8);
            return;
        }

        var left = next.Amount - Bought(next.ItemId);
        var amount = Math.Min(99, left);
        if (spending != null && core.Config.Buying.VendorMaxPrice is var cap and > 0 && items[index].CostAmount > cap)
        {
            Fail(L($"The price of {core.Plans.Catalog!.ItemName(next.ItemId)} exceeds your vendor price cap."));
            return;
        }
        long gil = GameState.BagCount(1);
        if (BudgetLeft is { } budget) gil = Math.Min(gil, budget);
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
        spending?.Order(next.ItemId, GameState.BagCount(next.ItemId), amount, items[index].CostAmount, DateTime.UtcNow, this);
        items[index].Select(amount);
        log(L($"Bought {amount}× {core.Plans.Catalog!.ItemName(next.ItemId)} from {next.Offer.NpcName}."), false);
        deadline = DateTime.UtcNow.AddSeconds(6);
        Wait(1.2);
    }

    public void Cancel()
    {
        travel.Cancel();
        if (spending?.PendingFor(this) > 0)
            spending.Cancel(Services.ClientState.IsLoggedIn && !Scene.Busy
                && Questions.Answer(PurchaseQuestion.Value, yes: false) == QuestionAnswer.Answered, this);
        if (!OtherPurchasePending && step is Step.Talk or Step.Menu or Step.Buying or Step.Closing) Interact.Close("Shop");
        step = Step.Idle;
    }

    private void Fail(string message)
    {
        spending?.Cancel(declined: false, this);
        travel.Cancel();
        Status = message;
        if (failureWindow.Begin())
        {
            step = Step.FailureCleanup;
            return;
        }
        Failure = message;
        step = Step.Failed;
    }

    private void Wait(double seconds) => waitUntil = DateTime.UtcNow.AddSeconds(seconds);
}
