namespace MitReminder.Logic;

// These signals belong to the plugin, never to the editable group profile.
internal sealed record Phase(string Id, string Origin, bool Checkpoint, Anchor[] Anchors);
internal readonly record struct Anchor(int AtMs, uint ActionId, uint DataId, int DurationMs,
    string Id = "", string Name = "", int SourceLine = 0, string Evidence = "", string? Variant = null);
internal readonly record struct BossCast(uint ActionId, uint DataId, uint ActorId, int ElapsedMs, int DurationMs);
internal readonly record struct Position(string Phase, int TimeMs, uint ActorId);

internal sealed class Timeline(Phase[] phases)
{
    private const int Horizon = 35000;
    private const int Tolerance = 2500;
    private int phaseIndex;
    private int lastIndex;
    private long? origin;
    private long? lastAnchor;
    private uint actor;
    private bool running;
    private bool knownPull;

    public void Begin(long now, bool late = false)
    {
        running = true;
        knownPull = !late;
        origin = late ? null : now;
        phaseIndex = lastIndex = -1;
        lastAnchor = null;
    }

    public void Stop()
    {
        running = false;
        LoseSync();
    }

    public void LoseSync()
    {
        lastAnchor = origin = null;
        knownPull = false;
    }

    public Position? Update(long now, ReadOnlySpan<BossCast> casts)
    {
        if (!running)
            return null;

        Match? candidate = null;
        foreach (var cast in casts)
        {
            if (cast.ActorId == 0 || cast.ElapsedMs < 0 || cast.ElapsedMs > cast.DurationMs)
                continue;
            var start = now - cast.ElapsedMs;
            var known = false;
            Match? found = null;
            for (int p = 0; p < phases.Length; p++)
            {
                var anchors = phases[p].Anchors;
                for (int i = 0; i < anchors.Length; i++)
                {
                    var anchor = anchors[i];
                    if (anchor.ActionId != cast.ActionId || anchor.DataId != cast.DataId)
                        continue;
                    known = true;
                    if (Math.Abs((long)anchor.DurationMs - cast.DurationMs) > 500 || !Allowed(p, i, start))
                        continue;
                    if (found != null || candidate != null)
                        return Reject();
                    found = new Match(p, i, start, cast.ActorId);
                }
            }

            if (known && found == null)
                return Reject();
            if (found != null)
                candidate = found;
        }

        if (candidate is { } next)
        {
            if (next.Phase == phaseIndex && next.Index == lastIndex)
            {
                // A cast can be visible on dozens of frames. It is still a single observation.
                if (lastAnchor == null || next.Actor != actor || Math.Abs(next.Start - lastAnchor.Value) > 500)
                    return Reject();
            }
            else
            {
                phaseIndex = next.Phase;
                lastIndex = next.Index;
                lastAnchor = next.Start;
                origin = next.Start - phases[phaseIndex].Anchors[lastIndex].AtMs;
                actor = next.Actor;
            }
        }

        return now - lastAnchor is >= 0 and <= Horizon
            ? new Position(phases[phaseIndex].Id, (int)(now - origin!.Value), actor) : null;
    }

    private bool Allowed(int p, int index, long start)
    {
        var phase = phases[p];
        var anchor = phase.Anchors[index];
        if (p < phaseIndex || (p == phaseIndex && index < lastIndex))
            return false;

        if (p == phaseIndex && origin is long zero)
            return Math.Abs(start - zero - anchor.AtMs) <= Tolerance;
        var opening = anchor.AtMs == phase.Anchors[0].AtMs;
        if (phaseIndex == -1 && knownPull)
            return phase.Checkpoint && opening && Math.Abs(start - origin!.Value - anchor.AtMs) <= Tolerance;

        if (phaseIndex >= 0 && p != phaseIndex)
        {
            if (p != phaseIndex + 1 || !opening)
                return false;
            // The final confirmed cast of the previous phase disambiguates a repeated opener.
            if (lastAnchor is long previous &&
                phases[phaseIndex].Anchors[lastIndex].AtMs == phases[phaseIndex].Anchors[^1].AtMs &&
                start - previous - anchor.AtMs is >= 0 and <= 180000)
                return true;
        }
        if (p == phaseIndex && index == lastIndex)
            return false;

        // On late entry there is no pull time to distinguish two occurrences of the same cast.
        foreach (var other in phases)
            foreach (var signal in other.Anchors)
                if (signal.DataId == anchor.DataId && signal.ActionId == anchor.ActionId &&
                    (phase != other || signal.AtMs != anchor.AtMs))
                    return false;
        return true;
    }

    private Position? Reject()
    {
        LoseSync();
        return null;
    }

    private readonly record struct Match(int Phase, int Index, long Start, uint Actor);
}
