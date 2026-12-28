using System;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Gathering;

internal enum LeaveGathering { Wait, CloseCollectable, CloseGathering, Done, NeedsReview }

/// <summary>Waits for an interaction already sent, then closes the collectable and gathering windows in that order.</summary>
internal sealed class GatheringDeparture(DateTimeOffset now, GatheringInteraction interaction, bool landWorker = true)
{
    public static string ManualClose => L("Close the gathering window before continuing.");
    public static readonly TimeSpan OpeningTime = TimeSpan.FromSeconds(2);
    private readonly DateTimeOffset closeBy = now.AddSeconds(12);
    private DateTimeOffset nextClose;

    public LeaveGathering Next(DateTimeOffset observed, bool safe, bool onNode, bool gathering, bool collectable, ulong? hardTarget)
    {
        // Spearfishing shares the gathering stance. Only a land addon can identify a delayed land window after handover.
        var window = gathering || collectable || (landWorker && onNode);
        // A window that opens while the game is busy is noted all the same: seen only afterwards, it would pass for one the player opened.
        var seen = safe || window ? interaction.Observe(observed, window, hardTarget) : NodeAccess.Pending;
        var access = safe ? seen : NodeAccess.Pending;
        if (access == NodeAccess.Foreign) return LeaveGathering.NeedsReview;
        if (access == NodeAccess.Closed && !(interaction.PendingUntil > observed)) return LeaveGathering.Done;
        if (observed >= closeBy) return LeaveGathering.NeedsReview;
        if (access != NodeAccess.Owned || observed < nextClose || (!gathering && !collectable)) return LeaveGathering.Wait;
        nextClose = observed.AddSeconds(1);
        return collectable ? LeaveGathering.CloseCollectable : LeaveGathering.CloseGathering;
    }
}
