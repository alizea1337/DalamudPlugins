using System;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Modules.Logbook.Game;
using Provenance.Modules.Logbook.Logic;

namespace Provenance.Modules.Logbook.Run;

/// <summary>One visit to a gil merchant. Every physical stack is chosen afresh by the current run's ledger.</summary>
internal sealed unsafe class LogbookSeller(CoreContext core, Func<LogSaleSlot?> next, Action<LogSaleSlot> forgetStack)
{
    public const string CheckLastSale = "Check your bags and the merchant's shop, then press Resume. If the last sale still cannot be confirmed, stop Logbook and start a new run.";
    private enum Step { Idle, Travel, Talk, Choose, Context, DismissContext, Receipt, Decline, Close, Done, Failed }
    private readonly Travel travel = new() { RoofAware = true };
    private Step step;
    private VendorOffer? vendor;
    private ulong character, actor;
    private bool spoke, requestedBags, observedDismissal, protectedStack;
    private LogSalePrompt? answered;
    private uint shopWindow, contextOwner, openedBags;
    private DateTime deadline, nextAction;
    private LogSaleSlot selected;
    private LogSaleReceipt? receipt;

    public bool Finished => step is Step.Idle or Step.Done or Step.Failed;
    public string? Failure { get; private set; }
    public string Status { get; private set; } = "";
    public bool UnconfirmedSale => receipt.HasValue;

    public void Begin()
    {
        if (!Finished) return;
        if (receipt.HasValue) { step = Step.Failed; Status = Failure = CheckLastSale; return; }
        Failure = null;
        nextAction = default;
        if (!LogbookCharacter.Ready || next() is not { } first) { step = Step.Done; return; }
        character = Services.PlayerState.ContentId;
        if (!CheckGil(LogbookShop.Gil, first)) return;
        if (ShopOrMenuOpen || Interact.IsOpen("Talk") || LogbookShop.AnyDialog)
        { Fail("Close the open shop or dialogue before Logbook visits a merchant."); return; }
        vendor = Merchant();
        if (vendor == null) { Fail("Logbook could not find a gil merchant you can reach."); return; }
        var npc = Interact.Nearest(ObjectKind.EventNpc, id => id == vendor.NpcId);
        if (npc != null && Services.ClientState.TerritoryType == vendor.TerritoryId && Interact.InReach(npc) == true)
        { Move(Step.Talk, $"Opening the shop at {vendor.NpcName}", 30); return; }
        if (!Vnav.Available) { Fail("Navigation is unavailable for the trip to the merchant."); return; }
        travel.GoTo(vendor.NpcName, vendor.TerritoryId, vendor.Position, 3.5f,
            () => Interact.Nearest(ObjectKind.EventNpc, id => id == vendor.NpcId)?.Position, useAethernet: false);
        Move(Step.Travel, $"Visiting {vendor.NpcName} to sell Logbook items", 360);
    }

    private bool Ready => LogbookCharacter.Ready && character != 0 && Services.PlayerState.ContentId == character;
    private static bool ShopOrMenuOpen => Interact.IsOpen("Shop") || Interact.IsOpen("SelectString") || Interact.IsOpen("SelectIconString");

    private VendorOffer? Merchant()
    {
        if (core.Plans.Catalog is not { } catalog || Services.Objects.LocalPlayer is not { } me) return null;
        var shops = catalog.Vendors.Shops;
        var here = Services.ClientState.TerritoryType;
        var local = shops.Where(s => s.TerritoryId == here).OrderBy(s => Vector2.DistanceSquared(s.Position, new(me.Position.X, me.Position.Z)))
            .ThenBy(s => s.MenuLabels.Count).ThenBy(s => s.ShopId).FirstOrDefault();
        if (local != null) return local;

        var gil = LogbookShop.Gil;
        return (from destination in Teleporter.Unlocked()
                where destination.GilCost <= gil && destination.Estate == null
                let at = Teleporter.Position(destination.AetheryteId)
                where at.HasValue
                let position = at.GetValueOrDefault()
                join shop in shops on destination.TerritoryId equals shop.TerritoryId
                orderby destination.GilCost, Vector2.DistanceSquared(shop.Position, new(position.X, position.Z)), shop.MenuLabels.Count, shop.ShopId
                select shop).FirstOrDefault();
    }

