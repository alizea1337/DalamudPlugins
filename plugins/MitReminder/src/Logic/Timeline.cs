namespace MitReminder.Logic;

// These signals belong to the plugin, never to the editable group profile.
internal sealed record Phase(string Id, string Origin, bool Checkpoint, Anchor[] Anchors);
internal readonly record struct Anchor(int AtMs, uint ActionId, uint DataId, int DurationMs,
    string Id = "", string Name = "", int SourceLine = 0, string Evidence = "", string? Variant = null,
    int? EndMs = null, bool Secondary = false);
internal readonly record struct BossCast(uint ActionId, uint DataId, uint ActorId, int ElapsedMs, int DurationMs);
internal readonly record struct Position(string Phase, int TimeMs, uint ActorId);

internal sealed partial class Timeline(Phase[] phases, Hit[]? hits = null)
{
    private const int Horizon = 35000;
    internal const int Tolerance = 2500;
    private int phaseIndex;
    private int lastIndex;
    private long? origin;
    private long? lastAnchor;
    private long? corrected;
    private int referenceMs;
    private Match? previousCast;
    private long rejectedThrough;
    private uint actor;
    private bool running;
    private bool knownPull;
    private readonly HashSet<(uint Action, uint Base)> signals = phases.SelectMany(p => p.Anchors)
        .Select(a => (a.ActionId, a.DataId)).ToHashSet();

    public uint ActorBase => lastAnchor == null ? 0 : phases[phaseIndex].Anchors[lastIndex].DataId;
    public string? LastSignal { get; private set; }
    public bool FromAct { get; private set; }
    public (uint Action, uint Base) Signal { get; private set; }
    public int ReferenceMs => referenceMs;
    public (uint Action, string Reason)? Rejection { get; private set; }

    // Unknown actions from the tracked actor can contradict the cast we just accepted.
    public bool Relevant(BossCast cast) => lastAnchor != null && cast.ActorId == actor ||
        signals.Contains((cast.ActionId, cast.DataId));

    public void Begin(long now, bool late = false)
    {
        running = true;
        LastSignal = null;
        Signal = default;
        Rejection = null;
        knownPull = !late;
        origin = late ? null : now;
        phaseIndex = lastIndex = -1;
        lastAnchor = corrected = null;
        FromAct = false;
        previousCast = null;
        rejectedThrough = long.MinValue;
    }

    public void Stop()
    {
        running = false;
        LastSignal = null;
        LoseSync();
    }

    public void LoseSync()
    {
        lastAnchor = origin = corrected = null;
        Rejection = null;
        FromAct = false;
        previousCast = null;
        knownPull = false;
    }

    public Position? Update(long now, ReadOnlySpan<BossCast> casts, ReadOnlySpan<ActSignal> log = default)
    {
        if (!running)
            return null;

        Match? candidate = null;
        foreach (var cast in casts)
        {
            if (cast.ActorId == 0 || cast.ElapsedMs < 0 || cast.ElapsedMs > cast.DurationMs)
                continue;
            var start = now - cast.ElapsedMs;
            if (start <= rejectedThrough)
                continue;
            if (previousCast is { } older && older.Actor == cast.ActorId && Math.Abs(older.Start - start) <= 500)
            {
                var previous = phases[older.Phase].Anchors[older.Index];
                if (previous.ActionId == cast.ActionId && previous.DataId == cast.DataId &&
                    Math.Abs((long)previous.DurationMs - cast.DurationMs) <= 500)
                    continue;
            }
            if (lastAnchor is long prior && cast.ActorId == actor)
            {
                var previous = phases[phaseIndex].Anchors[lastIndex];
                if (start - prior < previous.DurationMs - 500 && cast.ActionId != previous.ActionId)
                    return Reject(now, cast.ActionId, "overlapping casts");
            }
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
                    if (p == phaseIndex && lastAnchor != null && actor != cast.ActorId &&
                        phases[phaseIndex].Anchors[lastIndex].DataId == cast.DataId)
                        return Reject(now, cast.ActionId, "source changed");
                    if (found != null)
                        return Reject(now, cast.ActionId, "ambiguous cast");
                    found = new Match(p, i, start, cast.ActorId);
                }
            }

