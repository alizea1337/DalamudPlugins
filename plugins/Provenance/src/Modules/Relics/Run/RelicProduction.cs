using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Planning;
using ECommons;
using System.Linq;
using Provenance.Core;
using Provenance.Core.Game;
using Provenance.Core.Logic.Production;
using Provenance.Core.Logic.Run;
using Provenance.Core.Logic.Text;
using Provenance.Core.Workers;
using Provenance.Modules.Relics.Game;
using Provenance.Modules.Relics.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Relics.Run;

/// <summary>One pass. The exchange run owns the deadline, reservations and the player's quality decision.</summary>
internal sealed class RelicProduction(CoreContext core, RelicRunState run, RelicStage stage)
{
    private readonly Preparation work = new(core, RelicExchange.Owner, Texts, RelicExchange.Owner, protectManualWork: true)
    {
        ReviewAfterPass = true,
        ExactBait = stage.Series == RelicSeries.Skysteel,
        ObserveCollectability = (id, state) =>
        {
            if (run.GatherBand(stage, id, state) is { } line) DebugLog.Write(RelicExchange.Owner, line);
        },
    };
    public RelicProductionTool Tool { get; } = new();
    public IReadOnlyDictionary<RelicQuality, int>? Low { get; private set; }
    public string? StopReason { get; private set; }
    public bool Stopping => StopReason != null;
    public bool Active => work.Active;
    public string Status => work.Status;
    public string? Failure => work.Failure;
    public bool NeedsReview => work.NeedsReview;

    public static ProductionPreview? Preview(CoreContext core, RelicPlan plan, IReadOnlyDictionary<uint, int>? used,
        Func<PlanLine, bool> suppliedSeparately, bool exactBait) =>
        Preparation.Preview(core, plan.Production, Texts(), reservationOwner: RelicExchange.Owner, alreadyUsed: used,
            suppliedSeparately: suppliedSeparately, exactBait: exactBait);

    public void Begin(IReadOnlyList<ProductionItem> targets, RelicStock stock)
    {
        run.BeginGilPass();
        run.RecordPassCopies(stock, stage);
        core.Config.Save();
        var handIn = stage.Components.ToDictionary(c => (c.Item, c.Hq), c => c.Quantity);
        work.Begin(targets, handIn, highQualityForNormal: stage.Components.Any(c => c.EitherQuality), GilLeft);
    }

    private long? GilLeft()
    {
        if (Stopping) return 0;
        Checkpoint();
        return run.GilLeft(core.Config.Relics.MaxGilPerRun, core.Config.Security.MaxGilPerRun);
    }

    public bool ReviewPurchases { get; private set; }
    public bool LimitReached { get; private set; }

    private string? PurchaseBlocker(uint item, int count, uint price)
    {
        var problem = run.BlockPurchase((long)count * price, core.Config.Relics.MaxGilPerRun, core.Config.Security.MaxGilPerRun);
        LimitReached = problem != null;
        if (problem == null && count > 0 && !run.AllowsOrder(item, count, price))
        {
            run.Quote(item, count, price);
            ReviewPurchases = true;
            problem = RelicStatus.PurchaseReminder;
        }
        if (problem == null) return null;
        StopReason = problem;
        core.Config.Save();
        return problem;
    }

    private string? Ordered(VendorPurchase order)
    {
        if (run.Ordered(order) is { } problem) return problem;
        core.Config.Save();
        return null;
    }

    private void Settled(bool refunded)
    {
        if (run.SettleVendor(refunded)) core.Config.Save();
        else RequestStop(RelicStatus.PurchaseReminder);
    }

    // Bind all three Addon 3406 arguments including noun forms in the game language.
    internal static QuestionShape? Bind(uint item, int count, uint price) => new RelicOrder(item, count, price).Confirmation(
        Questions.Addon(Shopper.QuestionRows), (id, amount, cost) =>
            GenericHelpers.GetText(Services.SeStrings.EvaluateFromAddon(3406, [id, amount, cost], Services.Data.Language)));

    public static bool DeclinePending(VendorPurchase order) => Shopper.DeclinePending(order, Bind);

    public string? BuyTimeout(long now) => work.ActiveShopper?.BuyTimeout(now);

    public void Checkpoint()
    {
        var prior = run.GilSpent;
        run.CountGil(work.CommittedGil);
        if (run.GilSpent != prior) core.Config.Save();
    }

    // A previous decision on this rating must not silently approve a new catch or craft.
    public void Observe(RelicStock stock)
    {
        Low ??= run.ObserveCopies(stock, stage, producing: Active || GameState.InCraftingStance || GameState.Occupied);
    }

    public void Tick()
    {
        var shopper = work.ActiveShopper;
        if (shopper != null)
        {
            shopper.ExactMenu = true;
            shopper.RecoveryOwner = RelicExchange.Owner;
            shopper.PurchaseBlocker ??= PurchaseBlocker;
            shopper.Ordered ??= Ordered;
            shopper.Settled ??= Settled;
            shopper.BindPurchase ??= Bind;
            if (shopper.AtVendor)
            {
                var other = !shopper.WithVendor ? RelicWindows.Unexpected()
                    : work.PurchasePending ? RelicWindows.Unexpected("Shop", "SelectYesno")
                    : RelicWindows.Unexpected("Shop", "Talk", "SelectIconString", "SelectString");
                if (other != null)
                {
                    DebugLog.Write(RelicExchange.Owner, $"Produce {other} no match");
                    RequestStop(L("Check the open window yourself. Provenance left it alone."));
                    return;
                }
            }
            Checkpoint();
            if (work.PurchasePending && PurchaseBlocker(0, 0, 0) is { } problem)
            {
                RequestStop(problem);
                return;
            }
        }
        work.Tick();
        Checkpoint();
        if (shopper?.Failure != null && work.Active) RequestStop(shopper.Failure);
    }

    public void RequestStop(string? reason)
    {
        StopReason ??= reason ?? L("Stopped.");
        work.RequestStop(StopReason);
    }

    public void Cancel() => work.Cancel();

    private static PreparationTexts Texts() => new(
        Checking: L("Checking what the stage still needs"),
        TimedOut: status => L($"Making the items for this stage took too long ({status})."),
        Fishing: L("Fishing for the relic tool"),
        BagsUnreadable: L("Couldn’t read your bags for this stage."),
        FieldWorkLeft: L("Couldn’t gather or catch everything this stage needs."),
        Crafting: L("Crafting the items for this stage"),
        Released: L("work on the stage’s items ended"),
        Done: L("The items for this stage are ready"),
        GetYourself: name => L($"Get {name} first. Provenance can only craft, gather, fish and buy from gil vendors for this stage."));
}
