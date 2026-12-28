using System;

namespace Provenance.Core.Logic.Crafting;

/// <summary>What the game shows this frame, for a Quick Synthesis batch.</summary>
/// <param name="NoteReady">The crafting log is ready on the batch's recipe.</param>
/// <param name="ButtonEnabled">Its Quick Synthesis button can be clicked.</param>
/// <param name="DialogOpen">The count dialog (SynthesisSimpleDialog) is ready.</param>
/// <param name="WindowOpen">The Quick Synthesis window (SynthesisSimple) is up.</param>
/// <param name="Made">Items the window says are made so far (-1: unreadable).</param>
/// <param name="Size">The batch size the window shows (-1: unreadable).</param>
/// <param name="Busy">The scene task list isn't empty: no input now.</param>
/// <param name="Bag">The result item in the bags, NQ and HQ (-1: unreadable).</param>
/// <param name="Stop">A pause, stop or hand-over was asked for.</param>
/// <param name="MaterialsUsed">Any of the recipe's materials went down since the batch began.</param>
/// <param name="HqMaterialsUsed">HQ copies of the recipe's materials went down since the batch began (they must stay).</param>
/// <param name="MaterialsFit">The materials that may be used still cover the whole batch (only asked before it starts).</param>
public readonly record struct QuickView(DateTime Now, bool NoteReady, bool ButtonEnabled, bool DialogOpen, bool WindowOpen,
    int Made, int Size, bool Busy, int Bag, bool Stop, bool MaterialsUsed, bool HqMaterialsUsed, bool MaterialsFit = true);

public enum QuickAction
{
    Wait,
    /// <summary>Click the crafting log's Quick Synthesis button.</summary>
    ClickQuickSynthesis,
    /// <summary>Send the count dialog <see cref="QuickStep.Count"/> crafts, no HQ materials, NQ results only.</summary>
    Confirm,
    /// <summary>Click the count dialog's Cancel button.</summary>
    CancelDialog,
    /// <summary>Click the Quick Synthesis window's Quit button (once).</summary>
    Quit,
    /// <summary>Close the finished Quick Synthesis window.</summary>
    Close,
    /// <summary>Nothing started and nothing was used: craft normally.</summary>
    NotStarted,
    /// <summary>The batch ended and the bags confirm <see cref="QuickStep.Count"/> crafts.</summary>
    Done,
    /// <summary>
    /// The batch ended without the bags confirming it (stalled, a window that won't close, counts that disagree):
    /// <see cref="QuickStep.Count"/> crafts are what the bags show; the player should check before going on.
    /// </summary>
    Doubt,
}

public readonly record struct QuickStep(QuickAction Action, int Count = 0, string Why = "");

/// <summary>
/// One Quick Synthesis batch, from the crafting log's button to the counted result. Ticked with what the game shows;
/// says what to click. Every wait is bounded. Until the count goes in nothing is used, so any trouble before that means
/// a normal craft (<see cref="QuickAction.NotStarted"/>); after it, the bags decide what was made, and anything that
/// doesn't add up is a <see cref="QuickAction.Doubt"/>. A stop before the count cancels the dialog; during the batch it
/// clicks Quit once and counts what was made.
/// </summary>
public sealed class QuickSynthesisBatch
{
    /// <summary>Waiting for the scene to free up before the first click.</summary>
    public static readonly TimeSpan BusyLimit = TimeSpan.FromSeconds(10);
    /// <summary>For the crafting log and its Quick Synthesis button to be ready.</summary>
    public static readonly TimeSpan ButtonGrace = TimeSpan.FromSeconds(2);
    /// <summary>From the button to the count dialog.</summary>
    public static readonly TimeSpan DialogLimit = TimeSpan.FromSeconds(5);
    /// <summary>From the count to the Quick Synthesis window.</summary>
    public static readonly TimeSpan WindowLimit = TimeSpan.FromSeconds(10);
    /// <summary>No new item for this long: the batch is quit (one craft takes a few seconds).</summary>
    public static readonly TimeSpan StallLimit = TimeSpan.FromSeconds(45);
    /// <summary>From Quit to the window ending (the item under way finishes first).</summary>
    public static readonly TimeSpan QuitLimit = TimeSpan.FromSeconds(15);
    /// <summary>Trying to close the finished window.</summary>
    public static readonly TimeSpan CloseLimit = TimeSpan.FromSeconds(10);
    /// <summary>Trying to cancel the count dialog.</summary>
    public static readonly TimeSpan CancelLimit = TimeSpan.FromSeconds(5);
    /// <summary>Between two tries of the same click (Close, Cancel, a Quit that didn't land).</summary>
    private static readonly TimeSpan Retry = TimeSpan.FromSeconds(1);
    /// <summary>The bags after the window has gone: at least this long, at most <see cref="SettleLimit"/>.</summary>
    private static readonly TimeSpan SettleMin = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan SettleLimit = TimeSpan.FromSeconds(6);

