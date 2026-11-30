using System;
using System.Collections.Generic;

namespace Provenance.Core.Logic.Run;

internal sealed record FishGuideVoyage(IReadOnlySet<uint> Missing, Func<uint, bool?> Recorded,
    Func<Func<bool>, IFishGuideCatches> TrackCatches);

/// <summary>Logbook tracks one Fish Guide voyage's catches and checks its crafting reserves at the merchant.</summary>
internal interface IFishGuideCatches
{
    void Observe();
    bool InventoryReady { get; }
    bool WantsVisit(int freeSlots, bool awaitingCatch = false);
    bool TryBegin();
    void Tick();
    bool Finished { get; }
    string Status { get; }
    string? Failure { get; }
    void Close();
}
