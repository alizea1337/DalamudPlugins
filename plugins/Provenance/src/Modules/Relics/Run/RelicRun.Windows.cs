using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.UI;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Game.Quests;
using Provenance.Core.Logic.Quests;
using Provenance.Core.Logic.Text;
using Provenance.Core.Workers.Quests;
using Provenance.Modules.Relics.Data;
using Provenance.Modules.Relics.Game;
using Provenance.Modules.Relics.Logic;
using Phase = Provenance.Modules.Relics.Logic.RelicPhase;
using static Provenance.Core.Logic.Text.Loc;
using static Provenance.Modules.Relics.Game.RelicWindows;
using static Provenance.Modules.Relics.Logic.RelicExchange;

namespace Provenance.Modules.Relics.Run;

internal sealed partial class RelicRun
{
    private Phase destination;
    private uint territory;
    private uint npc;
    private ulong actor;
    private ulong approaching;
    private ushort shop;
    private RelicTrade? selected;
    private RelicHandIn handIn = new();
    private RelicClassChoice? classChoice;
    private string QuestName => catalogue.Quests[stage.Quest].Name;
    private bool AwaitingDelivery => phase == Phase.Deliver && run.Pending?.Decision == RelicDecision.Deliver;

    private string? Unexpected() => phase switch
    {
        Phase.Travel when travel.Current is Travel.State.FirmamentMenu or Travel.State.Aethernet
            => RelicWindows.Unexpected("SelectString", "SelectIconString", "TelepotTown"),
        Phase.Travel when travel.Current is Travel.State.Arriving or Travel.State.ToFirmament
            && QuestionShape.AnyFits(Questions.Prompt(), TicketQuestions.Value)
            => RelicWindows.Unexpected("SelectYesno"),
        Phase.Accept => RelicWindows.Unexpected("Talk", "SelectIconString", "SelectString", "JournalAccept"),
        Phase.LeaveQuest => RelicWindows.Unexpected("Talk", "JournalAccept"),
        Phase.Supply => RelicWindows.Unexpected("Talk", "SelectIconString", "SelectString", supplyWindow),
        Phase.SupplyReceipt when supplyWindow == "InclusionShop" =>
            RelicWindows.Unexpected(supplyWindow, "ShopExchangeItemDialog"),
        Phase.SupplyReceipt => RelicWindows.Unexpected(supplyWindow, "SelectYesno"),
        Phase.LeaveSupply => RelicWindows.Unexpected(RelicGuard.ExitWindows(supplyWindow)),
        Phase.Swap => RelicWindows.Unexpected("Talk", "SelectIconString", "SelectString", RelicShop.Window),
        Phase.SwapReceipt => RelicWindows.Unexpected(RelicShop.Window, RelicShop.Dialog, "SelectYesno"),
        Phase.LeaveSwap => RelicWindows.Unexpected(RelicGuard.ExitWindows(RelicShop.Window)),
        Phase.BaseShop when run.BaseConsent?.Gil == true => RelicWindows.Unexpected("Talk", "SelectIconString", "SelectString", "Shop"),
        Phase.BaseReceipt when gilShop != 0 => RelicWindows.Unexpected("Shop", "SelectYesno"),
        Phase.LeaveBaseShop when gilShop != 0 => RelicWindows.Unexpected(RelicGuard.ExitWindows("Shop")),
        Phase.BaseShop => RelicWindows.Unexpected("Talk", "SelectIconString", "SelectString", "ShopExchangeItem", "ShopExchangeCurrency"),
        Phase.BaseReceipt when baseTicket != null => RelicWindows.Unexpected(ExchangeWindow.Name(baseTicket.Row.Shop),
            baseTicket.Row.Shop == Core.Logic.Run.ExchangeShop.Item ? "ShopExchangeItemDialog" : "ShopExchangeCurrencyDialog"),
        Phase.LeaveBaseShop when baseTicket != null => RelicWindows.Unexpected(RelicGuard.ExitWindows(ExchangeWindow.Name(baseTicket.Row.Shop))),
        Phase.Shop => RelicWindows.Unexpected("Talk", "SelectIconString", "SelectString", Shop),
        Phase.Row or Phase.Trade or Phase.Payment => RelicWindows.Unexpected(Shop),
        Phase.CloseShop => RelicWindows.Unexpected(RelicGuard.ExitWindows(Shop)),
        Phase.Deliver when AwaitingDelivery => RelicWindows.Unexpected("Talk", "Request", "JournalResult", "SelectYesno"),
        Phase.Deliver => RelicWindows.Unexpected("Talk", "SelectIconString", "SelectString", "Request", "ContextIconMenu"),
        Phase.Verify => RelicWindows.Unexpected("Talk", "Request", "JournalResult"),
        _ => RelicWindows.Unexpected(),
    };

