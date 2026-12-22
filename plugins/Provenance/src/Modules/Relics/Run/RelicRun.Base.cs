using System;
using System.Linq;
using ECommons.Automation.UIInput;
using ECommons.UIHelpers.AddonMasterImplementations;
using Provenance.Core.Game;
using Provenance.Core.Game.Quests;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Relics.Game;
using Provenance.Modules.Relics.Logic;
using Phase = Provenance.Modules.Relics.Logic.RelicPhase;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Relics.Run;

internal sealed partial class RelicRun
{
    private ExchangePurchase? baseTicket;
    private ushort gilShop;
    private uint section;
    private static string PriceChanged => L("The exchange no longer matches the approved starting tool and price. Check the shop and review the purchase again.");

    private void RecheckPrice()
    {
        if (run.Pending == null) run.WithdrawApproval();
        Stop(PriceChanged);
    }

    public void CancelUnconfirmedBase()
    {
        if (Active || Character == 0 || Who != Character || State is not { } state || state.Pending == null
            || Scene.Busy || GameState.Occupied || RelicWindows.Unexpected() != null || QuestSteps.Loading
            || Selected is not { } data
            || Read(data, [state.Job], out var stock, state)?.Reading is not { } reading
            || !reading.Currencies.TryGetValue(state.Pending.Outgoing, out var balance)
            || !state.CancelUnconfirmedBase(stock, balance)) return;
        Status = state.Stopped = RelicStatus.PurchaseReminder;
        core.Config.Save();
    }

    // A direct exchange must be reached through its own unique, localised menu entry.
    private bool InSection(uint id, string label)
    {
        if (QuestSteps.Menu() is not { } menu) return section == id;
        if (section != 0 && run.Series == RelicSeries.Skysteel) return false;
        guard.Step(RelicStep.Menu, Environment.TickCount64);
        var entry = RelicExchange.MenuEntry(menu.Entries, label);
        if (entry < 0) { Refuse("SelectString"); return false; }
        if (!Allow("section", RelicGuard.SectionAttempts(run.Series)) || Scene.Busy) return false;
        menu.Select(entry);
        section = id;
        Fired("section");
        guard.Step(RelicStep.BaseList, Environment.TickCount64);
        return false;
    }

    private bool OwnShop() => Who == Character && Settings.AllowExchange && RelicWindows.WithActor(actor)
        && GameState.CurrentJob == run.Job && !Scene.Busy && !guard.Expired(Environment.TickCount64);

    private void Prototype(RelicStatus status, RelicPurchase price)
    {
        if (!InSection(price.Shop, catalogue.Menus[price.Shop])) return;
        var parent = Interact.VisibleWindow("Shop");
        if (parent == 0) return;
        var row = RelicShop.Prototype(price, parent);
        if (row == BaseRow.Changed) { RecheckPrice(); return; }
        if (row != BaseRow.Ready || !guard.CanPress("baseOrder", Environment.TickCount64)) return;
        var limits = GilLimit;
        if (!run.BuyBase(status, GameState.CurrentJob, limits.Current, core.Config.Save, () =>
            OwnShop() && RelicShop.Prototype(price, parent, submit: true) == BaseRow.Ready, why => Stop(why),
            limits.Security, limits.UnitCap)) return;
        gilShop = parent;
        Fired("baseOrder");
        Enter(Phase.BaseReceipt, L("Checking the starting tool and gil balance…"), ExchangeReceipt.TimeoutSeconds * 1000);
    }

