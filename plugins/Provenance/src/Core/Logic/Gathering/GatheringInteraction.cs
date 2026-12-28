using System;

namespace Provenance.Core.Logic.Gathering;

internal enum NodeAccess { Closed, Pending, Owned, Foreign }

/// <summary>One accepted interaction with a specific gathering object. The first open must confirm the same hard target.</summary>
internal sealed class GatheringInteraction(ulong objectId = 0, DateTimeOffset accepted = default)
{
    public bool Confirmed { get; private set; }
    public DateTimeOffset? PendingUntil => objectId != 0 && !Confirmed ? accepted + GatheringDeparture.OpeningTime : null;

    /// <summary>A node was clicked and its window is open or may still open.</summary>
    public bool Active => Confirmed || PendingUntil.HasValue;

    public NodeAccess Observe(DateTimeOffset now, bool window, ulong? hardTarget)
    {
        var different = hardTarget is > 0 && hardTarget != objectId;
        if (different || now > PendingUntil || (Confirmed && !window))
        {
            objectId = 0;
            Confirmed = false;
        }
        if (!window) return NodeAccess.Closed;
        if (objectId == 0) return NodeAccess.Foreign;
        if (!Confirmed && hardTarget != objectId) return NodeAccess.Pending;
        Confirmed = true;
        return NodeAccess.Owned;
    }
}
