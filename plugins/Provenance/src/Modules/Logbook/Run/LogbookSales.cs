using System;
using Provenance.Core;
using Provenance.Modules.Logbook.Game;
using Provenance.Modules.Logbook.Logic;

namespace Provenance.Modules.Logbook.Run;

/// <summary>Checks what this character still needs before starting a shop visit and again at the counter.</summary>
internal sealed class LogbookSales : ILogSaleVisit
{
    private readonly CoreContext core;
    private readonly LogbookOutputs outputs;
    private readonly LogbookCraftReserves materials;
    private readonly LogbookSeller seller;
    private readonly Func<string?> gearBlocker;
    private bool checking, visiting;
    private DateTimeOffset checkBy;
    private string? problem;

    public LogbookSales(CoreContext core, LogbookOutputs outputs, Func<LogEntry, bool?> recorded, Func<string?> gearBlocker)
    {
        this.core = core;
        this.outputs = outputs;
        this.gearBlocker = gearBlocker;
        materials = new(core, recorded);
        seller = new(core, NextSpareStack, outputs.Forget);
    }

    public string Status
    {
        get
        {
            if (problem != null) return problem;
            if (!checking) return seller.Status;
            return outputs.HasPendingOutputs ? "Checking which items reached your bags" : "Checking materials for future crafts";
        }
    }
    public string? Failure => problem ?? (visiting ? seller.Failure : null);
    public bool Finished => !checking && (!visiting || seller.Finished);

    public void ScanRecipes(int freeSlots)
    {
        if (freeSlots < LogSession.SellBelowFreeSlots || checking || visiting && !seller.Finished) materials.Scan();
    }
    public void RecipeCompleted(uint recipeId) => materials.Completed(recipeId);

    public bool TryBegin()
    {
        if (!outputs.HasOutputs && !outputs.HasPendingOutputs) return false;
        problem = null;
        visiting = false;
        checking = !materials.Ready || outputs.HasPendingOutputs;
        if (checking)
        {
            checkBy = DateTimeOffset.UtcNow.AddSeconds(30);
            return true;
        }
        StartIfSpare();
        return visiting || problem != null;
    }

    private void StartIfSpare()
    {
        if (NextSpareStack() == null) return;
        if (gearBlocker() is { } busy) { problem = busy; return; }
        visiting = true;
        seller.Begin();
    }

    private LogSaleSlot? NextSpareStack()
    {
        if (!core.Config.LogbookSellWhenLow || !LogbookCharacter.Ready) return null;
        if (!materials.Refresh())
        {
            problem = "Could not check the materials needed for future crafts. Check your bags before resuming.";
            return null;
        }
        return outputs.Next(materials.Needed, materials.NeededHq);
    }

    public void Tick()
    {
        if (problem != null) return;
        if (checking)
        {
            if (!materials.Ready || outputs.HasPendingOutputs)
            {
                if (DateTimeOffset.UtcNow >= checkBy) problem = "Logbook could not check your bags and crafting materials. Check them before resuming.";
                return;
            }
            checking = false;
            StartIfSpare();
        }
        if (visiting) seller.Tick();
    }

    public void Cancel()
    {
        checking = false;
        if (!visiting) return;
        seller.Cancel();
        if (seller.UnconfirmedSale) problem = LogbookSeller.CheckLastSale;
        visiting = false;
    }

    public string? ResumeBlocker() => seller.ReviewReceipt();
}
