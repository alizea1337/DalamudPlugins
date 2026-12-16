using System;

namespace Provenance.Modules.Orders.Logic;

internal enum ProductionAction
{
    Run, Wait, FinishCraft, ReelIn, FinishHunt, YieldHunt, HuntTimedOut, FinishFight, FightTimedOut,
    Stop, StopTimedOut, SceneTimedOut, CloseTimedOut
}

/// <summary>An expedition yields after its current synthesis, fishing wind-down, fight against an attacker or post-hunt combat check.</summary>
internal sealed class RecipeProductionGuard
{
    private DateTime? stopBy;
    private DateTime? sceneSince;

    public bool Stopping => stopBy.HasValue;
    /// <summary>Logbook requested the character back while the crafter was still responsible for the batch.</summary>
    public bool CraftHandoffRequested { get; private set; }
    public bool LeavingNode { get; private set; }
    private bool resumeAfterHunt;

    public bool CraftNeedsReview(bool resultNeedsReview, bool failed, bool closingBatchLog = false)
        => resultNeedsReview || failed && (CraftHandoffRequested || closingBatchLog);

    public static bool ReviewTimeout(bool synthesis, bool fishing, bool craftingBatch, int craftsDone)
        // A busy scene can interrupt cleanup between the confirmed result and the first attempt to close the log.
        => synthesis || fishing || craftingBatch && craftsDone > 0;

    public void RequestStop(DateTime now, bool resumeAfterHunt = false, bool closeCraftingLog = false, bool gathering = false)
    {
        if (Stopping) return;
        stopBy = now.AddMinutes(2);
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
    public ProductionAction Next(DateTime now, bool sceneBusy, bool synthesis, bool fishing, bool postDrop = false, bool defending = false,
        bool finalRepair = false, bool craftReleased = false, bool closingBatchLog = false)
    {
        // Leaving an attacker mid-fight would let a trip, a job change or a sale start in combat, so before the last drop a stop
        // waits for that fight, within the same two-minute stop deadline (the hunter's own limit on one fight is two minutes too).
        var fight = Stopping && defending && !postDrop && !synthesis && !fishing;
        if (Stopping && !synthesis && !fishing && !postDrop && !fight)
        {
            // Archiving the last result clears the recipe before the crafter has closed the log.
            var closing = CraftHandoffRequested && !craftReleased;
            if (!closing && !finalRepair) return ProductionAction.Stop;
            // A repair may run out of time after a confirmed result. A blocked handoff must hold travel.
            if (now >= stopBy) return closing ? ProductionAction.CloseTimedOut : ProductionAction.Stop;
            return sceneBusy ? ProductionAction.Wait : ProductionAction.FinishCraft;
        }
        if (now >= stopBy) return postDrop ? ProductionAction.HuntTimedOut : fight ? ProductionAction.FightTimedOut : ProductionAction.StopTimedOut;
        if (sceneBusy)
        {
            if (Stopping && (synthesis || fishing)) return ProductionAction.Wait;
            sceneSince ??= now;
            if (now - sceneSince < TimeSpan.FromSeconds(30)) return ProductionAction.Wait;
            if (closingBatchLog) return ProductionAction.CloseTimedOut;
            return postDrop ? ProductionAction.HuntTimedOut : fight ? ProductionAction.FightTimedOut : ProductionAction.SceneTimedOut;
        }
        sceneSince = null;
        if (!Stopping) return ProductionAction.Run;
        if (postDrop) return ProductionAction.FinishHunt;
        if (fight) return ProductionAction.FinishFight;
        return synthesis ? ProductionAction.FinishCraft : ProductionAction.ReelIn;
    }
}