    public void Tick()
    {
        if (Finished) return;
        var now = DateTime.UtcNow;
        if (now >= deadline) { Fail(receipt.HasValue ? CheckLastSale : "The merchant visit took too long."); return; }
        if (!Ready || now < nextAction) return;
        if (step == Step.Travel)
        {
            if (ShopOrMenuOpen || Interact.IsOpen("Talk") || Interact.IsOpen("TelepotTown") || LogbookShop.AnyDialog)
            { Fail("A dialogue opened on the way to the merchant. Close it before resuming."); return; }
            travel.Tick();
            Status = travel.Status;
            if (travel.Current == Travel.State.Failed) Fail(travel.Failure ?? "Could not reach the merchant.");
            else if (travel.Current == Travel.State.Arrived) Move(Step.Talk, $"Opening the shop at {vendor!.NpcName}", 30);
            return;
        }
        if (Scene.Busy) return;
        if (step == Step.Talk) { Talk(now); return; }
        if (step == Step.Close)
        {
            if (!Interact.IsOpen("Shop")) Finish();
            return;
        }
        if (LogbookShop.Open() != (vendor!.ShopId, shopWindow))
        { Fail("The merchant's shop changed or closed during the visit."); return; }
        switch (step)
        {
            case Step.Choose: Choose(); break;
            case Step.Context: Select(); break;
            case Step.DismissContext:
                if (!Interact.IsOpen("ContextMenu")) Move(Step.Choose, "Checking the next Logbook stack", 12);
                break;
            case Step.Receipt: Verify(); break;
            case Step.Decline:
                if (DeclineConfirmed())
                {
                    receipt = null;
                    if (protectedStack) forgetStack(selected);
                    Move(Step.Choose, "Checking the next Logbook stack", 12);
                }
                break;
        }
    }

    private void Talk(DateTime now)
    {
        var offer = vendor!;
        if (LogbookShop.AnyDialog) { Fail("Another dialogue opened before the merchant was ready."); return; }
        if (Interact.IsOpen("Shop"))
        {
            if (!spoke) { Fail("Another shop was already open."); return; }
            if (LogbookShop.Open() is not { } open) return;
            if (open.Shop != offer.ShopId) { Fail("The merchant opened a different shop."); return; }
            shopWindow = open.Window;
            Interact.StopApproach(actor);
            Move(Step.Choose, "Checking the items Logbook can sell", 12);
            return;
        }
        if (Interact.Menu() is { } menu)
        {
            if (!spoke || Services.Targets.Target?.GameObjectId != actor) { Fail("Another menu is open."); return; }
            var matches = menu.Where(m => offer.MenuLabels.Any(label => MenuText.Same(m.Text, label))).ToArray();
            if (matches.Length != 1) { Fail($"Could not identify the gil shop at {offer.NpcName}."); return; }
            matches[0].Select();
            nextAction = now.AddSeconds(0.7);
            return;
        }
        if (Interact.IsOpen("Talk"))
        {
            if (!spoke || Services.Targets.Target?.GameObjectId != actor) { Fail("Another conversation is open."); return; }
            if (Interact.SkipTalk()) nextAction = now.AddSeconds(0.5);
            return;
        }
        if (spoke) return;
        var npc = Interact.Nearest(ObjectKind.EventNpc, id => id == offer.NpcId);
        if (Services.ClientState.TerritoryType != offer.TerritoryId || npc == null) { Fail($"Could not find {offer.NpcName} here."); return; }
        if (Interact.Refusal(npc) is { } why) { Fail(why); return; }
        actor = npc.GameObjectId;
        spoke = Interact.With(npc);
        nextAction = now.AddSeconds(0.6);
    }