    private const string NoLongerFits = "the materials no longer cover the whole batch";

    private enum Phase { Opening, Confirming, Running, Quitting, Closing, Settling, Ended }

    private readonly int count, yield, bagBefore;
    private readonly DateTime created;
    private Phase phase = Phase.Opening;
    private DateTime clickedAt, sentAt, progressAt, quitAt, quitTry, closeFirst, closeLast, settleFrom, cancelFirst, cancelLast;
    private bool clicked, sent, quitSent, quitLanded, cancelling;
    private int lastMade = -1, lastBag = -1;
    private string trouble = "";

    public QuickSynthesisBatch(int count, int yield, int bagBefore, DateTime now)
    {
        this.count = count;
        this.yield = Math.Max(1, yield);
        this.bagBefore = bagBefore;
        created = now;
    }

    /// <summary>The batch is past the point where materials go in: stopping it now must go through Quit.</summary>
    public bool Started => phase >= Phase.Running || sent;

    /// <summary>The Quick Synthesis button was clicked: its count dialog is this batch's.</summary>
    public bool Clicked => clicked;

    /// <summary>The Quit click went in (the button was there and enabled); until then <see cref="QuickAction.Quit"/> is asked again.</summary>
    public void QuitLanded() => quitLanded = true;

    /// <summary>Whole crafts the bags show since the batch began (never below 0 or above the batch).</summary>
    public int Counted() => lastBag < 0 ? 0 : Math.Clamp((lastBag - bagBefore) / yield, 0, count);

    /// <summary>The window's counter belongs to this batch (another size: values that aren't the counter, or a clamped count).</summary>
    private bool Finished(in QuickView v) => v.Size == count && v.Made >= v.Size;

    public QuickStep Next(in QuickView v)
    {
        if (v.Bag >= 0) lastBag = v.Bag;
        return phase switch
        {
            Phase.Opening => Opening(v),
            Phase.Confirming => Confirming(v),
            Phase.Running => Running(v),
            Phase.Quitting => Quitting(v),
            Phase.Closing => Closing(v),
            Phase.Settling => Settling(v),
            _ => new(QuickAction.Wait),
        };
    }

