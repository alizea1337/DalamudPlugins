using System;
using System.Collections.Generic;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Gathering;
using Provenance.Modules.Logbook.Game;
using Provenance.Modules.Logbook.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Logbook.Run;

/// <summary>Checks what this character still needs before starting a shop visit and again at the counter.</summary>
internal sealed class LogbookSales : ILogSaleVisit
{
    private readonly CoreContext core;
    private readonly LogbookOutputs outputs;
    private readonly LogbookCraftReserves materials;
    private readonly LogbookSeller seller;
    private readonly Func<string?> gearBlocker;
    private readonly LogSaleStart start = new();
    private readonly SampleLimit emptyNoted = new(TimeSpan.FromMinutes(1));
    private bool visiting, armouryAlone;
    private string? problem;

    public LogbookSales(CoreContext core, LogbookOutputs outputs, Func<LogEntry, bool?> recorded, Func<string?> gearBlocker)
    {
        this.core = core;
        this.outputs = outputs;
        this.gearBlocker = gearBlocker;
        materials = new(core, recorded, outputs.InBags);
        seller = new(core, NextSpareStack, outputs.Forget, outputs.GiveUp);
    }

    public string Status
    {
        get
        {
            if (Failure is { } why) return why;
            if (start.Finished) return seller.Status;
            return outputs.HasPendingOutputs ? L("Checking which items reached your bags") : L("Checking materials for future crafts");
        }
    }
    public string? Failure => problem ?? start.Failure ?? (visiting ? seller.Failure : null);
    public bool Finished => start.Finished && (!visiting || seller.Finished);

    public void ScanRecipes(int freeSlots)
    {
        if (freeSlots < LogSession.SellBelowFreeSlots || !start.Finished || visiting && !seller.Finished) materials.Scan();
    }
    public void RecipeCompleted(uint recipeId) => materials.Completed(recipeId);

    public bool TryBegin(IReadOnlySet<uint>? keepFor = null, bool everything = false)
    {
        if (!outputs.HasOutputs && !outputs.HasPendingOutputs) return false;
        problem = null;
        visiting = false;
        materials.KeepFor = keepFor;
        armouryAlone = everything;
        var now = DateTimeOffset.UtcNow;
        start.Begin(now);
        start.Tick(now, InitialSelection, Visit);
        var begun = !start.Finished || visiting || Failure != null;
        if (!begun && emptyNoted.Allow(now.UtcDateTime))
        {
            var (bags, armoury) = outputs.OwnedStacks;
            DebugLog.Write(LogbookRun.Key, $"sale: nothing to sell ({Stock.FreeSlots()} slots free; the run's stacks: {bags} in the bags, {armoury} in the Armoury Chest; materials kept for {keepFor?.Count.ToString() ?? "all"} recipes)");
        }
        return begun;
    }

    private LogSaleSelection InitialSelection()
    {
        if (!materials.Ready || outputs.HasPendingOutputs) return default;
        var next = NextSpareStack();
        // With low bags they come first: with only the Armoury Chest left to sell from, a visit would free no bag slot.
        return !armouryAlone && next.Stack is { Bag: >= LogOutputLedger.MainBags } ? new(true, null) : next;
    }

    private void Visit(LogSaleSlot first)
    {
        if (gearBlocker() is { } busy) { problem = busy; return; }
        visiting = true;
        seller.Begin(first);
    }

    private LogSaleSelection NextSpareStack()
    {
        if (!core.Config.LogbookSellWhenLow) return new(true, null);
        if (!LogbookCharacter.Ready || !materials.Refresh()) return default;
        // Items reserved for another activity (a levequest's hand-in) stay in the bags like the batch's own materials.
        var holds = core.Reservations.Current;
        static int Plus(int a, int b) => (int)Math.Min(int.MaxValue, (long)a + b);
        return outputs.Next(id => Plus(materials.Needed(id), holds.HeldAnyQuality(id)), id => Plus(materials.NeededHq(id), holds.Held(id, true)),
            id => holds.Held(id, false));
    }

    public void Tick()
    {
        if (problem != null) return;
        start.Tick(DateTimeOffset.UtcNow, InitialSelection, Visit);
        if (visiting) seller.Tick();
    }

    public void Cancel()
    {
        start.Cancel();
        if (!visiting) return;
        seller.Cancel();
        if (seller.UnconfirmedSale) problem = LogbookSeller.CheckLastSale;
        visiting = false;
    }

    /// <summary>The run is over: a stack whose sale couldn't be confirmed is the player's from now on.</summary>
    public void GiveUpUnconfirmed() => seller.GiveUpUnconfirmed();

    public string? ResumeBlocker() => seller.ReviewReceipt();
}
