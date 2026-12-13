using System;

namespace Provenance.Core.Logic.Quests;

/// <summary>Hand-in evidence for one prior-day journal entry, shared by its batch and its active stepper.</summary>
public sealed class CarryoverHandIn
{
    private StepKind? receipt;
    private bool acceptedAgain;
    private DateTime? missingSince;

    /// <returns>True when the game reports accepting a new copy after this entry ended.</returns>
    internal bool Observe(uint message)
    {
        if (acceptedAgain) return false;
        switch (message)
        {
            case 1602: receipt ??= StepKind.Done; break;
            case 1604: receipt ??= StepKind.Failed; break;
            case 1601 when receipt != null:
                acceptedAgain = true;
                return true;
        }
        return false;
    }

    /// <summary>The old entry's outcome, or null while it is still in the journal.</summary>
    public StepKind? Result(bool accepted, bool completedToday, DateTime now)
    {
        if (accepted && !acceptedAgain)
        {
            missingSince = null;
            return null;
        }
        if (receipt != null) return receipt;
        if (completedToday) return StepKind.Done;
        // The journal can change a few frames before the game's completion message reaches the chat queue.
        missingSince ??= now;
        return now - missingSince.Value < TimeSpan.FromSeconds(3) ? StepKind.Wait : StepKind.Failed;
    }
}
