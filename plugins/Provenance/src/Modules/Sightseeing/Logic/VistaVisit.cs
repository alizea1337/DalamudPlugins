using System;

namespace Provenance.Modules.Sightseeing.Logic;

/// <summary>What the game shows this frame, read fresh by the run.</summary>
/// <param name="Inside">The character stands in the vista's volume.</param>
/// <param name="Still">Not moving, not jumping, not casting.</param>
/// <param name="Busy">A cutscene, a zone change or a fight: nothing is pressed.</param>
/// <param name="Walking">Our navigation is moving the character.</param>
public readonly record struct VisitSeen(bool Recorded, bool Inside, bool Mounted, bool Still, bool Busy, bool WindowOpen,
    bool EmoteUsable, bool Walking, bool Seated);

public enum VisitDo { Wait, Walk, StepCloser, Dismount, Emote, StandUp }

public enum VisitEnd { None, Recorded, CantStand, EmoteRefused, NotRecorded }

/// <summary>
/// The last steps at a vista: stand inside its volume, get off the mount, hold still, use the emote, and let the game's own
/// log say whether it counted. The emote is public, so it is pressed at most twice (once, plus once more from closer), and
/// only from inside, still, with the window open and the game saying the emote can be used now. Every wait has a bound.
/// </summary>
public sealed class VistaVisit(bool seatEmote)
{
    public const int MostPresses = 2, MostWalks = 2;
    public static readonly TimeSpan StillFor = TimeSpan.FromSeconds(2), UsableWait = TimeSpan.FromSeconds(5),
        RecordWait = TimeSpan.FromSeconds(6), WalkLimit = TimeSpan.FromSeconds(30), WalkStart = TimeSpan.FromSeconds(1),
        DismountAgain = TimeSpan.FromSeconds(1.5), StandWait = TimeSpan.FromSeconds(3);

    private enum Phase { Ready, Walking, Verify, Standing }

    private Phase phase;
    private int presses, walks;
    private DateTime since, stillSince, refusedSince, dismountAt;

    public VisitEnd End { get; private set; }
    public bool Finished => End != VisitEnd.None;
    public bool Succeeded => End == VisitEnd.Recorded;
    public int Presses => presses;

    public VisitDo Next(VisitSeen s, DateTime now)
    {
        if (Finished) return VisitDo.Wait;
        if (stillSince == default) stillSince = now;
        if (s.Recorded && phase != Phase.Standing)
        {
            if (seatEmote && s.Seated && presses > 0)
            {
                phase = Phase.Standing;
                since = now;
                return VisitDo.StandUp;
            }
            return Finish(VisitEnd.Recorded);
        }
        switch (phase)
        {
            case Phase.Standing:
                return !s.Seated || now - since >= StandWait ? Finish(VisitEnd.Recorded) : VisitDo.Wait;
            case Phase.Walking:
                if (now - since < WalkStart || s.Walking && now - since < WalkLimit) return VisitDo.Wait;
                phase = Phase.Ready;
                Restart(now);
                break;
            case Phase.Verify:
                if (now - since < RecordWait) return VisitDo.Wait;
                if (presses >= MostPresses) return Finish(VisitEnd.NotRecorded);
                return Walk(now, VisitDo.StepCloser);
        }

        if (!s.Inside)
        {
            if (walks >= MostWalks) return Finish(VisitEnd.CantStand);
            return Walk(now, VisitDo.Walk);
        }
        if (s.Mounted)
        {
            Restart(now);
            if (now < dismountAt) return VisitDo.Wait;
            dismountAt = now + DismountAgain;
            return VisitDo.Dismount;
        }
        if (s.Busy || !s.Still || !s.WindowOpen || s.Walking)
        {
            Restart(now);
            return VisitDo.Wait;
        }
        if (now - stillSince < StillFor) return VisitDo.Wait;
        if (!s.EmoteUsable)
        {
            if (refusedSince == default) refusedSince = now;
            return now - refusedSince >= UsableWait ? Finish(VisitEnd.EmoteRefused) : VisitDo.Wait;
        }
        presses++;
        phase = Phase.Verify;
        since = now;
        return VisitDo.Emote;
    }

    private VisitDo Walk(DateTime now, VisitDo how)
    {
        walks++;
        phase = Phase.Walking;
        since = now;
        return how;
    }

    private void Restart(DateTime now)
    {
        stillSince = now;
        refusedSince = default;
    }

    private VisitDo Finish(VisitEnd end)
    {
        End = end;
        return VisitDo.Wait;
    }
}
