using System;
using System.Collections.Generic;
using Dalamud.Game.ClientState.Conditions;
using Provenance.Core.Logic.Run;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Game.Quests;
using Provenance.Core.Logic.Inventory;
using Provenance.Core.Logic.Planning;
using Provenance.Modules.Relics.Game;
using Provenance.Modules.Relics.Logic;
using Phase = Provenance.Modules.Relics.Logic.RelicPhase;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Relics.Run;

internal sealed partial class RelicRun
{
    private RelicProduction? production;
    private long? settleBy;

    // Checks an order whose Yes was never sent. A restart can only decline a matching prompt.
    public void CheckVendor(RelicVendorAction action = RelicVendorAction.Check)
    {
        if (Active || Character == 0 || Who != Character || State is not { PendingVendor: { } order } state
            || core.Activities.AnyActive || QuestSteps.Loading || Scene.Busy || !Stock.BagsReady()) return;
        var held = GameState.ReceivedCount(order.Item);
        var limited = RelicRunState.VendorProblem(state.GilSpent, Settings.MaxGilPerRun, core.Config.Security.MaxGilPerRun);
        var closed = !GameState.Occupied && RelicWindows.Unexpected() == null;
        var gil = Stock.CurrencyReady() ? GameState.BagCount(1) : (int?)null;
        var received = closed && order.Received(held, gil);
        var declined = action == RelicVendorAction.Cancelled
            ? closed && gil is int balance && order.CanRefund(held, balance)
            : (action == RelicVendorAction.Decline || limited != null) && RelicWindows.Unexpected("Shop", "SelectYesno") == null
                && RelicProduction.DeclinePending(order);
        if ((received || declined) && state.SettleVendor(refunded: declined))
        {
            ResolvePurchase(order);
            Status = state.Stopped = declined ? L("Purchase cancelled.") : L("Purchase confirmed.");
            core.Config.Save();
        }
        else Status = limited ?? state.ForgetBlocker;
    }

    private RelicStatus CheckProduction(RelicStatus status, long spent) => CheckProduction(status, spent, null);

    private RelicStatus CheckProduction(RelicStatus status, long spent, IReadOnlyDictionary<uint, int>? used)
    {
        if (status.Plan is not { Production.Count: > 0 } plan) return status;
        var stage = status.Next!.Stage;
        var problems = new List<string>();
        if (status.GilBait is { } bait && !core.Config.Fishing.BuyBait)
            problems.Add(L($"You need at least {bait.Short} more × {ItemName(bait.Item)}. Allow extra bait for missed catches."));
        var trips = new List<DiademRequest>();
        bool SuppliedSeparately(PlanLine line)
        {
            if (status.Work?.Buying(line.ItemId) == true) return true;
            if (Selected is not { } data || RelicSupply.Need(stage, line, data.Inspected) is not { } request)
                return false;
            trips.Add(request);
            if (RelicSupply.Preflight(core.DiademSupply, request, ItemName(request.ItemId)) is { } reason)
                problems.Add(reason);
            return true;
        }
        if (RelicProduction.Preview(core, plan, used, SuppliedSeparately, stage.Series == RelicSeries.Skysteel)
            is not { } preview || preview.Plan.Lines.Count == 0)
            return status with { ProductionProblems = [L("Couldn’t read your bags for this stage.")] };
        var current = State is { BetweenStages: false, Delivered: false } saved && saved.Previous == status.Next?.Stage.Previous
            ? saved : null;
        problems.AddRange(preview.Problems);
        return status.WithProduction(preview.Plan, problems,
            core.Config.Relics.MaxGilPerRun, core.Config.Security.MaxGilPerRun, spent, current?.VendorQuotes, current?.ApprovedOrders)
            with { ProductionTrips = trips };
    }

    private RelicSupply? supply;
    public IReadOnlyList<DiademRequest> DiademPlan => supply?.Plan ?? [];

    private void BeginTrip(DiademRequest request, RelicStock stock, Plan preview, IReadOnlyList<DiademRequest> materials)
    {
        if (!CanProduce || !run.MayTrip(request))
        {
            Stop(L("Check the items from the Diadem in your bags before continuing."));
            return;
        }
        run.HoldMaterials(preview);
        if (!Reserve(RelicPlan.From(run.Job, stage, stock, run, produce: true)))
        {
            Stop(L("The components couldn’t be reserved. Check your bags."));
            return;
        }
        var trip = run.NextTrip(request);
        if (!run.BeginSupply(request)) { Stop(); return; }
        core.Config.Save();
        supply = new RelicSupply(core.DiademSupply, this, trip, Environment.TickCount64, materials);
        Enter(Phase.Diadem, supply.Status, RelicGuard.ProductionLimit);
    }

