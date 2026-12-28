using System;

namespace Provenance.Core.Logic.Run;

internal enum ExchangeState { Waiting, Received, TimedOut }

/// <summary>One submitted exchange. Keep its confirmation and inventory acknowledgement together.</summary>
internal sealed class ExchangeReceipt(int owned, bool buying, DateTime sent, long countExpected = 1, int? balanceBefore = null)
{
    internal const int TimeoutSeconds = 12;
    private readonly DateTime deadline = sent.AddSeconds(TimeoutSeconds);
    public bool ConfirmationAttempted { get; private set; }

    /// <summary>When a visit's own time limit ends once something was sent: not before that has been answered, or its own time is up.</summary>
    public static DateTime VisitUntil(DateTime until, DateTime sent)
        => sent.AddSeconds(TimeoutSeconds + 3) is var answered && answered > until ? answered : until;

    public static ExchangeReceipt? ForAppraisal(int owned, int? balance, DateTime now)
        => owned > 0 && balance is >= 0 ? new ExchangeReceipt(owned, buying: false, now, balanceBefore: balance) : null;

    public ExchangeState Read(int? count, DateTime now, int? balance = null)
    {
        // A missing bag reading is not an empty bag. Appraisal also waits for the corresponding scrip gain.
        if (count is not { } actual || balanceBefore is { } before && !(balance > before))
            return Read(false, now);
        var moved = buying ? (long)actual - owned : (long)owned - actual;
        return Read(moved >= countExpected, now);
    }

    internal ExchangeState Read(bool received, DateTime now) => received ? ExchangeState.Received
        : now >= deadline ? ExchangeState.TimedOut : ExchangeState.Waiting;

    public bool TryConfirm(DateTime now, bool sceneBusy, bool buttonReady, Func<bool>? click = null)
    {
        if (!buying || ConfirmationAttempted || now >= deadline || sceneBusy || !buttonReady) return false;
        if (click != null && !click()) return false;
        ConfirmationAttempted = true;
        return true;
    }
}