    private void Go(Phase target)
    {
        if (stage.ExchangeProblem is { } why) { Stop(why); return; }
        destination = target;
        actor = 0;
        approaching = 0;
        shop = 0;
        selected = null;
        handIn = new();
        classChoice = null;
        Vector3 position;
        float? elevation = null;
        string name;
        if (target is Phase.Shop or Phase.BaseShop or Phase.Swap or Phase.Supply)
        {
            baseTicket = null;
            section = 0;
            gilShop = 0;
            npc = target == Phase.Supply ? supplyNpc : target == Phase.BaseShop ? catalogue.Track.Vendor : stage.Trader;
            if (target == Phase.Supply && orderToBuy is { Seals: true })
            {
                if (!catalogue.CompanyLocations.TryGetValue(npc, out var place) || place.Territory == 0) { Stop(); return; }
                (territory, position) = place;
                elevation = position.Y;
            }
            else
            {
                if (!VendorIndex.LoadPositions().TryGetValue(npc, out var where)) { Stop(); return; }
                territory = where.Territory;
                position = new(where.Position.X, 0, where.Position.Y);
                elevation = where.Height;
            }
            name = catalogue.Vendors[npc];
        }
        else
        {
            var quest = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Quest>().GetRow(stage.Quest);
            if (quest.IssuerLocation.ValueNullable is not { } at || quest.IssuerStart.RowId != stage.Npc || at.Territory.RowId == 0)
            { Stop(); return; }
            territory = at.Territory.RowId;
            npc = stage.Npc;
            position = new(at.X, at.Y, at.Z);
            name = catalogue.Quests[stage.Quest].Giver;
            if (target == Phase.Accept) classChoice = ClassChoice(stage.Quest);
        }
        Enter(Phase.Travel, L($"Travelling to {name}"), 360000);
        // Menus at an aetheryte only on the way to the Firmament or to a zone without its own aetheryte.
        travel.GoTo(name, territory, new Vector2(position.X, position.Z), StepRules.TalkWithin,
            () => QuestTravel.GiverNpc(territory, npc)?.Position,
            height: target is Phase.Accept or Phase.Deliver ? position.Y : elevation,
            useAethernet: RelicGuard.UseAethernet(territory == Travel.Firmament, Teleporter.NearestTo(territory, null) != null));
    }

    private void TickTravel()
    {
        if (GameState.CurrentJob != run.Job) { Stop(); return; }
        travel.Tick();
        Status = travel.Status;
        if (!travel.Done) return;
        // A quest giver's height is the game's own; a vendor's can come from our table, which a patch can make wrong.
        if (destination is not (Phase.Accept or Phase.Deliver) && travel.AgainWithoutHeight())
        { Enter(Phase.Travel, L($"Travelling to {catalogue.Vendors[npc]}"), 360000); return; }
        if (travel.Current != Travel.State.Arrived) { Stop(travel.Failure); return; }
        Enter(destination, destination switch
        {
            Phase.Accept => L($"Accepting \"{QuestName}\"…"),
            Phase.Supply => L($"Buying {ItemName(orderToBuy!.Offer.Item)} from {catalogue.Vendors[npc]}…"),
            Phase.BaseShop => L($"Buying the starting tool from {catalogue.Vendors[npc]}…"),
            Phase.Swap => L($"Exchanging items with {catalogue.Vendors[npc]}…"),
            Phase.Shop => L($"Exchanging collectables with {catalogue.Vendors[npc]}…"),
            _ => L($"Delivering the tool and components to {catalogue.Quests[stage.Quest].Giver}…"),
        }, visit: true);
    }

    private bool Contact()
    {
        if (actor != 0)
        {
            if (WithActor(actor)) return true;
            Refuse("Talk");
            return false;
        }
        if (RelicWindows.Unexpected() is { } open) { Refuse(open); return false; }
        var target = QuestTravel.GiverNpc(territory, npc);
        if (target == null || GameState.Occupied) return false;
        if (QuestTravel.ActionAtGiver(target) == GiverAction.Dismount)
        {
            if (Allow("dismount") && QuestSteps.GetOff()) Fired("dismount");
            return false;
        }
        if (!Allow("contact", 2)) return false;
        // A guarded interaction can start a corrective walk before a click is sent.
        approaching = target.GameObjectId;
        if (Interact.TryStart(target) is not { } taken) return false;
        Fired("contact");
        if (taken)
        {
            actor = approaching;
            Interact.StopApproach(approaching);
            approaching = 0;
        }
        return false;
    }

