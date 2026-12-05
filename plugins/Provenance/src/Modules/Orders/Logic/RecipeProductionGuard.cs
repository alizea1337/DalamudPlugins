using System;

namespace Provenance.Modules.Orders.Logic;

internal enum ProductionAction { Run, Wait, FinishCraft, ReelIn, FinishHunt, YieldHunt, HuntTimedOut, Stop, StopTimedOut, SceneTimedOut }

/// <summary>An expedition yields after its current synthesis, fishing wind-down or post-hunt combat check.</summary>
internal sealed class RecipeProductionGuard
{
    private DateTime? stopBy;
    private DateTime? sceneSince;

    public bool Stopping => stopBy.HasValue;
    private bool resumeAfterHunt;

    public void RequestStop(DateTime now, bool resumeAfterHunt = false)
    {
        if (Stopping) return;
        stopBy = now.AddMinutes(2);
        this.resumeAfterHunt = resumeAfterHunt;
    }

    public ProductionAction AfterHuntTick(bool paused)
    {
        if (!paused) return ProductionAction.Wait;
        return resumeAfterHunt ? ProductionAction.YieldHunt : ProductionAction.Stop;
    }

    public ProductionAction Next(DateTime now, bool sceneBusy, bool synthesis, bool fishing, bool postDrop = false)
    {
        if (Stopping && !synthesis && !fishing && !postDrop) return ProductionAction.Stop;
        if (now >= stopBy) return postDrop ? ProductionAction.HuntTimedOut : ProductionAction.StopTimedOut;
        if (sceneBusy)
        {
            if (Stopping && (synthesis || fishing)) return ProductionAction.Wait;
            sceneSince ??= now;
            if (now - sceneSince < TimeSpan.FromSeconds(30)) return ProductionAction.Wait;
            return postDrop ? ProductionAction.HuntTimedOut : ProductionAction.SceneTimedOut;
        }
        sceneSince = null;
        if (!Stopping) return ProductionAction.Run;
        if (postDrop) return ProductionAction.FinishHunt;
        return synthesis ? ProductionAction.FinishCraft : ProductionAction.ReelIn;
    }
}