    private void ConfirmPrototype(RelicSnapshot snapshot, RelicPending order)
    {
        if (!Interact.IsOpen("SelectYesno") || order.Button == "confirm") return;
        var id = Interact.VisibleWindow("SelectYesno");
        if (id == 0 || Questions.Prompt(id) is not { } prompt) return;
        var status = CheckProduction(snapshot.Classes[run.Job], run.GilSpent);
        var limits = GilLimit;
        if ((status.BaseProblem ?? status.ProductionProblems.FirstOrDefault()) is { } why) { Stop(why); return; }
        if (!OwnShop() || !run.CanConfirmBase(status, GameState.CurrentJob, limits.Current, limits.Security, limits.UnitCap)
            || run.BaseConsent is not { Gil: true } price || section != price.Shop
            || RelicProduction.Bind(price.Item, 1, (uint)price.Cost) is not { } question || !question.Fits(prompt)
            || RelicShop.Prototype(price, gilShop) != BaseRow.Ready)
        { Refuse("SelectYesno"); return; }
        if (Questions.YesHeld() || !Allow("baseConfirm")) return;
        if (!run.Press(order, "confirm", core.Config.Save, () => OwnShop()
            && Interact.VisibleWindow("SelectYesno") == id && RelicShop.Prototype(price, gilShop) == BaseRow.Ready
            && Questions.Answer([question]) == QuestionAnswer.Answered))
        { Refuse("SelectYesno"); return; }
        Fired("baseConfirm");
    }

    private unsafe void BuyBase(RelicStatus status)
    {
        if (actor != 0 && RelicWindows.CurrentActor() == 0) return;
        if (!Contact()) return;
        if (Interact.IsOpen("Talk")) { Talk(); return; }
        if (status.Plan?.Purchase is not { } price || price != run.BaseConsent) { Stop(RelicStatus.PurchaseReminder); return; }
        if (price.Gil) { Prototype(status, price); return; }
        if (core.Plans.Catalog is not { } catalog || catalogue.BaseExchange(run.Job, run.BaseConsent, catalog) is not { ExactMenu: true } offer)
        { Stop(L("Check the starting tool and its price at the exchange.")); return; }

        if (!InSection(price.Shop, offer.MenuLabels[0])) return;

        // Quinnana opens a direct shop. Never try other menus or sweep tabs looking for this item.
        var item = Interact.IsOpen("ShopExchangeItem");
        var currency = Interact.IsOpen("ShopExchangeCurrency");
        if (!item && !currency) return;
        if (item && currency) { Refuse("ShopExchangeItem"); return; }
        var kind = item ? ExchangeShop.Item : ExchangeShop.Currency;
        var window = Interact.Ready(ExchangeWindow.Name(kind));
        var loaded = ExchangeWindow.DirectListLoaded(kind, window, catalog, price.Row);
        var live = loaded ? ExchangeWindow.Find(kind, window, offer, catalog) : null;
        if (price.CheckRow(loaded, live) == BaseRow.Changed) { RecheckPrice(); return; }
        if (live is not { } row || !guard.CanPress("baseOrder", Environment.TickCount64)) return;
        if (!run.BuyBase(status, GameState.CurrentJob, Settings.MaxScripsPerRun, core.Config.Save, () =>
        {
            var parent = Interact.Ready(ExchangeWindow.Name(kind));
            return Who == Character && Settings.AllowExchange && RelicWindows.WithActor(actor)
                && !guard.Expired(Environment.TickCount64) && ExchangeWindow.DirectListLoaded(kind, parent, catalog, price.Row)
                && ExchangeWindow.Find(kind, parent, offer, catalog) == row && ExchangeWindow.SubmitDirect(parent, row, 1);
        }, why => Stop(why))) return;
        baseTicket = new ExchangePurchase(row, 1, 0, DateTime.UtcNow);
        Fired("baseOrder");
        Enter(Phase.BaseReceipt, L("Checking the starting tool and Purple Scrip balance…"), ExchangeReceipt.TimeoutSeconds * 1000);
    }