            if (known && found == null)
                return Reject(now, cast.ActionId, "timing, duration or phase mismatch");
            if (found is not { } signal)
                continue;
            // A simultaneous second boss can confirm the occurrence but cannot set the target.
            if (phases[signal.Phase].Anchors[signal.Index].Secondary)
                continue;
            if (signal.Phase == phaseIndex && signal.Index == lastIndex)
            {
                // Many frames can observe the same cast, including while a second boss starts casting.
                if (lastAnchor == null || signal.Actor != actor || Math.Abs(signal.Start - lastAnchor.Value) > 500)
                    return Reject(now, cast.ActionId, "inconsistent repeat");
                if (FromAct && corrected == lastAnchor)
                    Accept(signal, false);
                continue;
            }
            if (candidate != null)
                return Reject(now, cast.ActionId, "multiple simultaneous casts");
            candidate = signal;
        }

        if (candidate is { } next)
            Accept(next, false);
        else if (!log.IsEmpty)
            ApplyLog(now, log);

        return now - corrected is >= 0 and <= Horizon
            ? new Position(phases[phaseIndex].Id, (int)(now - origin!.Value), actor) : null;
    }

    private void Accept(Match next, bool fromAct)
    {
        Rejection = null;
        if (next.Phase != phaseIndex || next.Index != lastIndex)
            previousCast = lastAnchor is long prior ? new Match(phaseIndex, lastIndex, prior, actor) : null;
        phaseIndex = next.Phase;
        lastIndex = next.Index;
        lastAnchor = corrected = next.Start;
        var anchor = phases[phaseIndex].Anchors[lastIndex];
        referenceMs = anchor.AtMs;
        origin = next.Start - referenceMs;
        LastSignal = anchor.Name;
        Signal = (anchor.ActionId, anchor.DataId);
        FromAct = fromAct;
        actor = next.Actor;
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
            // A missed opener can be recovered only near a known pull, in a valid starting phase.
            return phase.Checkpoint && anchor.AtMs - phase.Anchors[0].AtMs <= Horizon &&
                Math.Abs(start - origin!.Value - anchor.AtMs) <= Tolerance;

        if (phaseIndex >= 0 && p != phaseIndex && lastAnchor is long previous)
        {
            if (p != phaseIndex + 1)
                return false;
            long elapsed = start - previous;
            if (elapsed < anchor.AtMs)
                return false;
            // A phase transition has no exact duration. The previous phase can disambiguate
            // an opener only while its next occurrence is still physically impossible.
            if (opening && elapsed - anchor.AtMs <= 180000 &&
                phases[phaseIndex].Anchors[lastIndex].AtMs == phases[phaseIndex].Anchors[^1].AtMs)
            {
                foreach (var other in phase.Anchors)
                    if (other.ActionId == anchor.ActionId && other.DataId == anchor.DataId &&
                        other.AtMs > anchor.AtMs && other.AtMs <= elapsed + Tolerance)
                        return false;
                return true;
            }
        }
        if (p == phaseIndex && index == lastIndex)
            return false;

        // After losing sync a whole phase may have gone unseen. Like late entry, recovering
        // further ahead requires a unique live cast. Earlier phases remain excluded above.
        foreach (var other in phases)
            foreach (var signal in other.Anchors)
                if (signal.DataId == anchor.DataId && signal.ActionId == anchor.ActionId &&
                    (phase != other || signal.AtMs != anchor.AtMs))
                    return false;
        // Some phases list only the resolved action. A missing cast time there does not make
        // the earlier cast unique, e.g. Ravensbeak in UCOB P2 and P4.
        if (hits != null)
            foreach (var hit in hits)
                if (hit.Phase != phase.Id && hit.DataId == anchor.DataId &&
                    (hit.ActionId == anchor.ActionId || hit.Variants?.Contains(anchor.ActionId) == true))
                    return false;
        return true;
    }

    private Position? Reject(long now, uint action, string reason)
    {
        // A contradictory cast remains visible across frames. Loss of the origin must not
        // reclassify that same cast as unambiguous late entry on the next update.
        rejectedThrough = now + 500;
        LoseSync();
        Rejection = (action, reason);
        return null;
    }

    private readonly record struct Match(int Phase, int Index, long Start, uint Actor);
}
