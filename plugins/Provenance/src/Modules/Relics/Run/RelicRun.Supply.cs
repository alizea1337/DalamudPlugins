using System;
using System.Linq;
using ECommons;
using ECommons.Automation;
using ECommons.Automation.UIInput;
using ECommons.UIHelpers.AddonMasterImplementations;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Game.Quests;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Relics.Data;
using Provenance.Modules.Relics.Game;
using Provenance.Modules.Relics.Logic;
using Phase = Provenance.Modules.Relics.Logic.RelicPhase;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Relics.Run;

internal sealed partial class RelicRun
{
    private RelicSupplyOrder? orderToBuy;
    private uint supplyNpc;
    private string supplyWindow = "";
    private int sealRow;
    private ExchangePurchase? ticket;

    private void StartSupply(RelicSupplyOrder order)
    {
        orderToBuy = order;
        ticket = null;
        sealRow = -1;
        supplyNpc = order.Offer.Gil ? LegacyRows.Salvager
            : order.Seals ? RelicCatalogue.Quartermasters[order.Offer.Company - 1] : RelicCatalogue.LegacyScripVendor;
        supplyWindow = order.Offer.Gil ? "Shop" : order.Seals ? RelicCompanyShop.Window : "InclusionShop";
        Go(Phase.Supply);
    }

    private void NavigateSupply(string key, Action press)
    {
        if (!OwnShop() || !guard.CanPress(key, Environment.TickCount64)) return;
        press();
        Fired(key);
    }

    private bool SupplyMenu(RelicPurchase sale)
    {
        if (QuestSteps.Menu() is not { } menu) return !sale.Gil || section == sale.Shop;
        if (sale.Company != 0) { Refuse("SelectString"); return false; }
        var id = sale.Gil ? section == 0 ? LegacyRows.RecoveryTopic : sale.Shop : LegacyCounter.Inclusion;
        if (section == id) return false;
        var index = RelicExchange.MenuEntry(menu.Entries, catalogue.Menus[id]);
        if (index < 0) { Refuse("SelectString"); return false; }
        NavigateSupply("menu" + id, () => { menu.Select(index); section = id; });
        return false;
    }

    private void BuySupply(RelicStatus status, RelicStock stock)
    {
        if (status.BuyNow is not { } order || order != orderToBuy || status.Work?.Funds(order.Offer.Currency) is not int funds)
        { Stop(RelicStatus.PurchaseReminder); return; }
        if (actor != 0 && RelicWindows.CurrentActor() == 0 || !Contact()) return;
        if (Interact.IsOpen("Talk")) { Talk(); return; }
        var sale = order.Offer;
        if (!SupplyMenu(sale) || !OwnShop()) return;
        var parent = Interact.VisibleWindow(supplyWindow);
        if (parent == 0) return;
        if (shop != 0 && shop != parent) { Refuse(supplyWindow); return; }
        shop = parent;
        var name = ItemName(sale.Item);
        Func<bool> submit;
        if (sale.Gil)
        {
            var row = RelicShop.Prototype(sale, shop);
            if (row == BaseRow.Changed) { Refuse(supplyWindow); return; }
            if (row != BaseRow.Ready) return;
            submit = () => Settings.AllowBuyBack && RelicShop.Prototype(sale, shop, submit: true) == BaseRow.Ready;
        }
        else if (order.Seals)
        {
            sealRow = RelicCompanyShop.Find(shop, sale, name, NavigateSupply);
            if (sealRow < 0) return;
            submit = () => RelicCompanyShop.Submit(shop, sale, name, sealRow);
        }
        else
        {
            if (!ScripRow(sale, navigate: true)) return;
            submit = () => SubmitScrip(order, stock.BagCount(sale.Item));
        }
        if (!Allow("supplyOrder") || !run.OrderSupply(status, stock, GameState.CurrentJob, funds, core.Config.Save,
            () => OwnShop() && submit())) { Refuse(supplyWindow); return; }
        Fired("supplyOrder");
        Enter(Phase.SupplyReceipt, L($"Checking the purchase of {name}…"), 10000);
    }

    private unsafe bool ScripRow(RelicPurchase sale, bool navigate)
    {
        var window = Interact.Ready("InclusionShop");
        if (window == null || window->Id != shop || ExchangeWindow.InclusionView(window) is not { Ready: true } view
            || !LegacyCounter.ValidPages(view)) return false;
        var category = view.Categories.ToList().IndexOf(LegacyCounter.ScripCategory);
        if (view.SelectedCategory != category)
        {
            if (navigate) NavigateSupply("category", () => Callback.Fire(window, true, 12, (uint)category));
            return false;
        }
        var tab = view.Tabs.ToList().IndexOf(sale.Category) + 1;
        if (tab == 0) return false;
        if (view.SelectedTab != tab)
        {
            if (navigate) NavigateSupply("tab", () => Callback.Fire(window, true, 13, (uint)tab));
            return false;
        }
        return LegacyCounter.Matches(sale, view, ExchangeWindow.InclusionRows(window));
    }