    private QuickStep Opening(in QuickView v)
    {
        // Not ours, and the crafting log can't work behind it: the player has a look.
        if (v.WindowOpen && !clicked) return End(QuickAction.Doubt, 0, "a Quick Synthesis window is already open");
        if (v.DialogOpen && !clicked) return End(QuickAction.Doubt, 0, "a Quick Synthesis count dialog is already open");
        if (v.DialogOpen)
        {
            phase = Phase.Confirming;
            return Confirming(v);
        }
        // After the click a stop still waits for the dialog, so it can be cancelled rather than left open.
        if (clicked)
            return v.Now - clickedAt > DialogLimit ? End(QuickAction.NotStarted, 0, v.Stop ? "stopped before Quick Synthesis started" : "the count dialog didn't open")
                : new(QuickAction.Wait);
        if (v.Stop) return End(QuickAction.NotStarted, 0, "stopped before Quick Synthesis started");
        if (!v.MaterialsFit) return End(QuickAction.NotStarted, 0, NoLongerFits);
        if (v.Busy)
            return v.Now - created > BusyLimit ? End(QuickAction.NotStarted, 0, "the scene stayed busy") : new(QuickAction.Wait);
        // The log can need a moment after a batch or a recipe change before its button is enabled.
        if (!v.NoteReady || !v.ButtonEnabled)
            return v.Now - created > ButtonGrace ? End(QuickAction.NotStarted, 0, "the Quick Synthesis button can't be clicked") : new(QuickAction.Wait);
        clicked = true;
        clickedAt = v.Now;
        return new(QuickAction.ClickQuickSynthesis);
    }

    private QuickStep Confirming(in QuickView v)
    {
        if (v.WindowOpen && sent)
        {
            phase = Phase.Running;
            progressAt = v.Now;
            return Running(v);
        }
        if (!sent)
        {
            if (v.WindowOpen) return End(QuickAction.Doubt, 0, "a Quick Synthesis window opened before the count went in");
            if (cancelling || v.Stop) return Cancel(v, "stopped before Quick Synthesis started");
            if (!v.MaterialsFit) return Cancel(v, NoLongerFits);
            if (!v.DialogOpen) return End(QuickAction.NotStarted, 0, "the count dialog closed");
            if (v.Busy)
                return v.Now - clickedAt > BusyLimit ? Cancel(v, "the scene stayed busy") : new(QuickAction.Wait);
            sent = true;
            sentAt = v.Now;
            return new(QuickAction.Confirm, count);
        }
        if (v.Now - sentAt <= WindowLimit) return new(QuickAction.Wait);
        // The window never came. Nothing used and nothing made: a normal craft; anything else needs a look.
        if (v.DialogOpen) return Cancel(v, "the Quick Synthesis window didn't open");
        if (lastBag == bagBefore && !v.MaterialsUsed) return End(QuickAction.NotStarted, 0, "the Quick Synthesis window didn't open");
        trouble = "the Quick Synthesis window didn't open, but the bags changed";
        return Settle(v);
    }

    /// <summary>
    /// The count dialog's Cancel, once a second for at most <see cref="CancelLimit"/>. Once it closes (or the limit passes)
    /// with no count sent, nothing started; with the count sent, the bags decide.
    /// </summary>
    private QuickStep Cancel(in QuickView v, string why)
    {
        if (!cancelling)
        {
            cancelling = true;
            cancelFirst = v.Now;
            cancelLast = DateTime.MinValue;
        }
        var limit = v.Now - cancelFirst > CancelLimit;
        if (!v.DialogOpen || limit)
        {
            // A dialog left open would block the normal craft behind it: the player has a look.
            if (!sent) return limit ? End(QuickAction.Doubt, 0, why + "; the count dialog didn't close") : End(QuickAction.NotStarted, 0, why);
            trouble = limit ? "the count dialog didn't close after the count went in" : why;
            return lastBag == bagBefore && !v.MaterialsUsed && !limit ? End(QuickAction.NotStarted, 0, why) : Settle(v);
        }
        if (v.Busy || v.Now - cancelLast < Retry) return new(QuickAction.Wait);
        cancelLast = v.Now;
        return new(QuickAction.CancelDialog);
    }

