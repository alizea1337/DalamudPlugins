using System;
using System.Numerics;
using Provenance.Core.Logic.Nav.Ground;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Nav.Move;

public sealed partial class Trip
{
    private enum CrossingStage { LineUp, Run, Leaving, Airborne }

    private CrossingStage crossing;
    private double lastRunFrame;
    private bool realigned, jumpRefused;
    private bool awaitFeet;
    /// <summary>Since when the character has been waited for to stand (<see cref="FeetLimit"/>).</summary>
    private double feetSince;
    /// <summary>A crossing went wrong, and its new way isn't there yet: the character has to go on standing until it is.</summary>
    private bool recovering;
    private bool replanOnLanding;
    /// <summary>How the character went at the ledge last (<see cref="LeftOutLedges"/>).</summary>
    private LedgeTerms terms;
    /// <summary>The ledges missed so far on the trip as its activity asked for it.</summary>
    public TripMisses Misses { get; internal set; } = new();
    private int shutDoors;
    /// <summary>The framework must read the character's actual feet state on this frame.</summary>
    public bool NeedsFooting => Phase == TripPhase.Crossing || Phase == TripPhase.Replanning && (awaitFeet || recovering)
        || ledgeTaken is { WalkOff: true } || ApproachingWalkOff && follower!.Next >= legs[leg].Drop;
    private const float RunwayWidth = 0.3f;
    private const float LandingRadius = 1.5f, LandingLevel = 0.6f;
    private const double CrossingLimit = 8, LeaveLimit = 0.75;
    private const double FeetLimit = 3;
    private const int MostShutDoors = 3;

    /// <summary>Standing, or in the water: a way can start there. (What the feet's state reads in the water isn't known, so it isn't asked.)</summary>
    private static bool OnItsFeet(TripSense s) => s.Swimming || s.Diving || s.MoveState == 0 && !s.Flying;

    /// <summary>Off the ground after a ledge: any way asked for before is void, and none is asked for until the character stands.</summary>
    internal bool FindingItsFeet => Phase == TripPhase.Replanning && awaitFeet;

    private bool LeavingLedge => Phase == TripPhase.Crossing && crossing is CrossingStage.Leaving or CrossingStage.Airborne
        || ledgeTaken is { WalkOff: true };
    private bool FlyingToLanding => Phase is TripPhase.TakeOff or TripPhase.Cruise or TripPhase.Land
                                   && legs[leg] is { Kind: LegKind.Fly, Land: true };

    internal bool DeferForLanding(TripRequest next)
    {
        var finishFlight = (next.PreciseEnd || replanOnLanding) && next.InAir && FlyingToLanding;
        if (!LeavingLedge && !awaitFeet && !finishFlight) return false;
        request = next;
        finalArrive = Arrival(next.Range);
        replanOnLanding = true;
        return true;
    }

    private bool ReplanFromLedge(double now)
    {
        if (mapChangedDuringTransfer) ReplanAfterMapChange(now);
        else if (replanOnLanding || awaitFeet) Enter(TripPhase.Replanning, now);
        else return false;
        return true;
    }

    /// <summary>If the game refused a ledge jump, stop moving before the character can run off without jumping.</summary>
    public TripOrder JumpRefused(double now)
    {
        if (Phase != TripPhase.Crossing || crossing != CrossingStage.Leaving || legs[leg].Crossing is not { Kind: LinkKind.Jump } link) return TripOrder.Still();
        if (jumpRefused) return MissedCrossing(link, now, L("The game did not allow the jump at the ledge."), observed: false);
        jumpRefused = true;
        crossing = CrossingStage.Run;
        lastRunFrame = double.NaN;
        return TripOrder.Still();
    }

    private void BeginCrossing(double now)
    {
        crossing = CrossingStage.LineUp;
        jumpRefused = realigned = false;
        lastRunFrame = double.NaN;
        Enter(TripPhase.Crossing, now);
    }