    private RelicSupply.Traveller TripCharacter(RelicSupply trip, long now, ulong who)
    {
        var player = Services.Objects.LocalPlayer;
        return trip.CheckCharacter(now, Character, who, new(
            LoggedIn: Services.ClientState.IsLoggedIn, LoggingOut: Services.Condition[ConditionFlag.LoggingOut],
            Alive: player == null ? null : !player.IsDead, ChangingArea: QuestSteps.Loading,
            Territory: Services.ClientState.TerritoryType, Job: GameState.CurrentJob, BagsReady: Stock.BagsReady()));
    }

    private void TickTrip(long now)
    {
        var trip = supply!;
        var traveller = TripCharacter(trip, now, Who);
        if (traveller == RelicSupply.Traveller.Changed) { Stop(now: true); return; }
        if (traveller == RelicSupply.Traveller.Fallen)
        { Stop(L("Your character can no longer continue this expedition."), problem: true, now: true); return; }
        if (traveller == RelicSupply.Traveller.TimedOut)
        { Stop(L("The area did not finish loading."), problem: true, now: true); return; }
        if (!CanProduce)
        {
            Stop(L("Making items for relic tools is switched off."));
            return;
        }
        trip.Tick(now, traveller == RelicSupply.Traveller.Waiting || Scene.Busy);
        Status = trip.Status;
        if (trip.Order.Result == DiademResult.Working) return;
        supply = null;
        ReleaseMaterials();
        var reason = trip.PlayerStep(ItemName(trip.Item));
        if (reason != null || trip.Order.NeedsReview || trip.Order.SafetyStop)
        {
            Stop(reason, problem: true);
            return;
        }
        Enter(Phase.Check, L("Checking your journal, tools and bags…"), 10000);
    }

    private void BeginProduction(RelicPlan plan, RelicStock stock, Plan preview)
    {
        if (!CanProduce || run.Pending != null || run.Delivered) { Stop(); return; }
        // Leave space for bait and for the first stack of parts before the next exchange.
        var targets = stage.SplitQuotas
            ? plan.Batch(Stock.FreeSlots() - core.Config.Security.MinFreeSlots - 2)
            : plan.Production;
        if (targets.Count == 0) { Stop(L("The bags reached the free-slot limit in Security.")); return; }
        if (!run.TryPass(targets, stage.SplitQuotas))
        {
            EndClass(L("The same items are still missing after two attempts. Bring them to your bags before continuing."));
            return;
        }
        run.HoldMaterials(preview);
        if (!Reserve(RelicPlan.From(run.Job, stage, stock, run, produce: true)))
        {
            Stop(L("The components couldn’t be reserved. Check your bags."));
            return;
        }
        settleBy = null;
        production = new RelicProduction(core, run, stage);
        production.Begin(targets, stock);
        Enter(Phase.Produce, L("Making the missing items for this stage"), RelicGuard.ProductionLimit);
    }