    private void Talk()
    {
        if (!WithActor(actor)) { Refuse("Talk"); return; }
        guard.Step(RelicStep.Talk, Environment.TickCount64);
        if (Allow("talk") && Interact.SkipTalk()) Fired("talk");
    }

    private void Menu(string label, bool accepting = false)
    {
        if (QuestSteps.Menu() is not { } menu) return;
        var index = MenuEntry(menu.Entries, label);
        if (index >= 0 && run.Pending == null)
        {
            guard.Step(RelicStep.Menu, Environment.TickCount64);
            if (!Allow("menu")) return;
            menu.Select(index);
            Fired("menu");
            return;
        }
        var pick = accepting ? classChoice?.Find(menu.Prompt, menu.Entries, JobNames.Of(run.Job)) ?? -1 : -1;
        if (pick < 0 || GameState.CurrentJob != run.Job || QuestSteps.Accepted(stage.Quest))
        {
            Refuse(Interact.IsOpen("SelectString") ? "SelectString" : "SelectIconString");
            return;
        }
        guard.Step(RelicStep.ClassChoice, Environment.TickCount64);
        if (!Allow("classChoice")) return;
        Record(run.Pending ?? RelicPending.Accept(stage), "classChoice");
        menu.Select(pick);
        Fired("classChoice");
    }

    private void Accept()
    {
        if (!Contact()) return;
        if (Interact.IsOpen("SelectString") || Interact.IsOpen("SelectIconString")) { Menu(QuestName, accepting: true); return; }
        if (Interact.IsOpen("JournalAccept"))
        {
            guard.Step(RelicStep.Confirm, Environment.TickCount64);
            if (!QuestSteps.AcceptEnabled()) return;
            if (!Named(QuestSteps.OfferTitle(), QuestName) || QuestSteps.Accepted(stage.Quest))
            { Refuse("JournalAccept"); return; }
            if (!Allow("accept")) return;
            if (run.Press(run.Pending ?? RelicPending.Accept(stage), "accept", core.Config.Save, QuestSteps.Accept)) Fired("accept");
            else Stop();
            return;
        }
        if (Interact.IsOpen("Talk")) Talk();
    }

    private bool ResumeShop()
    {
        var current = ShopActor();
        if (current == 0 || Services.Objects.SearchById(current) is not { ObjectKind: Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventNpc } vendor
            || !run.CanResumeShop(GameState.CurrentJob, vendor.BaseId) || vendor.BaseId != stage.Trader
            || RelicWindows.Unexpected(Shop) != null) return false;
        actor = current;
        shop = Interact.VisibleWindow(Shop);
        section = RelicCatalogue.TradeGoods;
        selected = null;
        return shop != 0;
    }

    private void Exchange(RelicTrade? trade, RelicStock stock)
    {
        if (phase == Phase.CloseShop) { LeaveCounter(); return; }
        if (!Contact()) return;
        if (!Interact.IsOpen(Shop))
        {
            if (shop != 0) { Refuse(Shop); return; }
            if (Interact.IsOpen("Talk")) Talk();
            else if (trade != null) InSection(trade.Source.Shop, catalogue.Menus[trade.Source.Shop]);
            return;
        }
        if (trade != null && section != trade.Source.Shop) { Refuse(Shop); return; }
        if (shop == 0) shop = Interact.VisibleWindow(Shop);
        if (shop == 0 || shop != Interact.VisibleWindow(Shop)) { Refuse(Shop); return; }
        if (trade == null)
        {
            if (!Allow("close")) return;
            Interact.Close(Shop);
            Fired("close");
            Enter(Phase.CloseShop, L("Leaving the exchange…"));
            return;
        }
        if (phase == Phase.Shop)
        {
            if (Allow("tab") && SelectTab(shop, trade.Source.Tab))
            {
                selected = trade;
                Fired("tab");
                Enter(Phase.Row, L("Checking the collectable in the exchange…"));
            }
            return;
        }
        if (trade != selected) { Refuse(Shop); return; }
        if (phase == Phase.Row)
        {
            if (Allow("row") && SelectRow(shop, trade.Source.Item))
            {
                Fired("row");
                Enter(Phase.Trade, L("Checking the collectable in the exchange…"));
            }
            return;
        }
        if (!Allow("trade") || Trade(shop, trade, guard.CanPress("copy", Environment.TickCount64),
            () => Record(RelicPending.Conversion(stock, trade.Source.Item, trade.Component), "trade")) is not { } offer) return;
        if (offer.Low is { } unpaid) { AskQuality(unpaid); return; }
        if (offer.StopReason is { } reason) { Stop(reason); return; }
        if (!offer.CanTrade) { Fired("copy"); return; }
        Fired("trade");
        Enter(Phase.Payment, L("Checking the collectable and the components received…"), 10000);
    }

