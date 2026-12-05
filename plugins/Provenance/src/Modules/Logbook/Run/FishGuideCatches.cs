using System;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Logbook.Game;
using Provenance.Modules.Logbook.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Logbook.Run;

internal sealed class FishGuideCatches : IFishGuideCatches
{
    private readonly CoreContext core;
    private readonly LogbookOutputs outputs = new();
    private readonly LogbookSales sales;

    public FishGuideCatches(CoreContext core, Func<LogEntry, bool?> recorded, Func<string?> gearBlocker, Func<bool> ownsRod)
    {
        this.core = core;
        sales = new(core, outputs, recorded, gearBlocker);
        outputs.Start((action, _) => action == LogOutputAction.Rod && ownsRod());
    }

    public void Observe()
    {
        outputs.Tick();
        if (core.Config.LogbookSellWhenLow && outputs.InventoryReady) sales.ScanRecipes(Stock.FreeSlots());
    }

    public bool InventoryReady => outputs.InventoryReady;
    public bool WantsVisit(int freeSlots, bool awaitingCatch = false) => freeSlots < LogSession.SellBelowFreeSlots &&
        (awaitingCatch || outputs.HasOutputs || outputs.HasPendingOutputs);
    public bool TryBegin() => sales.TryBegin();
    public void Tick() => sales.Tick();
    public bool Finished => sales.Finished;
    public string Status => sales.Status;
    public string? Failure => sales.Failure == LogbookSeller.CheckLastSale
        ? L("The last sale could not be confirmed. Check your bags and the merchant's shop before starting another voyage.")
        : sales.Failure;

    public void Close()
    {
        try { sales.Cancel(); }
        finally { outputs.Clear(); }
    }
}