    private TripOrder CrossLedge(TripSense s, Vector3 before)
    {
        Hold(s.Time);
        var left = crossing is CrossingStage.Leaving or CrossingStage.Airborne;
        // In the water: down, wherever that is.
        if (left && (s.Swimming || s.Diving))
        {
            crossing = CrossingStage.Airborne;
            s = s with { MoveState = 0 };
        }
        // Once it has left the ledge, a fight or the water changes nothing about having to land first.
        if (s.Flying || s.MoveState > 5 || !left && (s.InCombat || s.Diving))
        {
            Fail(s.InCombat ? L("A fight started at the ledge.") : s.Flying || s.Diving
                ? L("The character left the ground route at the ledge.") : L("Could not tell whether the character was on the ground at the ledge."),
                retryable: true);
            return TripOrder.Still();
        }
        var link = legs[leg].Crossing!.Value;
        var heading = Heading.Of(link.To - link.From);
        var direction = Heading.Direction(heading);
        var key = s.Mounted && link.Kind == LinkKind.Jump ? link.From - direction * JumpSettings.MountedKeyLead : link.From;
        var along = Vector3.Dot(s.Position - key, direction);

        if (left)
        {
            if (s.Time - phaseSince > CrossingLimit) return MissedCrossing(link, s.Time, L("Taking the ledge took too long."));
            // State 1 is the crouch. The probe saw 2 when stepping off, 3 rising, 4 falling, 5 landing.
            if (s.MoveState is >= 2 and <= 5) crossing = CrossingStage.Airborne;
            if (s.MoveState == 0 && crossing == CrossingStage.Airborne)
            {
                if (Across(s.Position, link.To) > LandingRadius || MathF.Abs(s.Position.Y - link.To.Y) > LandingLevel)
                    return MissedCrossing(link, s.Time, L($"Came down away from the landing spot at {NavText.Where(link.To)}."));
                DownFromLedge(link, s.Time);
                LedgeOutcome(mapChangedDuringTransfer || replanOnLanding ? "landed on the planned floor, then a new way from there" : "landed on the planned floor");
                if (!ReplanFromLedge(s.Time)) NextLeg(s.Time);
                return TripOrder.Still();
            }
            // A drop walked against without getting over it is seen to fail; a jump that never rose, the game didn't do.
            if (crossing == CrossingStage.Leaving && s.Time - triedAt > LeaveLimit)
                return MissedCrossing(link, s.Time, L("The character did not leave the ledge."), observed: link.Kind == LinkKind.Drop && !s.Busy);
            // Stop pushing forward once above the landing, including a mount arriving there before its feet come down.
            var forward = Vector3.Dot(link.To - s.Position, direction) > 0.1f;
            if (link.Kind == LinkKind.Jump && s.MoveState == 0 && along >= 0.3f) forward = false;
            // Below both ends already: it can't come down there any more. (A jump up starts below its landing and needs the push from the press on.)
            if (s.Position.Y < MathF.Min(link.From.Y, link.To.Y) - LandingLevel) forward = false;
            return new TripOrder(forward, heading, 0, TripPress.None, false);
        }

        if (s.MoveState != 0)
        {
            // A manual jump need not include any movement-key input. We did not ask the character to leave the ground.
            Note = L("The character left the ground before the planned crossing.");
            WaitForCrossingGround(s.Time);
            return TripOrder.Still();
        }
        if (s.Mounted && !link.MountedSafe)
        {
            var press = Try(s, 3, TripPress.Dismount);
            if (press == null || s.Time - phaseSince > CrossingLimit)
                return MissedCrossing(link, s.Time, L("Couldn't get off the mount for the ledge."), observed: false);
            return TripOrder.Still(press.Value);
        }
        // Got off the mount for it: the crossing's own time starts now.
        if (tries > 0) (tries, phaseSince) = (0, s.Time);
        terms = LedgeTerms.Of(s);
        // Missed this way before: the way was worked out while the character went otherwise (mounted, or with Sprint, which ran out).
        if (Misses.LeftOut.Has(link.Id, link.From, terms)) return TurnBack(link, s.Time);
        if (s.Time - phaseSince > CrossingLimit) return MissedCrossing(link, s.Time, L("Taking the ledge took too long."), observed: !s.Occupied);
        if (MathF.Abs(s.Position.Y - key.Y) > LandingLevel)
            return MissedCrossing(link, s.Time, L("The take-off point is on a different level."));
        if (s.Occupied || jumpRefused && s.Time - triedAt < 0.25) return TripOrder.Still();
        var side = Across(s.Position, key + direction * along);
        if (crossing == CrossingStage.LineUp)
        {
            // A path can arrive from the side. Finish it before stepping back along the checked strip.
            var start = key - direction * JumpSettings.RunUp;
            if (Across(s.Position, start) > RunwayWidth)
            {
                var target = side > RunwayWidth ? link.From : start;
                return new TripOrder(true, Heading.Of(target - s.Position), 0, TripPress.None, false);
            }
            crossing = CrossingStage.Run;
        }
        if (jumpRefused && (side > RunwayWidth || along > 0.101f))
        {
            crossing = CrossingStage.LineUp;
            return TripOrder.Still();
        }
        if (side > RunwayWidth) return MissedCrossing(link, s.Time, L("Moved aside from the take-off point."), observed: false);
        if (link.Kind == LinkKind.Jump && along > 0.101f)
        {
            // A long frame missed the take-off window. Step back on the checked strip and line up once more.
            if (!realigned && along < JumpSettings.PressBeforeLip - 0.15f)
            {
                realigned = true;
                crossing = CrossingStage.LineUp;
                lastRunFrame = double.NaN;
                return TripOrder.Still();
            }
            return MissedCrossing(link, s.Time, L("Missed the moment to jump from the ledge."), observed: false);
        }
        // From is 0.7 y before the lip. At 30 fps a mount can pass the entire 0.2 y key window in one frame.
        // Press on the last safe approach frame if another stride like the one just observed would miss it.
        var step = Vector3.Dot(s.Position - before, direction);
        var early = link.Kind == LinkKind.Jump && s.Time - lastRunFrame is > 0 and <= 0.1
                    && along >= (s.Mounted ? -0.3f : -0.18f) && along + step > 0.101f;
        lastRunFrame = s.Time;
        if (along < -0.101f && !early) return new TripOrder(true, Heading.Of(key - s.Position), 0, TripPress.None, false);
        crossing = CrossingStage.Leaving;
        triedAt = s.Time;
        LeftLedge(s.Time);
        TookLedge($"{(link.Kind == LinkKind.Jump ? "jump" : "drop")} {link.Id}", link.From, link.To, s);
        return new TripOrder(true, heading, 0, link.Kind == LinkKind.Jump ? TripPress.Jump : TripPress.None, false);
    }