    private void Choose()
    {
        if (LogbookShop.AnyDialog) { Fail("Another inventory menu or dialogue opened at the merchant."); return; }
        if (!LogbookShop.Idle) return;
        if (next() is not { } candidate)
        {
            Interact.Close("Shop");
            Move(Step.Close, "Closing the merchant's shop", 8);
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
            Move(Step.Context, "Selecting the Logbook stack to sell", 8);
    }

    private void Select()
    {
        if (Interact.IsOpen("SelectYesno") || Interact.IsOpen("InputNumeric"))
        { Fail("An unexpected question opened before selling."); return; }
        if (Interact.Ready("ContextMenu") == null) return;
        // Check the remaining crafting needs and stock again at the actual sale, after all travel and menu waits.
        if (!LogbookShop.OwnsContext(selected, contextOwner)) { Fail("The selected stack or its inventory menu changed."); return; }
        if (next() != selected)
        {
            Interact.Close("ContextMenu");
            Move(Step.DismissContext, "Keeping the stack and checking the remaining Logbook items", 8);
            return;
        }
        if (!LogbookShop.Idle || LogbookShop.Count(selected) is not { } before || before < selected.Quantity) return;
        var gil = LogbookShop.Gil;
        if (!CheckGil(gil, selected)) return;
        receipt = new(before, selected.Quantity, gil.GetValueOrDefault());
        answered = null;
        observedDismissal = protectedStack = false;
        Move(Step.Receipt, "Waiting for the merchant to pay for the stack", 12);
        // Set the pending receipt before sending the click, so even an exception cannot cause another sale attempt.
        if (!LogbookShop.ClickSell(selected, contextOwner))
        {
            receipt = null;
            step = Step.Context;
            Fail("This merchant did not offer to buy the selected stack.");
        }
    }

    private void Verify()
    {
        var gil = LogbookShop.Gil;
        if (receipt!.Value.Confirmed(LogbookShop.Count(selected), gil, LogbookShop.SlotCleared(selected)))
        {
            receipt = null;
            forgetStack(selected);
            Move(Step.Choose, "Checking the next Logbook stack", 12);
            return;
        }
        if (LogbookShop.CurrentPrompt(selected, shopWindow, contextOwner) is not { } prompt || prompt == answered) return;
        protectedStack |= prompt.MustKeep;
        observedDismissal = true;
        bool eligible = !protectedStack && next() == selected;
        if (eligible && !CheckGil(gil, selected, LogbookShop.QuotedUnitPrice(selected))) return;
        // An exception after a Yes click leaves its outcome unknown. A failed pre-click check leaves the prompt unanswered.
        observedDismissal = !eligible;
        if (ReplyOnce(prompt, eligible))
        {
            if (!eligible) Move(Step.Decline, "Keeping the stack in your bags", 12);
        }
        else if (answered == null) observedDismissal = true;
    }

    private bool ReplyOnce(LogSalePrompt prompt, bool accept)
    {
        try { return prompt.TrySend(ref answered, () => LogbookShop.Reply(selected, shopWindow, contextOwner, prompt, accept)); }
        catch (Exception e)
        {
            Services.Log.Warning(e, "Could not confirm the Logbook merchant button press");
            step = Step.Failed;
            Status = Failure = CheckLastSale;
            return false;
        }
    }

    private bool DeclineConfirmed() => vendor != null && receipt!.Value.Declined(observedDismissal,
        LogbookShop.Settled(vendor.ShopId, shopWindow), LogbookShop.Count(selected), LogbookShop.Matches(selected));

    /// <summary>On explicit Resume, retire a proven sale or a recognised, dismissed sale prompt. No uncertain request is repeated.</summary>
    public string? ReviewReceipt()
    {
        if (receipt is not { } pending) return null;
        if (!Ready || Scene.Busy) return CheckLastSale;
        if (!pending.Confirmed(LogbookShop.Count(selected), LogbookShop.Gil, LogbookShop.SlotCleared(selected)) && !DeclineConfirmed())
            return CheckLastSale;
        receipt = null;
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
        Fail(gil == null ? "Logbook could not read your gil balance." : "You cannot receive the full price of this stack. Spend some gil before selling.");
        return false;
    }

    private void Move(Step to, string status, int seconds)
    {
        step = to;
        Status = status;
        deadline = DateTime.UtcNow.AddSeconds(seconds);
    }

    public void Cancel()
    {
        if (step == Step.Travel) travel.Cancel();
        if (actor != 0 && Ready) Interact.StopApproach(actor);
        if (step == Step.Talk && Ready && !Scene.Busy && spoke && Services.Targets.Target?.GameObjectId == actor
            && vendor != null && !LogbookShop.AnyDialog && Interact.Menu() is { } menu
            && menu.Any(entry => vendor.MenuLabels.Any(label => MenuText.Same(entry.Text, label))))
            Interact.Close(Interact.IsOpen("SelectIconString") ? "SelectIconString" : "SelectString");
        if (Ready && !Scene.Busy && shopWindow != 0 && vendor != null && LogbookShop.Open() == (vendor.ShopId, shopWindow))
        {
            if (step is Step.Context or Step.DismissContext && LogbookShop.OwnsContext(selected, contextOwner)) Interact.Close("ContextMenu");
            if (receipt.HasValue && LogbookShop.CurrentPrompt(selected, shopWindow, contextOwner) is { } prompt && prompt != answered)
            {
                observedDismissal = true;
                protectedStack |= prompt.MustKeep;
                ReplyOnce(prompt, false);
            }
            if (!receipt.HasValue && !LogbookShop.AnyDialog) Interact.Close("Shop");
        }
        step = Step.Idle;
        if (receipt.HasValue) return; // Keep character, merchant, stack and prompt evidence for an explicit Resume.
        if (Ready && !LogbookShop.AnyDialog) LogbookShop.CloseBags(openedBags);
        vendor = null;
        spoke = requestedBags = observedDismissal = protectedStack = false;
        answered = null;
        actor = shopWindow = contextOwner = openedBags = 0;
    }

    private void Finish() { Cancel(); step = Step.Done; Status = "Finished selling Logbook items"; }
    private void Fail(string reason) { Cancel(); step = Step.Failed; Status = Failure = reason; }
}
