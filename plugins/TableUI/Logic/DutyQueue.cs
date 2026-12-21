namespace TableUI.Logic;

/// <summary>What the Duty Finder shows of the entries: none ticked, exactly ours (and no roulette), or anything else.</summary>
internal enum Ticked { None, Only, Other }

/// <summary>One tick's reading of the game for a registration (framework thread).</summary>
internal readonly record struct DutyFinderView(bool SceneClear, bool Queued, bool Window, Ticked Selection, bool JoinReady);

internal enum QueueStep { Idle, Opening, Selecting, Joining, Confirming, Queued, Failed }
internal enum QueueProblem { None, Queued, GameBusy, NoWindow, OtherEntries, NotSelected, JoinUnavailable, NotQueued }
internal enum QueueAction { None, Open, Join }

/// <summary>
/// One registration through the game's Duty Finder: open it at the entry, check that the entry is the only one ticked,
/// press Join once, and wait for the queue. Every step has a bound; a failure leaves the window open for the player.
/// </summary>
internal sealed class Registration
{
    private const long SceneWait = 5000, WindowWait = 5000, Settle = 300, JoinWait = 3000, QueueWait = 8000;
    private long deadline, settled;
    public QueueStep Step { get; private set; }
    public QueueProblem Problem { get; private set; }
    public uint Row { get; private set; }
    public bool Working => Step is QueueStep.Opening or QueueStep.Selecting or QueueStep.Joining or QueueStep.Confirming;

    public void Start(uint row, long now)
    {
        Row = row;
        Problem = QueueProblem.None;
        Step = QueueStep.Opening;
        deadline = now + SceneWait;
    }

    public void Cancel()
    {
        Step = QueueStep.Idle;
        Problem = QueueProblem.None;
    }

    public QueueAction Tick(long now, DutyFinderView view)
    {
        switch (Step)
        {
            case QueueStep.Opening:
                if (view.Queued) return Fail(QueueProblem.Queued);
                // A request that waited past its bound (the game busy, ticking paused) is never carried out late.
                if (now > deadline) return Fail(QueueProblem.GameBusy);
                if (!view.SceneClear) return QueueAction.None;
                Step = QueueStep.Selecting;
                deadline = now + WindowWait;
                return QueueAction.Open;
            case QueueStep.Selecting:
                if (view.Queued) { Step = QueueStep.Queued; return QueueAction.None; }
                if (view.Window && view.Selection == Ticked.Only)
                {
                    Step = QueueStep.Joining;
                    settled = now + Settle;
                    deadline = now + JoinWait;
                    return QueueAction.None;
                }
                if (now <= deadline) return QueueAction.None;
                return Fail(!view.Window ? QueueProblem.NoWindow
                    : view.Selection == Ticked.Other ? QueueProblem.OtherEntries : QueueProblem.NotSelected);
            case QueueStep.Joining:
                if (view.Queued) { Step = QueueStep.Queued; return QueueAction.None; }
                if (!view.Window) return Fail(QueueProblem.NoWindow);
                if (view.Selection != Ticked.Only)
                    return Fail(view.Selection == Ticked.Other ? QueueProblem.OtherEntries : QueueProblem.NotSelected);
                if (now > deadline) return Fail(view.JoinReady ? QueueProblem.GameBusy : QueueProblem.JoinUnavailable);
                if (now >= settled && view.SceneClear && view.JoinReady)
                {
                    Step = QueueStep.Confirming;
                    deadline = now + QueueWait;
                    return QueueAction.Join;
                }
                return QueueAction.None;
            case QueueStep.Confirming:
                if (view.Queued) Step = QueueStep.Queued;
                else if (now > deadline) Fail(QueueProblem.NotQueued);
                return QueueAction.None;
            default:
                return QueueAction.None;
        }
    }

    private QueueAction Fail(QueueProblem problem)
    {
        Step = QueueStep.Failed;
        Problem = problem;
        return QueueAction.None;
    }
}

/// <summary>
/// "Queue again after each match": armed by a queue this plugin made, it asks once for a new registration when the
/// player is back from the match and nothing has been queued for three seconds. A queue that ends without a match
/// (the player left it or let the offer go) disarms it, as does a queue the player makes after the match, or turning
/// the setting off.
/// </summary>
internal sealed class Requeue
{
    private const long Quiet = 3000;
    private bool entered;
    private long quietSince = -1, busySince = -1;
    public bool Armed { get; private set; }
    public uint Row { get; private set; }

    public void Arm(uint row)
    {
        Armed = true;
        Row = row;
        entered = false;
        quietSince = busySince = -1;
    }

    public void Disarm() => Armed = false;

    /// <summary><paramref name="ready"/>: logged in, not loading, not at a table. True once: register again now.</summary>
    public bool Tick(long now, bool enabled, bool inMatch, bool queued, bool ready)
    {
        if (!Armed) return false;
        if (!enabled) { Armed = false; return false; }
        if (inMatch) { entered = true; quietSince = busySince = -1; return false; }
        if (!ready) { quietSince = busySince = -1; return false; }
        if (queued)
        {
            quietSince = -1;
            // After the match any lasting queue is someone else's (the player's own): stop. A duty state that lingers
            // for a moment after leaving is not one.
            if (!entered) return false;
            if (busySince < 0) busySince = now;
            else if (now - busySince >= Quiet) Armed = false;
            return false;
        }
        busySince = -1;
        if (quietSince < 0) { quietSince = now; return false; }
        if (now - quietSince < Quiet) return false;
        // Fires once; the next queue this plugin makes arms it again.
        Armed = false;
        return entered;
    }
}
