using System;

namespace Provenance.Modules.Sightseeing.Logic;

/// <summary>What the game shows this frame, read fresh by the run.</summary>
/// <param name="Inside">The character stands in the vista's volume.</param>
/// <param name="Still">Not moving, not jumping, not casting.</param>
/// <param name="Busy">A cutscene, a zone change or a fight: nothing is pressed.</param>
/// <param name="Walking">Our navigation is moving the character.</param>
public readonly record struct VisitSeen(bool Recorded, bool Inside, bool Mounted, bool Still, bool Busy, bool WindowOpen,
    bool EmoteUsable, bool Walking, bool Seated);

/// <summary>
/// <see cref="Walk"/> goes to the stand point; <see cref="StepCloser"/> to the middle of the volume, as far from every edge as
/// the spot allows (the second walk, and the walk before the second press).
/// </summary>
public enum VisitDo { Wait, Walk, StepCloser, Dismount, Emote, StandUp }

public enum VisitEnd { None, Recorded, CantStand, CantDismount, EmoteRefused, NotRecorded }

/// <summary>
/// The last steps at a vista: get off the mount, stand inside its volume, hold still, use the emote, and let the game's own
/// log say whether it counted. The emote is public, so it is pressed at most twice (once, plus once more from the middle),
/// and only from inside, still, standing, with the window open and the game saying the emote can be used now. A seat emote
/// is pressed once: pressed again while seated it stands the character up. Every wait has a bound. A second try at the same
/// vista (after a landing on the spot) starts with the presses the first already spent, so the allowance holds across both.
/// </summary>
public sealed class VistaVisit(bool seatEmote, int pressedBefore = 0)
{
    public const int MostWalks = 2, MostDismounts = 4, MostStandUps = 2;
    public static readonly TimeSpan StillFor = TimeSpan.FromSeconds(2), UsableWait = TimeSpan.FromSeconds(5),
        RecordWait = TimeSpan.FromSeconds(6), WalkLimit = TimeSpan.FromSeconds(30), WalkStart = TimeSpan.FromSeconds(1),
        DismountAgain = TimeSpan.FromSeconds(1.5), StandWait = TimeSpan.FromSeconds(3);

    private enum Phase { Ready, Walking, Verify, Standing }

    private Phase phase;
    private int presses = pressedBefore;
    private int walks, dismounts, standUps;
    private DateTime since, stillSince, refusedSince, dismountAt, standAt;
    private VisitEnd afterStanding;

    public int MostPresses => seatEmote ? 1 : 2;
    public VisitEnd End { get; private set; }
    public bool Finished => End != VisitEnd.None;
    public bool Succeeded => End == VisitEnd.Recorded;
    public int Presses => presses;

    public VisitDo Next(VisitSeen s, DateTime now)
    {
        if (Finished) return VisitDo.Wait;
        if (stillSince == default) stillSince = now;
        if (phase == Phase.Standing)
            return !s.Seated || now - since >= StandWait ? Finish(s.Recorded ? VisitEnd.Recorded : afterStanding) : VisitDo.Wait;
        if (s.Recorded) return presses > 0 && s.Seated ? StandThen(VisitEnd.Recorded, now) : Finish(VisitEnd.Recorded);
        switch (phase)
        {
            case Phase.Walking:
                if (now - since < WalkStart || s.Walking && now - since < WalkLimit) return VisitDo.Wait;
                phase = Phase.Ready;
                Restart(now);
                break;
            case Phase.Verify:
                if (now - since < RecordWait) return VisitDo.Wait;
                if (presses >= MostPresses) return s.Seated ? StandThen(VisitEnd.NotRecorded, now) : Finish(VisitEnd.NotRecorded);
                return Walk(now, VisitDo.StepCloser);
        }

        if (s.Mounted)
        {
            Restart(now);
            if (now < dismountAt) return VisitDo.Wait;
            if (dismounts >= MostDismounts) return Finish(VisitEnd.CantDismount);
            dismounts++;
            dismountAt = now + DismountAgain;
            return VisitDo.Dismount;
        }
        if (!s.Inside)
        {
            if (walks >= MostWalks) return Finish(VisitEnd.CantStand);
            return Walk(now, walks == 0 ? VisitDo.Walk : VisitDo.StepCloser);
        }
        if (s.Seated)
        {
            // Sat down by the player while waiting: the game refuses other emotes seated, so stand first, a bounded number of times.
            Restart(now);
            if (now < standAt) return VisitDo.Wait;
            if (standUps >= MostStandUps) return Finish(VisitEnd.EmoteRefused);
            standUps++;
            standAt = now + StandWait;
            return VisitDo.StandUp;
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
        if (presses >= MostPresses) return Finish(VisitEnd.NotRecorded);
        presses++;
        phase = Phase.Verify;
        since = now;
        return VisitDo.Emote;
    }

    private VisitDo StandThen(VisitEnd end, DateTime now)
    {
        phase = Phase.Standing;
        afterStanding = end;
        since = now;
        return VisitDo.StandUp;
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