    private unsafe void CheckBaseReceipt(RelicSnapshot snapshot, RelicStock stock, bool final = false)
    {
        var order = run.Pending!;
        int? balance = snapshot.Reading?.Currencies.TryGetValue(order.Outgoing, out var seen) == true ? seen : null;
        var count = stock.Count(order.Incoming);
        // After reload the window has lost its identity. Only the two inventory changes can settle the order.
        if (run.ReceiveBase(stock, balance))
        {
            core.Config.Save();
            if (resume || baseTicket == null && gilShop == 0)
            {
                resume = false;
                Enter(Phase.Check, L("Checking your journal, tools and bags…"), 10000);
            }
            else Enter(Phase.LeaveBaseShop, L("Leaving the exchange…"));
            return;
        }
        if (!final && !resume && gilShop != 0)
        {
            ConfirmPrototype(snapshot, order);
            return;
        }
        if (final || resume || baseTicket == null)
        {
            Stop(run.BaseReceiptProblem(count, balance));
            return;
        }
        var ticket = baseTicket;
        var currency = ticket.Row.Shop == ExchangeShop.Currency;
        var name = currency ? "ShopExchangeCurrencyDialog" : "ShopExchangeItemDialog";
        if (!Interact.IsOpen(name)) { ticket.DialogClosed(); return; }
        if (order.Button == "confirm") return;
        var dialog = Interact.Ready(name);
        if (dialog == null || balance == null || RelicWindows.CurrentActor() == 0) return;
        var status = CheckProduction(snapshot.Classes[run.Job], run.GilSpent);
        if (count != 0 || !RelicWindows.WithActor(actor) || !run.CanConfirmBase(status, GameState.CurrentJob, Settings.MaxScripsPerRun)
            || core.Plans.Catalog is not { } catalog || catalogue.BaseExchange(run.Job, run.BaseConsent, catalog) is not { } offer)
        { Stop(status.BaseProblem ?? run.BaseReceiptProblem(count, balance)); return; }
        if (ExchangeWindow.Mismatch(ticket, dialog, currency, offer, catalog) != null)
        {
            if (!ticket.MayRecheck(DateTime.UtcNow)) Stop(PriceChanged);
            return;
        }
        var button = currency ? new AddonMaster.ShopExchangeCurrencyDialog(dialog).ExchangeButton
            : new AddonMaster.ShopExchangeItemDialog(dialog).ExchangeButton;
        if (Scene.Busy || !Interact.ButtonReady(button)) return;
        if (!run.Press(order, "confirm", core.Config.Save, () =>
        {
            var current = Interact.Ready(name);
            if (Scene.Busy || Who != Character || !Settings.AllowExchange || !RelicWindows.WithActor(actor)
                || ExchangeWindow.Mismatch(ticket, current, currency, offer, catalog) != null) return false;
            var exchange = currency ? new AddonMaster.ShopExchangeCurrencyDialog(current).ExchangeButton
                : new AddonMaster.ShopExchangeItemDialog(current).ExchangeButton;
            if (!ticket.TryConfirm(DateTime.UtcNow, Scene.Busy, Interact.ButtonReady(exchange))) return false;
            exchange->ClickAddonButton(current);
            return true;
        })) return;
        Fired("baseConfirm");
    }

    private void LeaveCounter()
    {
        var (name, parent) = phase switch
        {
            Phase.CloseShop => (RelicWindows.Shop, shop),
            Phase.LeaveSwap => (RelicShop.Window, shop),
            Phase.LeaveSupply => (supplyWindow, shop),
            _ when gilShop != 0 => ("Shop", gilShop),
            _ => (ExchangeWindow.Name(baseTicket!.Row.Shop), baseTicket.Row.Parent),
        };
        var menu = RelicGuard.ExitMenus.FirstOrDefault(Interact.IsOpen);
        var action = run.LeaveCounter(phase, Interact.IsOpen(name), Interact.IsOpen("Talk"), menu != null, GameState.Occupied);
        if (action == RelicExit.Wait) return;
        if (action == RelicExit.CloseShop)
        {
            if (!RelicWindows.WithActor(actor) || Interact.VisibleWindow(name) != parent) { Refuse(name); return; }
            if (guard.CanPress("closeBase", Environment.TickCount64)) { Interact.Close(name); Fired("closeBase"); }
            return;
        }
        if (action == RelicExit.Talk) { Talk(); return; }
        if (menu != null)
        {
            if (action != RelicExit.CloseMenu || !RelicWindows.WithActor(actor)) { Refuse(menu); return; }
            if (guard.CanPress("closeMenu", Environment.TickCount64, phase == Phase.LeaveSupply ? 2 : 1)) { Interact.Close(menu); Fired("closeMenu"); }
            return;
        }
        gilShop = 0;
        baseTicket = null;
        if (action == RelicExit.EquipSet) { BeginGearset(); return; }
        if (action == RelicExit.Stop) { Stop(CheckingPurchase); return; }
        Enter(Phase.Check, L("Checking your journal, tools and bags…"), 10000);
    }
}
