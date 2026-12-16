using System;

namespace Provenance.Core.Logic.Run;

internal enum ExchangeState { Waiting, Received, TimedOut }

/// <summary>One submitted exchange. Keep its confirmation and inventory acknowledgement together.</summary>
internal sealed class ExchangeReceipt(int owned, bool buying, DateTime sent, long countExpected = 1)
{
    internal const int TimeoutSeconds = 12;
    private readonly DateTime deadline = sent.AddSeconds(TimeoutSeconds);
    public bool ConfirmationAttempted { get; private set; }

    public ExchangeState Read(int count, DateTime now)
    {
        var moved = buying ? (long)count - owned : (long)owned - count;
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
