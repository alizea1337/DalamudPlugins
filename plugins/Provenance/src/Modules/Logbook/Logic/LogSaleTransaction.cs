using System;
using System.Collections.Generic;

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
    private readonly HashSet<string?> answered = new(StringComparer.OrdinalIgnoreCase);
    private bool dismissed, declining;
    public bool Declining => declining;
    public bool ProtectedStack { get; private set; }
    public bool Pending { get; private set; } = true;
    public DateTime Deadline { get; private set; } = deadline;

    /// <summary>The first error while the sale was checked, for the debug log.</summary>
    public Exception? Trouble { get; private set; }

    /// <summary>
    /// One look at the sale. A read that fails before the deadline is tried again on the next look: the click is out, so only the
    /// bags and the gil can say how it went. Nothing is sent twice, as every answer is noted before it goes out.
    /// </summary>
    public LogSaleProgress Tick(DateTime now, ILogSaleCounter counter)
    {
        try { return Look(now, counter); }
        catch (Exception e) when (now < Deadline)
        {
            Trouble ??= e;
            return LogSaleProgress.Wait;
        }
    }

    private LogSaleProgress Look(DateTime now, ILogSaleCounter counter)
    {
        // The last frame can already show the receipt. Only new actions expire at the deadline.
        if (declining ? counter.Declined(receipt, dismissed) : counter.Confirmed(receipt))
        {
            Pending = false;
            return declining ? LogSaleProgress.Kept : LogSaleProgress.Sold;
        }
        if (now >= Deadline)
        {
            Cancel(counter);
            return LogSaleProgress.TimedOut;
        }
        if (declining) return LogSaleProgress.Wait;
        if (Unanswered(counter) is not { } prompt) return LogSaleProgress.Wait;
        if ((ProtectedStack ? false : counter.MaySell()) is not { } eligible) return LogSaleProgress.Wait;
        var wasDismissed = dismissed;
        // Set before the send: an answer that fails on its way out may still have arrived.
        dismissed = declining = !eligible;
        if (prompt.TrySend(answered, () => counter.Reply(prompt, eligible)))
        {
            if (!eligible) Deadline = now.AddSeconds(12);
        }
        else
        {
            // Nothing went out: only a transaction with no answer yet counts as dismissed.
            dismissed = answered.Count == 0 || wasDismissed;
            declining = false;
        }
        return LogSaleProgress.Wait;
    }

    private LogSalePrompt? Unanswered(ILogSaleCounter counter)
    {
        if (counter.Prompt is not { } prompt) return null;
        ProtectedStack |= prompt.MustKeep;
        return answered.Contains(prompt.ReplyKey) ? null : prompt;
    }

    public void Cancel(ILogSaleCounter counter)
    {
        if (Unanswered(counter) is not { } prompt) return;
        dismissed = true;
        prompt.TrySend(answered, () => counter.Reply(prompt, false));
    }

    public bool ReviewReceipt(ILogSaleCounter counter)
    {
        if (!counter.Confirmed(receipt) && !counter.Declined(receipt, dismissed)) return false;
        Pending = false;
        return true;
    }
}
