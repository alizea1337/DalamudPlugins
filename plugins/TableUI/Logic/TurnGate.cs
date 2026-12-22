namespace TableUI.Logic;

// Turn identity comes from game progress. Stages are ordered, so a call cannot be
// replayed if a popup flashes back after selection has already started.
internal sealed class TurnGate
{
    private long? turn;
    private long? current;
    private long? lastSent;
    private long since;
    private long? observation;
    private long stableSince;
    private bool manual, repeated;
    private bool attached;
    private long? missing;

    public bool Detached(bool present, long now)
    {
        if (present)
        {
            attached = true;
            missing = null;
            return false;
        }
        if (!attached) return false;
        missing ??= now;
        return now - missing >= 2000;
    }

    public bool Begin(long id)
    {
        if (turn != id)
        {
            turn = id;
            current = lastSent = null;
            manual = repeated = false;
        }
        return !manual;
    }

    public void HandOver() => manual = true;

    /// <summary>The player keeps the input back: its time starts anew afterwards. One already sent keeps its bound.</summary>
    public void Pause()
    {
        if (current != lastSent) current = null;
    }

    public bool Stalled(long now) => manual || current != null && now - since >= (current == lastSent ? 2500 : 6000);

    public bool Take(long stage, long now, bool available, long? snapshot = null)
    {
        if (stage < lastSent) manual = true;
        if (stage != current)
        {
            current = stage;
            stableSince = now;
            since = now;
        }
        if (observation != snapshot)
        {
            observation = snapshot;
            stableSince = now;
        }
        if (stage == lastSent || !available || now - stableSince < 400 || Stalled(now)) return false;
        lastSent = stage;
        since = now;
        return true;
    }

    /// <summary>Whether the input of <paramref name="stage"/>, sent a second ago and more, may go out a second time: once per turn, and within its bound.</summary>
    public bool Again(long stage, long now)
    {
        if (repeated || stage != current || stage != lastSent || now - since < 1000 || Stalled(now)) return false;
        return repeated = true;
    }
}
