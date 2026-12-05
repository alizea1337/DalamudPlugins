using System;

namespace Provenance.Modules.Logbook.Logic;

/// <summary>Reads evidence and operates the recognised prompt for the seller's current physical stack.</summary>
internal interface ILogSaleCounter
{
    LogSalePrompt? Prompt { get; }
    bool? MaySell();
    bool Reply(LogSalePrompt prompt, bool accept);
    bool Confirmed(LogSaleReceipt receipt);
    bool Declined(LogSaleReceipt receipt, bool dismissed);
}

internal enum LogSaleProgress { Wait, Sold, Kept, TimedOut }

/// <summary>Owns the receipt from the Sell click through confirmation, cancellation or explicit review.</summary>
internal sealed class LogSaleTransaction(LogSaleReceipt receipt, DateTime deadline)
{
    private LogSalePrompt? answered;
    private bool dismissed, declining;
    public bool Declining => declining;
    public bool ProtectedStack { get; private set; }
    public bool Pending { get; private set; } = true;
    public DateTime Deadline { get; private set; } = deadline;

    public LogSaleProgress Tick(DateTime now, ILogSaleCounter counter)
    {
        if (now >= Deadline)
        {
            Cancel(counter);
            return LogSaleProgress.TimedOut;
        }
        if (declining)
        {
            if (!counter.Declined(receipt, dismissed)) return LogSaleProgress.Wait;
            Pending = false;
            return LogSaleProgress.Kept;
        }
        if (counter.Confirmed(receipt))
        {
            Pending = false;
            return LogSaleProgress.Sold;
        }
        if (counter.Prompt is not { } prompt || prompt == answered) return LogSaleProgress.Wait;
        ProtectedStack |= prompt.MustKeep;
        if ((ProtectedStack ? false : counter.MaySell()) is not { } eligible) return LogSaleProgress.Wait;
        dismissed = !eligible;
        if (prompt.TrySend(ref answered, () => counter.Reply(prompt, eligible)))
        {
            if (!eligible) { declining = true; Deadline = now.AddSeconds(12); }
        }
        else if (answered == null) dismissed = true;
        return LogSaleProgress.Wait;
    }

    public void Cancel(ILogSaleCounter counter)
    {
        if (counter.Prompt is not { } prompt || prompt == answered) return;
        ProtectedStack |= prompt.MustKeep;
        dismissed = true;
        prompt.TrySend(ref answered, () => counter.Reply(prompt, false));
    }

    public bool ReviewReceipt(ILogSaleCounter counter)
    {
        if (!counter.Confirmed(receipt) && !counter.Declined(receipt, dismissed)) return false;
        Pending = false;
        return true;
    }
}
