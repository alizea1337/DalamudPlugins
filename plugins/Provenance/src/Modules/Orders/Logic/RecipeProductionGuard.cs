using System;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Crafting;
using Provenance.Core.Logic.Planning;

namespace Provenance.Modules.Orders.Logic;

internal enum RecipeDispatch { Source, Craft, HandBack }

internal enum ProductionAction
{
    Run, Wait, FinishCraft, ReelIn, FinishHunt, YieldHunt, HuntTimedOut, FinishFight, FightTimedOut, FinishBuying, BuyingTimedOut,
    Stop, StopTimedOut, SceneTimedOut, CloseTimedOut
}

/// <summary>An expedition yields after its current synthesis, fishing wind-down, purchase, fight against an attacker or post-hunt combat check.</summary>
internal sealed class RecipeProductionGuard
{
    /// <summary>A quality check can take several frames. A direct craft never starts a new material errand.</summary>
    public static RecipeDispatch AfterQuality(Func<RecipeInfo?, bool>? check, RecipeStock? stock, Plan plan, bool scrips)
    {
        if (check == null) return RecipeDispatch.Source;
        return check(scrips ? null : stock?.DirectCraft(plan)) ? RecipeDispatch.Craft : RecipeDispatch.HandBack;
    }

    private static readonly TimeSpan StopLimit = TimeSpan.FromMinutes(2);
    private DateTime? stopBy;
    private DateTime? sceneSince;

    public bool Stopping => stopBy.HasValue;
    /// <summary>Logbook requested the character back while the crafter was still responsible for the batch.</summary>
    public bool CraftHandoffRequested { get; private set; }
    public bool LeavingNode { get; private set; }
    private bool resumeAfterHunt;

    public bool CraftNeedsReview(CraftBatchStatus craft, bool batch = false)
        => craft.ResultNeedsReview
            || CraftHandoffRequested && craft.Step == CraftStep.Failed
            || batch && craft.CloseFailed;

    // The final result still belongs to this recipe until it is archived. Earlier recipes do not block retries.
    public static bool ReviewTimeout(bool synthesis, bool fishing, bool craftingBatch, bool finalRepair)
        => synthesis || fishing || craftingBatch && finalRepair;

    public void RequestStop(DateTime now, bool resumeAfterHunt = false, bool closeCraftingLog = false, bool gathering = false)
    {
        if (Stopping) return;
        stopBy = now + StopLimit;
        this.resumeAfterHunt = resumeAfterHunt;
        CraftHandoffRequested = closeCraftingLog;
        // A batch can be crafting during a wait for a timed node. Only the active worker owns the handoff.
        LeavingNode = gathering && !closeCraftingLog;
    }

    public ProductionAction AfterHuntTick(bool paused)
    {
        if (!paused) return ProductionAction.Wait;
        return resumeAfterHunt ? ProductionAction.YieldHunt : ProductionAction.Stop;
    }

    /// <summary>After the hunter's tick during <see cref="ProductionAction.FinishFight"/>: the stop goes ahead once the fight is over,
    /// unless that fight brought the last drop in, which leaves the post-drop check to the next tick.</summary>
    public ProductionAction AfterFightTick(bool defending, bool postDrop)
        => defending || postDrop ? ProductionAction.Wait : ProductionAction.Stop;

    /// <param name="defending">The hunter is fighting off something that attacked the party (only read once a stop is asked for).</param>
    /// <param name="buying">A purchase still has to settle, or a vendor's windows to close: left as they are, the next purchase or trip would fail.</param>
    public ProductionAction Next(DateTime now, bool sceneBusy, bool synthesis, bool fishing, bool postDrop = false, bool defending = false,
        bool finalRepair = false, bool craftReleased = false, CraftBatchStatus logbookCraft = default, bool buying = false)
    {
        // A busy frame between a failed close and the run's next stage check must not replace the failure.
        if (sceneBusy && logbookCraft.CloseFailed) return ProductionAction.Stop;
        // A natural queue end has no stop request. Repeated short scenes must still leave a way out.
        if (logbookCraft.CloseStarted is { } started && now - started >= StopLimit)
            return CraftHandoffRequested || logbookCraft.ClosingQueue ? ProductionAction.CloseTimedOut : ProductionAction.SceneTimedOut;
        // Leaving an attacker mid-fight would let a trip, a job change or a sale start in combat, so before the last drop a stop
        // waits for that fight, within the same two-minute stop deadline (the hunter's own limit on one fight is two minutes too).
        var fight = Stopping && defending && !postDrop && !synthesis && !fishing;
        if (Stopping && !synthesis && !fishing && !postDrop && !fight && !buying)
        {
            // Archiving the last result clears the recipe before the crafter has closed the log.
            var closing = CraftHandoffRequested && !craftReleased;
            if (!closing && !finalRepair) return ProductionAction.Stop;
            // A repair may run out of time after a confirmed result. A blocked handoff must hold travel.
            if (now >= stopBy) return closing ? ProductionAction.CloseTimedOut : ProductionAction.Stop;
            return sceneBusy ? ProductionAction.Wait : ProductionAction.FinishCraft;
        }
        if (now >= stopBy)
            return postDrop ? ProductionAction.HuntTimedOut : fight ? ProductionAction.FightTimedOut
                : buying && !synthesis && !fishing ? ProductionAction.BuyingTimedOut : ProductionAction.StopTimedOut;
        if (sceneBusy)
        {
            if (Stopping && (synthesis || fishing || buying)) return ProductionAction.Wait;
            sceneSince ??= now;
            if (now - sceneSince < TimeSpan.FromSeconds(30)) return ProductionAction.Wait;
            // A job change or upkeep can also close the notebook. Only the last close hands the batch back.
            if (logbookCraft.ClosingQueue) return ProductionAction.CloseTimedOut;
            return postDrop ? ProductionAction.HuntTimedOut : fight ? ProductionAction.FightTimedOut : ProductionAction.SceneTimedOut;
        }
        sceneSince = null;
        if (!Stopping) return ProductionAction.Run;
        if (postDrop) return ProductionAction.FinishHunt;
        if (fight) return ProductionAction.FinishFight;
        return synthesis ? ProductionAction.FinishCraft : fishing ? ProductionAction.ReelIn : ProductionAction.FinishBuying;
    }
}