    private void WaitForCrossingGround(double now)
    {
        awaitFeet = recovering = true;
        Enter(TripPhase.Replanning, now);
        Misses.Recovering = true;
    }

    private TripOrder TurnBack(GroundLink link, double now)
    {
        Misses.LeftOut.FailedUnseen(link.Id, link.From);
        ledgeLines.Enqueue($"{link.Kind} {link.Id} at {NavText.Where(link.From)} was missed {terms} before on this trip: not taken again");
        WaitForCrossingGround(now);
        return TripOrder.Still();
    }

    /// <summary>What the trip's next ways leave out after this.</summary>
    private void LeaveOut(string what, uint? link, Vector3 at, bool observed)
    {
        if (observed) Misses.LeftOut.Missed(link, at, terms);
        var after = observed ? $"left out {terms} for the rest of this trip"
            : Misses.LeftOut.FailedUnseen(link, at) ? "failed unseen twice, left out for the rest of this trip" : "no miss was seen, so it may be tried once more";
        // It goes into the line of a ledge that was taken; one never taken has none.
        if (ledgeTaken is { } taken) ledgeTaken = taken with { After = $", {after}" };
        else ledgeLines.Enqueue($"{what} at {NavText.Where(at)}: {after}");
    }

    private TripOrder MissedCrossing(GroundLink link, double now, string why, bool observed = true)
    {
        if (link.Kind != LinkKind.Door) LeaveOut($"{link.Kind} {link.Id}", link.Id, link.From, observed);
        Note = why;
        var door = link.Kind == LinkKind.Door;
        if (!door) Misses.Miss(observed);
        var stops = door ? ++shutDoors >= MostShutDoors : Misses.TooMany;
        LedgeOutcome($"missed: {why} ({(stops ? "the trip stops" : "a new way from where it is")})");
        if (!stops) WaitForCrossingGround(now);
        else if (door) Fail(why);
        else FailAfterMisses(why);
        return TripOrder.Still() with { Rejected = link, ObservedCrossingFailure = observed };
    }

    private void FailAfterMisses(string why) => Fail(Misses.Seen >= TripMisses.Most
        ? L($"{why} That was the third jump, drop or ledge missed on this trip, so it stopped.")
        : L($"{why} Four take-offs came to nothing on this trip, so it stopped."));

    /// <summary>Time spent on getting over missed ledges; ends the trip once that took too long in all.</summary>
    private bool RecoveryRanOut(double seconds)
    {
        Misses.Passed(seconds);
        if (!Misses.TooLong) return false;
        Fail(L("Finding a new way after missed jumps, drops or ledges took over a minute, so the trip stopped."));
        return true;
    }
}
