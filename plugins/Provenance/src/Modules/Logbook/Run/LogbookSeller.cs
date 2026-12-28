using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Logbook.Game;
using Provenance.Modules.Logbook.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Logbook.Run;

/// <summary>
/// One visit to a gil merchant, or to the next one when the nearest can't be reached or talked to. Every physical stack is chosen
/// afresh by the current run's ledger.
/// </summary>
internal sealed unsafe class LogbookSeller(CoreContext core, Func<LogSaleSelection> next, Action<LogSaleSlot> forgetStack,
    Action<LogSaleSlot> giveUpStack) : ILogSaleCounter
{
    public static string CheckLastSale => L("Check your bags and the merchant's shop, then press Resume. If the last sale still cannot be confirmed, stop Logbook and start a new run.");
    private enum Step { Idle, Travel, Talk, Reopen, Choose, Context, DismissContext, Receipt, Close, Done, Failed }
    private readonly Travel travel = new() { RoofAware = true, NoShards = true };
    private readonly LogSaleMerchants merchants = new();
    private readonly SecondTries again = new();
    private Step step;
    private VendorOffer? vendor;
    private ulong character, actor;
    private bool spoke, requestedBags;
    private readonly ArrivalLook arrival = new();
    private int sold, soldHere, reopenedInVain;
    private uint shopWindow, contextOwner, openedBags;
    private DateTime deadline, nextAction;
    private LogSaleMenu preparation = new();
    private LogSaleSlot selected;
    private LogSaleTransaction? transaction;

    public bool Finished => step is Step.Idle or Step.Done or Step.Failed;
    public string? Failure { get; private set; }
    public string Status { get; private set; } = "";
    public bool UnconfirmedSale => transaction?.Pending == true;

    public void Begin(LogSaleSlot first)
    {
        if (!Finished) return;
        if (UnconfirmedSale) { step = Step.Failed; Status = Failure = CheckLastSale; return; }
        Failure = null;
        nextAction = default;
        again.Reset();
        sold = reopenedInVain = 0;
        character = Services.PlayerState.ContentId;
        if (!CheckGil(LogbookShop.Gil, first)) return;
        if (UnexpectedWindow(null))
        { Fail(L("Close the open shop or dialogue before Logbook visits a merchant.")); return; }
        if (merchants.First(Merchants(), m => m.NpcId) is not { } merchant)
        { Fail(L("Logbook could not find a gil merchant you can reach.")); return; }
        Visit(merchant);
    }

    private void Visit(VendorOffer merchant)
    {
        vendor = merchant;
        var npc = Interact.Nearest(ObjectKind.EventNpc, id => id == vendor.NpcId);
        if (npc != null && Services.ClientState.TerritoryType == vendor.TerritoryId && Interact.InReach(npc) == true)
        { Move(Step.Talk, L($"Opening the shop at {vendor.NpcName}"), 30); return; }
        travel.GoTo(vendor.NpcName, vendor.TerritoryId, vendor.Position, 3.5f,
            () => Interact.Nearest(ObjectKind.EventNpc, id => id == vendor.NpcId)?.Position, vendor.Height, useAethernet: false, variedEnd: true, heightFromTable: true);
        Move(Step.Travel, L($"Visiting {vendor.NpcName} to sell Logbook items"), 360);
    }

    /// <summary>
    /// The merchant can't be reached or talked to: on to the next one, or stop with the reason when the visit has tried enough of
    /// them. Only before a shop was opened: a problem at the counter stops for the player.
    /// </summary>
    private void TryAnother(string reason)
    {
        var missed = vendor!.NpcId;
        if (sold > 0) { EndEarly(reason); return; }
        if (merchants.Next(missed, Merchants(), m => m.NpcId) is not { } merchant) { Fail(reason); return; }
        DebugLog.Write("logbook", $"Merchant {missed} left out ({reason}); trying merchant {merchant.NpcId} in zone {merchant.TerritoryId}.");
        Cancel();
        Visit(merchant);
    }

    /// <summary>The way was refused for a passing reason: the same merchant once more, before it is left out for the rest of the run.</summary>
    private void TryAgain(string reason)
    {
        var merchant = vendor!;
        DebugLog.Write("logbook", $"Asking for the way to merchant {merchant.NpcId} once more ({reason}).");
        Cancel();
        Visit(merchant);
    }

    private bool Ready => LogbookCharacter.Ready && character != 0 && Services.PlayerState.ContentId == character;
    private static bool UnexpectedWindow(Travel? trip)
    {
        var question = Interact.IsOpen("SelectYesno");
        return LogSaleStart.UnexpectedWindow(trip?.TransportEvent ?? LinkEventState.None,
            menu: Interact.IsOpen("SelectString") || Interact.IsOpen("SelectIconString") || Interact.IsOpen("Talk"),
            other: Interact.IsOpen("Shop") || Interact.IsOpen("TelepotTown") || LogbookShop.BagDialog,
            question: question, ticket: question && trip?.HasTicketWindow == true);
    }

    /// <summary>The merchants to sell to, best first: those in this zone by distance, then those a teleport reaches, the cheapest first.</summary>
    private IEnumerable<VendorOffer> Merchants()
    {
        if (core.Plans.Catalog is not { } catalog || Services.Objects.LocalPlayer is not { } me) return [];
        var shops = catalog.Vendors.Shops;
        var here = Services.ClientState.TerritoryType;
        return shops.Where(s => s.TerritoryId == here).OrderBy(s => Vector2.DistanceSquared(s.Position, new(me.Position.X, me.Position.Z)))
            .ThenBy(s => s.MenuLabels.Count).ThenBy(s => s.ShopId)
            .Concat(ByTeleport(shops));
    }

    // An iterator: the teleport list is read only when no merchant of this zone is left.
    private static IEnumerable<VendorOffer> ByTeleport(IEnumerable<VendorOffer> shops)
    {
        if (LogbookShop.Gil is not { } gil) yield break;
        var payment = Teleporter.Payment;
        var offers =
                from destination in Teleporter.Unlocked()
                where payment.CanPay(destination.GilCost, gil) && destination.Estate == null
                let at = Teleporter.Position(destination.AetheryteId)
                where at.HasValue
                let position = at.GetValueOrDefault()
                join shop in shops on destination.TerritoryId equals shop.TerritoryId
                orderby destination.GilCost, Vector2.DistanceSquared(shop.Position, new(position.X, position.Z)), shop.MenuLabels.Count, shop.ShopId
                select shop;
        foreach (var offer in offers) yield return offer;
    }

    public void Tick()
    {
        if (Finished) return;
        var now = DateTime.UtcNow;
        if (now >= (transaction?.Deadline ?? deadline))
        {
            if (transaction != null) { TickReceipt(now); return; }
            TraceTimeout();
            if (Ready && !Scene.Busy && step == Step.Context && MenuGivenUp) { Keep("its menu didn't open or never filled"); return; }
            if (Ready && step == Step.Talk) { TryAnother(L("The merchant visit took too long.")); return; }
            if (Ready && step == Step.Reopen && sold > 0) { EndEarly(L("The merchant visit took too long.")); return; }
            if (Ready && step == Step.Choose && LogbookShop.AnyDialog) Fail(L("Another inventory menu or dialogue opened at the merchant."));
            else if (Ready && step == Step.Choose && !Scene.Busy) ShopGone(now, L("The merchant visit took too long."));
            else Fail(L("The merchant visit took too long."));
            return;
        }
        if (!Ready) { preparation.Interrupted(); return; }
        if (step == Step.Context && Interact.IsOpen("ContextMenu")) preparation.Seen();
        if (now < nextAction || step != Step.Travel && Scene.Busy) { preparation.Interrupted(); return; }
        if (step == Step.Travel)
        {
            if (UnexpectedWindow(travel))
            { Fail(L("A dialogue opened on the way to the merchant. Close it before resuming.")); return; }
            travel.Tick();
            Status = travel.Status;
            if (travel.Current == Travel.State.Failed)
            {
                var why = travel.Failure ?? L("Could not reach the merchant.");
                // Another trip only for a failure that is the merchant's own place, and none after a ticket question: it would ask for a payment again.
                if (!travel.SpotOutOfReach || travel.StoppedByPlayer || travel.TicketFailure != null) Fail(why);
                else if (again.Take(vendor!.NpcId, travel.PassingRefusal, travel.AskedForTicket)) TryAgain(why);
                else TryAnother(why);
            }
            else if (travel.Current == Travel.State.Arrived) { arrival.Begin(now); Move(Step.Talk, L($"Opening the shop at {vendor!.NpcName}"), 30); }
            return;
        }
        if (step == Step.Talk) { Talk(now); return; }
        if (step == Step.Reopen)
        {
            var next = LogSaleShop.Return(shop: Interact.IsOpen("Shop"), talk: Interact.IsOpen("Talk"), menu: Interact.Menu() != null, held: GameState.Occupied);
            if (next == LogSaleReturn.Line)
            {
                if (Services.Targets.Target?.GameObjectId != actor) Fail(L("Another conversation is open."));
                else if (Interact.SkipTalk()) nextAction = now.AddSeconds(0.5);
            }
            if (next is not (LogSaleReturn.Menu or LogSaleReturn.Merchant)) return;
            shopWindow = 0;
            spoke = next == LogSaleReturn.Menu;
            Move(Step.Talk, Status, 30);
            return;
        }
        if (step == Step.Close)
        {
            if (!Interact.IsOpen("Shop")) Finish();
            return;
        }
        // The Sell click is out: the bags and the gil say how it went, whatever the shop's window does meanwhile.
        if (step == Step.Receipt) { TickReceipt(now); return; }
        // A visible shop can briefly lose readiness while updating its lists. Never act on that frame.
        var open = LogbookShop.Open();
        if (open == null && Interact.VisibleWindow("Shop") == shopWindow && Interact.Ready("Shop") == null)
        { preparation.ShopLost(now, there: true); preparation.Interrupted(); return; }
        var there = open == (vendor!.ShopId, shopWindow);
        if (preparation.ShopLost(now, there))
        { ShopGone(now, L("The merchant's shop changed or closed during the visit.")); return; }
        if (!there) { preparation.Interrupted(); return; }
        switch (step)
        {
            case Step.Choose: Choose(now); break;
            case Step.Context: Select(now); break;
            case Step.DismissContext:
                if (!Interact.IsOpen("ContextMenu")) Move(Step.Choose, L("Checking the next Logbook stack"), 12);
                break;
        }
    }

    /// <summary>The shop closed or stopped taking stacks: opened again when it took one since it was opened, else the visit stops.</summary>
    private void ShopGone(DateTime now, string reason)
    {
        DebugLog.Write("logbook", $"[!] {reason} Opened as shop {vendor!.ShopId} in window {shopWindow}, {soldHere} stacks sold in it; now {LogbookShop.Describe()}.");
        switch (LogSaleShop.Lost(sold, soldHere, reopenedInVain, LogbookShop.AnyDialog, LogbookShop.Shown is var shown && shown != 0 && shown != vendor.ShopId))
        {
            case LogSaleLoss.Hold: Fail(reason); return;
            case LogSaleLoss.EndVisit: EndEarly(reason); return;
        }
        if (soldHere == 0) reopenedInVain++;
        Interact.Close("Shop");
        contextOwner = 0;
        Move(Step.Reopen, L($"Opening the shop at {vendor.NpcName}"), 8);
        nextAction = now.AddSeconds(1);
    }

    private void Talk(DateTime now)
    {
        var offer = vendor!;
        if (LogbookShop.AnyDialog) { Fail(L("Another dialogue opened before the merchant was ready.")); return; }
        if (Interact.IsOpen("Shop"))
        {
            if (!spoke) { Fail(L("Another shop was already open.")); return; }
            if (LogbookShop.Open() is not { } open) return;
            if (open.Shop != offer.ShopId) { Fail(L("The merchant opened a different shop.")); return; }
            shopWindow = open.Window;
            soldHere = 0;
            // Bags the visit opened itself may have gone with the last shop.
            if (LogbookShop.InventoryWindow == 0) { requestedBags = false; openedBags = 0; }
            Interact.StopApproach(actor);
            Move(Step.Choose, L("Checking the items Logbook can sell"), 12);
            return;
        }
        if (Interact.Menu() is { } menu)
        {
            if (!spoke || Services.Targets.Target?.GameObjectId != actor) { Fail(L("Another menu is open.")); return; }
            var matches = menu.Where(m => offer.MenuLabels.Any(label => MenuText.Same(m.Text, label))).ToArray();
            if (matches.Length != 1) { Fail(L($"Could not identify the gil shop at {offer.NpcName}.")); return; }
            matches[0].Select();
            nextAction = now.AddSeconds(0.7);
            return;
        }
        if (Interact.IsOpen("Talk"))
        {
            if (!spoke || Services.Targets.Target?.GameObjectId != actor) { Fail(L("Another conversation is open.")); return; }
            if (Interact.SkipTalk()) nextAction = now.AddSeconds(0.5);
            return;
        }
        if (spoke) return;
        var npc = Interact.Nearest(ObjectKind.EventNpc, id => id == offer.NpcId);
        if (Services.ClientState.TerritoryType != offer.TerritoryId) { Fail(L($"Could not find {offer.NpcName} here.")); return; }
        if (arrival.Waiting(npc != null, now)) { nextAction = now.AddSeconds(0.3); return; }
        if (npc == null) { TryAnother(L($"Could not find {offer.NpcName} here.")); return; }
        if (Interact.RefusalOnFoot(npc) is { } why) { TryAnother(why); return; }
        actor = npc.GameObjectId;
        spoke = Interact.TryStart(npc, rules: new LinkRules(NoShards: true)) == true;
        nextAction = now.AddSeconds(0.6);
    }

    private void Choose(DateTime now)
    {
        if (!preparation.Ready(now, LogbookShop.Idle, LogbookShop.AnyDialog)) return;
        var selection = next();
        if (!selection.Readable) return;
        if (selection.Stack is not { } candidate)
        {
            Interact.Close("Shop");
            Move(Step.Close, L("Closing the merchant's shop"), 8);
            return;
        }
        selected = candidate;
        if (LogbookShop.InventoryWindow == 0)
        {
            if (!requestedBags) { requestedBags = true; LogbookShop.ShowBags(); }
            return;
        }
        if (requestedBags && openedBags == 0) openedBags = LogbookShop.InventoryWindow;
        if (LogbookShop.OpenContext(candidate, out contextOwner))
        {
            preparation.Requested(now);
            Move(Step.Context, L("Selecting the Logbook stack to sell"), 8);
        }
    }

    private void Select(DateTime now)
    {
        if (Interact.IsOpen("SelectYesno") || Interact.IsOpen("InputNumeric"))
        { Fail(L("An unexpected question opened before selling.")); return; }
        if (!Interact.IsOpen("ContextMenu"))
        {
            if (preparation.RetryMissing(now, LogbookShop.Idle && LogbookShop.InventoryWindow == contextOwner, Reopen))
                DebugLog.Write("logbook", $"Requested a missing inventory menu again for item {selected.ItemId} before selling.");
            return;
        }
        if (Interact.Ready("ContextMenu") == null) return;
        // Check the remaining crafting needs and stock again at the actual sale, after all travel and menu waits.
        if (!LogbookShop.OwnsContext(selected, contextOwner)) { Fail(L("The selected stack or its inventory menu changed.")); return; }
        var maySell = next().MaySell(selected);
        if (maySell == null) return;
        if (maySell == false)
        {
            Interact.Close("ContextMenu");
            Move(Step.DismissContext, L("Keeping the stack and checking the remaining Logbook items"), 8);
            return;
        }
        if (!LogbookShop.Idle || LogbookShop.Count(selected) is not { } before || before < selected.Quantity) return;
        var gil = LogbookShop.Gil;
        if (!CheckGil(gil, selected)) return;
        // Keep the original menu deadline until an actual click. Never retry a click with an uncertain result.
        if (LogbookShop.ClickSell(selected, contextOwner, () =>
        {
            Move(Step.Receipt, L("Waiting for the merchant to pay for the stack"), 12);
            transaction = new(new LogSaleReceipt(before, selected.Quantity, gil.GetValueOrDefault()), deadline);
            DebugLog.Write("logbook", $"Merchant sale clicked, item {selected.ItemId} x{selected.Quantity}.");
        }) != false) return;
        if (UnconfirmedSale) Fail(CheckLastSale);
        else if (MenuGivenUp) Keep("the merchant didn't offer to buy it");
        else Fail(L("This merchant did not offer to buy the selected stack."));
    }

    // No question or quantity window, and an open menu is the one this visit asked for.
    private bool MenuGivenUp => !Interact.IsOpen("SelectYesno") && !Interact.IsOpen("InputNumeric")
        && (!Interact.IsOpen("ContextMenu") || LogbookShop.OwnsContext(selected, contextOwner));

    /// <summary>One stack that can't be sold doesn't hold up the others: it stays in the bags for good.</summary>
    private void Keep(string why)
    {
        DebugLog.Write("logbook", $"[!] Item {selected.ItemId} x{selected.Quantity} from bag {selected.Bag} is kept: {why}.");
        forgetStack(selected);
        if (Interact.IsOpen("ContextMenu")) Interact.Close("ContextMenu");
        Move(Step.DismissContext, L("Keeping the stack and checking the remaining Logbook items"), 8);
    }

    // A stack no longer to be sold is kept without a menu to close; otherwise asks for the menu again under the same owner rules.
    private bool Reopen()
    {
        var maySell = next().MaySell(selected);
        if (maySell == false)
        {
            Move(Step.Choose, L("Keeping the stack and checking the remaining Logbook items"), 12);
            return false;
        }
        if (maySell != true || !LogbookShop.OpenContext(selected, out var owner)) return false;
        contextOwner = owner;
        return true;
    }

    private void TickReceipt(DateTime now)
    {
        var sale = transaction!;
        var troubled = sale.Trouble != null;
        LogSaleProgress progress;
        try { progress = sale.Tick(now, this); }
        catch (Exception e) { UncertainTransaction(e); return; }
        if (!troubled && sale.Trouble is { } trouble)
            DebugLog.Write("logbook", $"[!] Merchant sale of item {selected.ItemId}: checking it failed ({trouble.GetType().Name}: {trouble.Message}); looking again.");
        if (progress == LogSaleProgress.TimedOut)
        {
            TraceTimeout();
            // The transaction has already tried to decline its owned prompt. Preserve it for Resume.
            Status = Failure = CheckLastSale;
            step = Step.Failed;
            return;
        }
        if (progress == LogSaleProgress.Wait)
        {
            if (sale.Declining) Status = L("Keeping the stack in your bags");
            return;
        }
        transaction = null;
        if (progress == LogSaleProgress.Sold) { sold++; soldHere++; reopenedInVain = 0; }
        DebugLog.Write("logbook", $"Merchant {progress}, item {selected.ItemId} x{selected.Quantity}, {sold} stacks sold this visit.");
        if (progress == LogSaleProgress.Sold || sale.ProtectedStack) forgetStack(selected);
        Move(Step.Choose, L("Checking the next Logbook stack"), 12);
    }

    LogSalePrompt? ILogSaleCounter.Prompt => Ready && !Scene.Busy && vendor != null && LogbookShop.Open() == (vendor.ShopId, shopWindow)
        ? LogbookShop.CurrentPrompt(selected, shopWindow, contextOwner) : null;

    bool? ILogSaleCounter.MaySell()
    {
        var maySell = next().MaySell(selected);
        if (maySell != true) return maySell;
        if (!LogbookShop.Matches(selected)) return false;
        return CheckGil(LogbookShop.Gil, selected, LogbookShop.QuotedUnitPrice(selected)) ? true : null;
    }

    bool ILogSaleCounter.Reply(LogSalePrompt prompt, bool accept) => LogbookShop.Reply(selected, shopWindow, contextOwner, prompt, accept);

    bool ILogSaleCounter.Confirmed(LogSaleReceipt pending)
        => Ready && !Scene.Busy && pending.Confirmed(LogbookShop.Count(selected), LogbookShop.Gil, LogbookShop.SlotCleared(selected));

    bool ILogSaleCounter.Declined(LogSaleReceipt pending, bool dismissed)
        => Ready && !Scene.Busy && vendor != null && pending.Declined(dismissed, LogbookShop.Settled(vendor.ShopId, shopWindow), LogbookShop.Count(selected), LogbookShop.Matches(selected));

    private void TraceTimeout()
    {
        var state = "shop unavailable";
        if (Ready && !Scene.Busy && shopWindow != 0 && vendor != null && LogbookShop.Open() == (vendor.ShopId, shopWindow))
            state = $"shop idle {LogbookShop.Idle}, bags {LogbookShop.InventoryWindow != 0}, menu {Interact.IsOpen("ContextMenu")}, "
                + $"quantity {Interact.IsOpen("InputNumeric")}, question {Interact.IsOpen("SelectYesno")}";
        DebugLog.Write("logbook", $"Merchant timeout at {step} after {sold} stacks sold, item {selected.ItemId}, {state}.");
    }

    private void UncertainTransaction(Exception e)
    {
        Services.Log.Warning(e, "Could not verify the Logbook merchant transaction");
        DebugLog.Write("logbook", $"[!] Merchant sale of item {selected.ItemId} couldn't be checked ({e.GetType().Name}: {e.Message}).");
        step = Step.Failed;
        Status = Failure = CheckLastSale;
    }

    public void GiveUpUnconfirmed()
    {
        if (UnconfirmedSale) giveUpStack(selected);
    }

    /// <summary>On explicit Resume, retire a proven sale or a recognised, dismissed sale prompt. No uncertain request is repeated.</summary>
    public string? ReviewReceipt()
    {
        if (transaction == null) return null;
        if (!Ready || Scene.Busy || !transaction.ReviewReceipt(this)) return CheckLastSale;
        transaction = null;
        // A player who declined during the pause has asked to keep this stack too.
        forgetStack(selected);
        Cancel();
        Failure = null;
        return null;
    }

    private bool CheckGil(int? gil, LogSaleSlot stack, uint? merchantQuote = null)
    {
        if (LogSaleReceipt.CanReceiveGil(gil, Services.Condition[ConditionFlag.OnFreeTrial],
                merchantQuote ?? LogbookShop.UnitPrice(stack.ItemId), stack.Quantity, merchantQuote == null && stack.HighQuality)) return true;
        Fail(gil == null ? L("Logbook could not read your gil balance.") : L("You cannot receive the full price of this stack. Spend some gil before selling."));
        return false;
    }

    private void Move(Step to, string status, int seconds)
    {
        if (to == Step.Choose) preparation = new();
        step = to;
        Status = status;
        deadline = DateTime.UtcNow.AddSeconds(seconds);
    }

    public void Cancel()
    {
        if (step == Step.Receipt && UnconfirmedSale)
            DebugLog.Write("logbook", $"[!] Merchant visit left with the sale of item {selected.ItemId} x{selected.Quantity} not confirmed yet.");
        if (step == Step.Travel) travel.Cancel();
        if (actor != 0 && Ready) Interact.StopApproach(actor);
        if (step is Step.Talk or Step.Reopen && Ready && !Scene.Busy && spoke && Services.Targets.Target?.GameObjectId == actor
            && vendor != null && !LogbookShop.AnyDialog && Interact.Menu() is { } menu
            && menu.Any(entry => vendor.MenuLabels.Any(label => MenuText.Same(entry.Text, label))))
            Interact.Close(Interact.IsOpen("SelectIconString") ? "SelectIconString" : "SelectString");
        if (Ready && !Scene.Busy && shopWindow != 0 && vendor != null && LogbookShop.Open() == (vendor.ShopId, shopWindow))
        {
            if (step is Step.Context or Step.DismissContext && LogbookShop.OwnsContext(selected, contextOwner)) Interact.Close("ContextMenu");
            if (transaction != null)
            {
                try { transaction.Cancel(this); }
                catch (Exception e) { UncertainTransaction(e); }
            }
        }
        // Also one that no longer counts as open to sales: the visit opened it.
        if (Ready && transaction == null && !LogbookShop.AnyDialog && shopWindow != 0 && Interact.VisibleWindow("Shop") == shopWindow) Interact.Close("Shop");
        step = Step.Idle;
        if (UnconfirmedSale) return; // Keep character, merchant, stack and prompt evidence for an explicit Resume.
        if (Ready && !LogbookShop.AnyDialog) LogbookShop.CloseBags(openedBags);
        vendor = null;
        selected = default;
        spoke = requestedBags = false;
        actor = shopWindow = contextOwner = openedBags = 0;
    }

    private void Finish() { Cancel(); step = Step.Done; Status = L("Finished selling Logbook items"); }

    /// <summary>The visit can't go on but sold something, so the bags have room again: the run goes on, and sells the rest on its next visit.</summary>
    private void EndEarly(string reason)
    {
        DebugLog.Write("logbook", $"[!] Merchant visit ended at {step} after {sold} stacks: {reason}");
        Finish();
    }

    private void Fail(string reason)
    {
        // An open sale puts its own message in this one's place: the reason is kept here.
        DebugLog.Write("logbook", $"[!] Merchant visit failed at {step}: {reason}");
        Cancel();
        step = Step.Failed;
        Status = Failure = reason;
    }
}
