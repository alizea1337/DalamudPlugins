using System.Collections.Generic;
using Dalamud.Game.ClientState.Conditions;
using Provenance.Core.Logic.Planning;
using Provenance.Modules.Orders.Logic;

namespace Provenance.Modules.Orders.Run;

internal sealed partial class RunEngine
{
    /// <summary>The run's result is on the order already: the trip home, or a queued order that couldn't start, marks nothing more.</summary>
    private bool doneMarked = true;
    private ulong startedBy;
    private Dictionary<uint, long> openAtRunStart = [];

    public StockGains? PreparedGains()
    {
        if (hosted || !Active || stockAtRunStart is not { } start ||
            plans.StockEverywhere(start.Saddlebag, start.KnownRetainers, start.PremiumSaddlebag) is not { } now)
            return null;
        return start.Gains(now);
    }

    private readonly LastGains lastGains = new();

    /// <summary>The run is crafting, handing in, exchanging, reading or discarding right now.</summary>
    private bool UsingUp => Crafter.SynthesisUnderWay || cleaning || Stage == RunStage.TurnIn && TurnIn.MustSettleFirst
        || Stage == RunStage.Learn && (!buyingBooks || Books.MustSettleFirst);

    /// <summary>
    /// What the run has gained by now. Without the saddlebag when its pages have gone again: what is in it then counts as lost, which
    /// is too little, never too much (the starting stock has it). Null while the bags can't be read, or are another character's.
    /// </summary>
    private StockGains? GainsNow()
    {
        if (!Services.PlayerState.IsLoaded || Services.PlayerState.ContentId != startedBy || stockAtRunStart is not { } start) return null;
        return PreparedGains() ?? (plans.StockEverywhere(false, start.KnownRetainers) is { } bags ? start.Gains(bags) : null);
    }

    /// <summary>For a run that ends while the bags can't be read. Not at the bell: a retainer's list follows a withdrawal a moment late.</summary>
    private void LookAtGains()
    {
        if (hosted || doneMarked || UsingUp || plans.CountFinishedTargets || Services.Condition[ConditionFlag.OccupiedSummoningBell]) return;
        lastGains.Look(GainsNow());
    }
}
