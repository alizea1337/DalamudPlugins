using System;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Gathering;

internal enum LeaveGathering { Wait, CloseCollectable, CloseGathering, Done, NeedsReview }

/// <summary>Waits for an interaction already sent, then closes the collectable and gathering windows in that order.</summary>
internal sealed class GatheringDeparture(DateTimeOffset now, GatheringInteraction interaction, bool landWorker = true, Action? onClosed = null)
{
    public static string ManualClose => L("Close the gathering window before continuing.");
    public static readonly TimeSpan OpeningTime = TimeSpan.FromSeconds(2);
    private readonly DateTimeOffset closeBy = now.AddSeconds(12);
    private DateTimeOffset nextClose;

    /// <param name="safe">The game is calm: a window may be closed, and what is seen is final.</param>
    /// <param name="readable">What is said about the windows was read. Off, it is no sign that they closed.</param>
    public LeaveGathering Next(DateTimeOffset observed, bool safe, bool onNode, bool gathering, bool collectable, ulong? hardTarget, bool readable = true)
    {
        // Spearfishing shares the gathering stance. Only a land addon can identify a delayed land window after handover.
        var window = gathering || collectable || (landWorker && onNode);
        // A window that opens or closes while the game is busy is noted all the same: missed, ours would pass for the player's, or theirs for ours.
        var seen = readable ? interaction.Observe(observed, window, hardTarget) : NodeAccess.Pending;
        var access = safe ? seen : NodeAccess.Pending;
        if (access == NodeAccess.Closed && !(interaction.PendingUntil > observed))
        {
            onClosed?.Invoke();
            onClosed = null;
            return LeaveGathering.Done;
        }
        if (access == NodeAccess.Foreign || observed >= closeBy)
        {
            onClosed = null;
            return LeaveGathering.NeedsReview;
        }
        if (access != NodeAccess.Owned || observed < nextClose || (!gathering && !collectable)) return LeaveGathering.Wait;
        nextClose = observed.AddSeconds(1);
        return collectable ? LeaveGathering.CloseCollectable : LeaveGathering.CloseGathering;
    }
}