    private unsafe bool SubmitScrip(RelicSupplyOrder order, int held)
    {
        var sale = order.Offer;
        if (!ScripRow(sale, navigate: false)) return false;
        var window = Interact.Ready("InclusionShop");
        if (window == null || window->Id != shop || Scene.Busy) return false;
        ticket = new(new(ExchangeShop.Inclusion, shop, sale.Row, sale.Item, 1, sale.Currency, (uint)sale.Cost),
            order.Count, held, DateTime.UtcNow);
        Callback.Fire(window, true, 14, (uint)sale.Row, (uint)order.Count);
        return true;
    }

    private void SupplyReceipt(RelicSnapshot snapshot, RelicStock stock, bool final = false)
    {
        var pending = run.Pending!;
        var amount = snapshot.Reading?.Currencies.TryGetValue(pending.Outgoing, out var seen) == true ? seen : (int?)null;
        var disputed = run.PurchaseDisputed;
        if (run.ReceiveSupply(stock, amount))
        {
            core.Config.Save();
            if (!ReserveItems(run)) { Stop(L("The components couldn’t be reserved. Check your bags.")); return; }
            if (resume)
            {
                resume = false;
                if (run.Delivered) BeginGearset();
                else Enter(Phase.Check, L("Checking your journal, tools and bags…"), 10000);
            }
            else Enter(Phase.LeaveSupply, L("Leaving the exchange…"));
            return;
        }
        if (!disputed && run.PurchaseDisputed) core.Config.Save();
        if (resume || final)
        {
            Stop(L("The item count and currency balance didn’t confirm the purchase. Check your bags. Provenance won’t repeat it."));
            return;
        }
        if (pending.Button != "order") return;
        var yes = Interact.IsOpen("SelectYesno");
        var dialog = Interact.IsOpen(RelicShop.Dialog);
        if (!yes && !dialog) { ticket?.DialogClosed(); return; }
        var status = snapshot.Classes[run.Job];
        if (!OwnShop() || amount == null || !run.CanConfirmSupply(status, stock, GameState.CurrentJob, amount.Value)
            || pending.Supply != orderToBuy || Interact.VisibleWindow(supplyWindow) != shop)
        { Stop(status.BaseProblem ?? RelicStatus.PurchaseReminder); return; }
        if (dialog) ConfirmScrip(pending);
        else ConfirmSupplyPrompt(pending);
    }

    private unsafe void ConfirmScrip(RelicPending pending)
    {
        if (ticket == null || core.Plans.Catalog is not { } catalog) { Refuse(RelicShop.Dialog); return; }
        var sale = pending.Supply!.Offer;
        var offer = new ExchangeOffer(sale.Item, npc, catalogue.Vendors[npc], territory, default, sale.Currency,
            catalog.ItemNamePlural(sale.Currency), sale.Cost, sale.Shop, LegacyCounter.Inclusion, 0, sale.Category, [])
            { CategoryId = LegacyCounter.ScripCategory, ExactMenu = true };
        bool Confirm(bool press)
        {
            var dialog = Interact.Ready(RelicShop.Dialog);
            if (!OwnShop() || dialog == null || !ScripRow(sale, false)
                || ExchangeWindow.Mismatch(ticket, dialog, false, offer, catalog) != null) return false;
            var button = new AddonMaster.ShopExchangeItemDialog(dialog).ExchangeButton;
            if (!Interact.ButtonReady(button)) return false;
            if (!press) return true;
            if (!ticket.TryConfirm(DateTime.UtcNow, Scene.Busy, true)) return false;
            button->ClickAddonButton(dialog);
            return true;
        }
        if (!Confirm(false)) return;
        if (!run.Press(pending, "confirm", core.Config.Save, () => Confirm(true))) { Refuse(RelicShop.Dialog); return; }
        Fired("supplyConfirm");
    }

    private unsafe void ConfirmSupplyPrompt(RelicPending pending)
    {
        var sale = pending.Supply!.Offer;
        var question = Interact.Ready("SelectYesno");
        if (question == null) return;
        var id = question->Id;
        var known = sale.Gil ? RelicProduction.Bind(sale.Item, 1, (uint)sale.Cost)
            : new RelicOrder(sale.Item, 1, (uint)sale.Cost).Confirmation(Questions.Addon(3290),
                (item, count, cost) => GenericHelpers.GetText(Services.SeStrings.EvaluateFromAddon(3290,
                    [item, count, cost], Services.Data.Language)));
        bool Matches()
        {
            var current = Interact.Ready("SelectYesno");
            return OwnShop() && current != null && current->Id == id && (current->ParentId == shop || current->BlockedParentId == shop)
                && known?.Fits(Questions.Prompt(id)) == true && (sale.Gil
                    ? Settings.AllowBuyBack && section == sale.Shop && RelicShop.Prototype(sale, shop) == BaseRow.Ready
                    : sealRow >= 0 && RelicCompanyShop.Find(shop, sale, ItemName(sale.Item)) == sealRow);
        }
        if (known == null || !Matches() || !run.Press(pending, "confirm", core.Config.Save, () =>
            Matches() && Questions.Answer([known]) == QuestionAnswer.Answered)) { Refuse("SelectYesno"); return; }
        Fired("supplyConfirm");
    }
}
