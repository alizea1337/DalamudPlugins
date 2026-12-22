using System;
using System.Linq;
using Provenance.Core.Game;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Relics.Game;
using Provenance.Modules.Relics.Logic;
using Phase = Provenance.Modules.Relics.Logic.RelicPhase;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Relics.Run;

internal sealed partial class RelicRun
{
    private ExchangeRow swapRow;
    private ushort swapDialog;
    private RelicSwap? swap;

    private void Swap(RelicPlan plan, RelicStock stock)
    {
        if (actor != 0 && RelicWindows.CurrentActor() == 0) return;
        if (!Contact()) return;
        if (Interact.IsOpen("Talk")) { Talk(); return; }
        RelicPending pending;
        if (stage.Shop != 0 && stock.CanDeliver(run.Job, stage, spare))
        {
            swap = RelicSwap.Upgrade(stage);
            pending = RelicPending.Delivery(stage, stock);
        }
        else if (plan.Barter is { } barter && plan.Trade == null)
        {
            swap = RelicSwap.Components(barter);
            pending = RelicPending.Barter(stock, barter);
        }
        else { Stop(); return; }
        if (!InSection(swap.Shop, catalogue.Menus[swap.Shop])) return;
        if (!Interact.IsOpen(RelicShop.Window)) return;
        if (shop == 0) shop = Interact.VisibleWindow(RelicShop.Window);
        if (shop == 0 || shop != Interact.VisibleWindow(RelicShop.Window)) { Refuse(RelicShop.Window); return; }
        if (core.Plans.Catalog is not { } catalog || RelicShop.Find(swap, catalog, shop) is not { } row) return;
        if (!run.Unchanged(stock) || !Allow("orderSwap")) { Stop(); return; }
        swapRow = row;
        swapDialog = 0;
        if (!run.Press(pending, "order", core.Config.Save, () => OwnShop() && RelicShop.Submit(swap, catalog, row)))
        { Refuse(RelicShop.Window); return; }
        Fired("orderSwap");
        Enter(Phase.SwapReceipt, L("Checking the items exchanged…"), 10000);
    }

    private bool StillOffered(RelicStatus status, RelicStock stock, RelicPending pending)
    {
        if (swap == null || section != swap.Shop || !OwnShop() || status.Next?.Stage != stage
            || !run.Approves(status) || !run.Unchanged(stock) || status.Plan is not { Production.Count: 0 } plan
            || plan.Trade != null || pending.Incoming != swap.Item || stock.BagCount(pending.Incoming) != pending.BeforeIncoming)
            return false;
        if (pending.Decision == RelicDecision.Deliver)
            return stage.Shop == swap.Shop && stock.CanDeliver(run.Job, stage, spare)
                && stage.Components.All(c => stock.PaymentCount(c) == pending.Components[c.Item]);
        return pending.Decision == RelicDecision.Barter && plan.Barter is { } batch
            && batch.Cost.Shop == swap.Shop && batch.Cost.Row == swap.Row && batch.Count == pending.Quantity
            && (batch.Cost.Extra is not { } extra || stock.BagCount(extra.Item) == pending.Components[extra.Item])
            && batch.Cost.Item == pending.Outgoing && stock.BagCount(pending.Outgoing) == pending.Before;
    }

    private void SwapReceipt(RelicStatus status, RelicStock stock, uint? accepted)
    {
        var pending = run.Pending!;
        if (Interact.IsOpen("SelectYesno"))
        {
            var id = Interact.VisibleWindow("SelectYesno");
            if (id == 0 || pending.WaitingForClose(id, RelicPending.GearsetYes) || Questions.YesHeld()) return;
            if (pending.Button != "confirm" || !StillOffered(status, stock, pending)
                || !run.CanAnswerDelivery(phase, stage, stock, spare, Scene.Busy, gearset: true)
                || GearsetQuestion.Value is not { } known || !known.Fits(Questions.Prompt(id))
                || core.Plans.Catalog is not { } catalog
                || !Allow(RelicPending.GearsetYes)
                || !run.Press(pending, RelicPending.GearsetYes, core.Config.Save, () => OwnShop()
                    && RelicShop.OwnsWarning(swap!, catalog, swapRow, swapDialog, id)
                    && Questions.Answer([known]) == QuestionAnswer.Answered))
            { Refuse("SelectYesno"); return; }
            pending.AnsweredWindow = id;
            Fired(RelicPending.GearsetYes);
            return;
        }
        if (Interact.IsOpen(RelicShop.Dialog))
        {
            if (pending.Button != "order") return;
            var id = Interact.VisibleWindow(RelicShop.Dialog);
            if (id == 0 || RelicWindows.CurrentActor() == 0) return;
            if (!StillOffered(status, stock, pending) || stage.Quest != 0 && accepted != run.Job
                || core.Plans.Catalog is not { } catalog) { Refuse(RelicShop.Dialog); return; }
            if (!Allow("confirmSwap") || !RelicShop.Confirm(swap!, catalog, swapRow, id, press: false)) return;
            if (run.Press(pending, "confirm", core.Config.Save, () =>
                OwnShop() && RelicShop.Confirm(swap!, catalog, swapRow, id, press: true)))
            {
                swapDialog = id;
                Fired("confirmSwap");
            }
            return;
        }
        if (Confirm(stock, accepted)) Enter(Phase.LeaveSwap, L("Leaving the exchange…"));
    }
}