    private void TickProduction(long now)
    {
        var pass = production!;
        if (pass.BuyTimeout(now) is { } timeout) { Stop(timeout, now: true); return; }
        if (guard.Expired(now))
        {
            Stop(L($"Making the items for this stage took too long ({Status})."), now: true);
            return;
        }
        if (!CanProduce) pass.RequestStop(L("Making items for relic tools is switched off."));
        if (pass.Stopping) guard.FinishAction(now);
        if (QuestSteps.Loading || Services.Objects.LocalPlayer == null || Scene.Busy || GameState.CurrentJob == 0) return;
        if (GameState.InDuty || QuestSteps.InCombat)
        {
            Stop(L("Leave the duty or finish combat before continuing."), now: true);
            return;
        }

        // Core workers may switch class for a material. Recheck the actual tool before *every* tick on return.
        var chosen = GameState.CurrentJob == run.Job;
        var tool = !pass.Active || pass.Stopping || stage.RequiredTool == 0 ? ToolAction.Work
            : pass.Tool.Check(now, chosen, chosen && GameState.Wearing(stage.RequiredTool));
        if (tool == ToolAction.Stop)
        {
            Stop(L("The previous tool wasn’t equipped in time. Check your gear before continuing."), now: true);
            return;
        }
        if (!pass.Active || now >= nextRead || tool == ToolAction.Equip)
        {
            if (Read(catalogue, [run.Job], out var stock, run)
                is not { } snapshot || !stock.Loaded)
            {
                settleBy ??= now + 10000;
                if (now >= settleBy) Stop(L("Couldn’t read your bags for this stage."), now: true);
                return;
            }
            nextRead = now + 250;
            var status = snapshot.Classes[run.Job];
            if (status.Next?.Stage != stage || stage.Quest != 0 && snapshot.AcceptedUpgrades.GetValueOrDefault(stage.Quest) != run.Job
                || status.Plan is not { Ready: true } plan || stage.RequiredTool != 0 && stock.Unique(stage.RequiredTool) is not { Usable: true })
            {
                Stop(status.Plan?.Problem ?? L("Your class, tools or stock changed. Check the next upgrade again."), now: true);
                return;
            }
            pass.Observe(stock);
            if (!Reserve(plan)) { Stop(L("The components couldn’t be reserved. Check your bags."), now: true); return; }
            if (tool == ToolAction.Equip && !pass.Stopping)
            {
                Status = L("Equipping the previous tool…");
                if (GameState.Occupied || RelicWindows.GearsetUiOpen()) return;
                if (RelicWindows.Unexpected() is { } open) { Refuse(open); return; }
                if (GameState.Equip(stage.RequiredTool)) pass.Tool.Pressed();
                return;
            }
        }
        if (pass.Active)
        {
            settleBy = null;
            if (tool != ToolAction.Work && !pass.Stopping) return;
            pass.Tick();
            if (!pass.Active) ReleaseMaterials();
            Status = pass.Status;
            return;
        }
        if (pass.ReviewPurchases && !pass.NeedsReview)
        {
            if (GameState.Occupied || RelicWindows.Unexpected() != null)
            {
                settleBy ??= now + 5000;
                if (now >= settleBy) Stop(RelicStatus.PurchaseReminder);
                return;
            }
            EndProduction();
            // The check opens the purchase review, whatever the stages per run.
            reviewAfterPass = true;
            Enter(Phase.Check, L("Checking your journal, tools and bags…"), 10000);
            return;
        }
        if (pass.StopReason != null || pass.NeedsReview || pass.Failure != null)
        {
            if (pass.LimitReached && !pass.NeedsReview && Settings.StagesPerRun > 1 && pass.StopReason is { } reason)
            {
                EndProduction();
                EndClass(reason);
                return;
            }
            Stop(pass.StopReason ?? pass.Failure);
            return;
        }
        if (GameState.InCraftingStance || GameState.Occupied)
        {
            settleBy ??= now + 10000;
            if (now >= settleBy) Stop(L("Finish the current action before continuing."));
            return;
        }
        EndProduction();
        if (pass.Low != null) AskQuality(pass.Low);
        else Enter(Phase.Check, L("Checking your journal, tools and bags…"), 10000);
    }

    private void ReleaseMaterials()
    {
        if (run.Materials.Count == 0) return;
        // Current may already be a different character's book when the pass stops on logout.
        core.Config.Reservations.TryGetValue(Character, out var entries);
        run.ReleaseMaterials(entries == null ? null : new ItemReservations(entries));
        if (entries is { Count: 0 }) core.Config.Reservations.Remove(Character);
        core.Config.Save();
    }

    private void EndProduction()
    {
        ReleaseMaterials();
        if (production == null) return;
        var pass = production;
        production = null;
        var interrupted = pass.Active;
        pass.Cancel();
        pass.Checkpoint();
        if (Who != Character || QuestSteps.Loading) return;
        // A forced stop can fall between a result reaching the bags and the next stock check.
        if (interrupted && Read(catalogue, [run.Job], out var stock, run)
            is { } snapshot && snapshot.Classes[run.Job] is { Next.Stage: var current, Plan: { Ready: true } plan } && current == stage)
        {
            run.RecordPassCopies(stock, stage);
            Reserve(plan);
        }
        core.Config.Save();
    }
}