    private QuickStep Running(in QuickView v)
    {
        if (v.Made > lastMade || v.Bag >= 0 && v.Bag != lastBagSeen)
        {
            progressAt = v.Now;
            if (v.Made > lastMade) lastMade = v.Made;
            lastBagSeen = v.Bag;
        }
        if (!v.WindowOpen) return Settle(v);
        if (Finished(v)) return Close(v);
        var stalled = v.Now - progressAt > StallLimit;
        if (!v.Stop && !stalled && !v.HqMaterialsUsed) return new(QuickAction.Wait);
        // Quit goes in only while the scene is free; a scene that stays busy past twice the stall limit ends it as it is.
        if (v.Busy)
            return v.Now - progressAt > StallLimit * 2 ? End(QuickAction.Doubt, Counted(), "the scene stayed busy during Quick Synthesis") : new(QuickAction.Wait);
        return Quit(v, v.HqMaterialsUsed ? "HQ materials went into Quick Synthesis" : stalled ? "Quick Synthesis stopped making items" : "");
    }

    private int lastBagSeen = int.MinValue;

    private QuickStep Quit(in QuickView v, string why)
    {
        if (why.Length > 0) trouble = why;
        phase = Phase.Quitting;
        quitSent = true;
        quitAt = quitTry = v.Now;
        return new(QuickAction.Quit);
    }

    private QuickStep Quitting(in QuickView v)
    {
        if (v.Made > lastMade) lastMade = v.Made;
        if (!v.WindowOpen) return Settle(v);
        // The item under way finished and the window stays up with the result: close it.
        if (Finished(v) || v.Now - quitAt > QuitLimit) return Close(v);
        if (quitLanded || v.Busy || v.Now - quitTry < Retry) return new(QuickAction.Wait);
        quitTry = v.Now;
        return new(QuickAction.Quit);
    }

    private QuickStep Close(in QuickView v)
    {
        if (v.Made > lastMade) lastMade = v.Made;
        if (phase != Phase.Closing)
        {
            phase = Phase.Closing;
            closeFirst = v.Now;
            closeLast = DateTime.MinValue;
        }
        return Closing(v);
    }

    private QuickStep Closing(in QuickView v)
    {
        if (v.Made > lastMade) lastMade = v.Made;
        if (!v.WindowOpen) return Settle(v);
        if (v.Now - closeFirst > CloseLimit)
        {
            trouble = "the Quick Synthesis window didn't close";
            return End(QuickAction.Doubt, Counted(), trouble);
        }
        if (v.Busy || v.Now - closeLast < Retry) return new(QuickAction.Wait);
        closeLast = v.Now;
        return new(QuickAction.Close);
    }

    private QuickStep Settle(in QuickView v)
    {
        phase = Phase.Settling;
        settleFrom = v.Now;
        return new(QuickAction.Wait);
    }

    private QuickStep Settling(in QuickView v)
    {
        if (v.HqMaterialsUsed && trouble.Length == 0) trouble = "HQ materials went into Quick Synthesis";
        var waited = v.Now - settleFrom;
        if (waited < SettleMin) return new(QuickAction.Wait);
        var delta = lastBag < 0 ? -1 : lastBag - bagBefore;
        var expected = lastMade >= 0 ? lastMade * yield : -1;
        var agrees = delta >= 0 && delta % yield == 0 && delta / yield <= count && (expected < 0 ? delta == count * yield : delta == expected);
        if (!agrees && waited < SettleLimit) return new(QuickAction.Wait);
        if (!agrees)
            return End(QuickAction.Doubt, Counted(), trouble.Length > 0 ? trouble
                : $"the bags show {Math.Max(0, delta)} more, the window {lastMade} made of {count} (yield {yield})");
        if (trouble.Length > 0) return End(QuickAction.Doubt, Counted(), trouble);
        // Fewer than asked without a stop: some crafts failed, and their materials are gone.
        if (!quitSent && delta / yield < count) return End(QuickAction.Doubt, delta / yield, $"made {delta / yield} of {count}");
        return End(QuickAction.Done, delta / yield, "");
    }

    private QuickStep End(QuickAction action, int made, string why)
    {
        phase = Phase.Ended;
        return new(action, made, why);
    }
}