    private void Deliver(RelicStock stock)
    {
        if (!stock.CanDeliver(run.Job, stage, spare)) { Stop(); return; }
        if (!Contact()) return;
        if (!Interact.IsOpen("Request"))
        {
            if (Interact.IsOpen("ContextIconMenu")) { Refuse("ContextIconMenu"); return; }
            if (Interact.IsOpen("Talk")) Talk();
            else Menu(QuestName);
            return;
        }
        guard.Step(RelicStep.Request, Environment.TickCount64);
        var action = handIn.Action;
        if (!Allow(action)) return;
        switch (handIn.Fill(stage, stock))
        {
            case OfferStep.Refuse: Refuse("Request"); break;
            case OfferStep.Opened:
            case OfferStep.Picked: Fired(action); break;
            case OfferStep.Ready:
                if (run.GearsetHands == null) run.CaptureGearsets(stock);
                if (!run.Unchanged(stock)) { Stop(L("The gearset changed. Check it before continuing.")); return; }
                if (!run.Press(RelicPending.Delivery(stage, stock), "handOver", core.Config.Save, ItemRequest.HandOver))
                { Stop(); return; }
                Fired("handOver");
                // Both Yes/No prompts belong to this delivery. Keep its deadline and press history.
                guard.Step(RelicStep.Confirm, Environment.TickCount64);
                Status = L("Checking the old and new tools…");
                break;
        }
    }

    private static readonly Lazy<QuestionShape?> GearsetQuestion = new(() => Questions.FixedAddon(17862));

    private static readonly Lazy<IReadOnlyList<QuestionShape>> TicketQuestions = new(() => Questions.Addon(Teleporter.TicketRow));

    private unsafe void Verify(RelicStock stock, uint? accepted)
    {
        if (Interact.IsOpen("SelectYesno"))
        {
            guard.Step(RelicStep.Confirm, Environment.TickCount64);
            var window = (AddonSelectYesno*)Interact.Ready("SelectYesno");
            if (window == null || window->Id == 0) return;
            var id = window->Id;
            var prompt = Questions.Prompt(id);
            // The answered window can linger a frame with its text gone; wait for it to close (the step deadline still runs).
            if (prompt == null && AwaitingDelivery && run.Pending!.AnsweredWindow == id) return;
            var exchange = GearsetQuestion.Value;
            var gearset = exchange?.Fits(prompt) == true;
            var question = gearset ? exchange : RelicChecks.Match(stage, prompt);
            if (question == null || !AwaitingDelivery)
            {
                var shown = RelicChecks.LooksLikeExchange(prompt) ? "exchange" : $"other ({prompt?.Length ?? 0} chars)";
                DebugLog.Write(Name, $"Yes/No left alone: quest {stage.Quest}, tool {stage.Tool}, awaiting {AwaitingDelivery}, prompt {shown}");
                Refuse("SelectYesno");
                return;
            }
            var button = gearset ? RelicPending.GearsetYes : "yes";
            var pending = run.Pending!;
            if (pending.WaitingForClose(id, button)) return;
            if (!WithActor(actor) || accepted != run.Job || !run.CanAnswerDelivery(phase, stage, stock, spare, Scene.Busy, gearset)
                || !handIn.StillStaged(stage, stock))
            { Refuse("SelectYesno"); return; }
            if (!Interact.ButtonReady(window->YesButton) || !Allow(button)) return;
            // Repeat the exact, fully bound check inside Answer in case the prompt changed during the save.
            if (!run.Press(pending, button, core.Config.Save, () => !Scene.Busy && Interact.VisibleWindow("SelectYesno") == id
                && Questions.Answer([question]) == QuestionAnswer.Answered)) { Refuse("SelectYesno"); return; }
            pending.AnsweredWindow = id;
            Fired(button);
            return;
        }
        if (Interact.IsOpen("Request")) return;
        if (Interact.IsOpen("JournalResult"))
        {
            if (guard.ResultComplete) return;
            guard.Step(RelicStep.Result, Environment.TickCount64);
            if (!WithActor(actor) || accepted != run.Job || !OwnReward(stage.Quest) || !run.Unchanged(stock))
            { Refuse("JournalResult"); return; }
            if (!QuestSteps.CanComplete() || !Allow("complete")) return;
            if (!run.Press(run.Pending!, "complete", core.Config.Save, QuestSteps.PressComplete)) { Stop(); return; }
            guard.Completed(Environment.TickCount64);
            phase = Phase.Verify;
            return;
        }
        if (Interact.IsOpen("Talk")) { Talk(); return; }
        guard.Step(RelicStep.ItemArrival, Environment.TickCount64);
        if (Confirm(stock, accepted)) BeginGearset();
    }
}
