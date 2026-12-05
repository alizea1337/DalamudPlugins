using System;

namespace Provenance.Modules.Orders.Logic;

internal enum ProductionAction { Run, Wait, FinishCraft, ReelIn, Stop, StopTimedOut, SceneTimedOut }

/// <summary>After an expedition asks to stop, only a synthesis already started or fishing gear already out may finish.</summary>
internal sealed class RecipeProductionGuard
{
    private DateTime? stopBy;
    private DateTime? sceneSince;

    public bool Stopping => stopBy.HasValue;
    public void RequestStop(DateTime now) => stopBy ??= now.AddMinutes(2);

    public ProductionAction Next(DateTime now, bool sceneBusy, bool synthesis, bool fishing)
    {
        if (Stopping && !synthesis && !fishing) return ProductionAction.Stop;
        if (now >= stopBy) return ProductionAction.StopTimedOut;
        if (sceneBusy)
        {
            if (Stopping && (synthesis || fishing)) return ProductionAction.Wait;
            sceneSince ??= now;
            return now - sceneSince >= TimeSpan.FromSeconds(30) ? ProductionAction.SceneTimedOut : ProductionAction.Wait;
        }
        sceneSince = null;
        if (!Stopping) return ProductionAction.Run;
        return synthesis ? ProductionAction.FinishCraft : ProductionAction.ReelIn;
    }
}
