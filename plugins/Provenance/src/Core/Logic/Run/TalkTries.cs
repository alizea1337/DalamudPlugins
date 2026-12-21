using System;
using System.Collections.Generic;
using System.Numerics;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Run;

/// <summary>What to do about talking to an NPC or using an object now.</summary>
public enum TalkMove
{
    /// <summary>Click it.</summary>
    Click,
    /// <summary>Not now (a click a moment ago, a step under way).</summary>
    Wait,
    /// <summary>Step nearer to it first, to within <see cref="TalkDecision.Within"/> yalms of it (or as near as the ground reaches).</summary>
    Step,
    /// <summary>The step took too long: stop it, then go on from where the character stands.</summary>
    StopStep,
    /// <summary>The game won't let the character talk to it from anywhere the steps reached: <see cref="TalkDecision.Reason"/>.</summary>
    GiveUp,
}

/// <param name="NoSight">
/// Click without the game client's own sight line from the character to the target: once per target, after the client refused
/// for sight (or didn't take the click, with no word) from a spot the game's reach check calls in reach.
/// </param>
public readonly record struct TalkDecision(TalkMove Move, float Within = 0, string Reason = "", bool OtherSide = false, bool NoSight = false);

/// <summary>
/// Guards the clicks on an NPC or an object: at most one a second, and never again from the same spot once the game
/// said the character can't do it from there ("Unable to execute action from this location.", by its LogMessage id).
/// After such a refusal the character steps nearer (to the nearest ground to the target, or as near as the ground reaches),
/// then to another side of the target (<see cref="StepSpots"/>), at most <see cref="MaxSteps"/> steps, clicking again after each;
/// refused after the last, or the last step got nowhere, it gives up with the reason. A refusal of a click made on the mount
/// doesn't hold once the character is off it. One target at a time: another one starts afresh.
/// </summary>
public sealed class TalkTries
{
    /// <summary>LogMessage "Unable to execute action from this location."</summary>
    public const uint UnableFromHere = 1308;
    /// <summary>LogMessage "Too far away."</summary>
    public const uint TooFar = 1310;
    /// <summary>LogMessage "Target is too far above you." and "Target is too far below you."</summary>
    public const uint TooFarAbove = 1316, TooFarBelow = 1317;

    /// <summary>The game's refusals of an interaction for where the character stands.</summary>
    public static bool IsRefusal(uint logMessage) => logMessage is UnableFromHere or TooFar or TooFarAbove or TooFarBelow;

    /// <summary>Never more than one click this often.</summary>
    public static readonly TimeSpan Gap = TimeSpan.FromSeconds(1);
    /// <summary>A refusal this soon after a click is the answer to it.</summary>
    public static readonly TimeSpan AnswerWithin = TimeSpan.FromSeconds(2);
    /// <summary>A step gets this long, then it is stopped.</summary>
    public static readonly TimeSpan StepPatience = TimeSpan.FromSeconds(8);
    /// <summary>Within this of the spot a click was refused from is the same spot.</summary>
    public const float SameSpot = 0.3f;
    public const int MaxSteps = 2;
    /// <summary>How near each step goes (the ground may end before: the way's end is as near as it gets).</summary>
    private static readonly float[] StepWithin = { 1.2f, 0.6f };

    private ulong target;
    private readonly List<Vector3> refusedFrom = new();

    /// <summary>Every spot a click on the current target was refused from, the latest last.</summary>
    public IReadOnlyList<Vector3> RefusedFrom => refusedFrom;
    private DateTime clickedAt = DateTime.MinValue;
    private Vector3 clickedFrom;
    /// <summary>The last click went out with the character on its mount.</summary>
    private bool clickedMounted;
    private bool refused;
    private int steps;
    private bool mapStepRefunded;
    private bool stepping;
    private bool waitingForStepRoute;
    private DateTime stepSince;
    private Vector3 stepFrom;
    /// <summary>Given up on the current target: why, in plain words; null while not.</summary>
    private string? gaveUp;
    private DateTime gaveUpAt;
    private Vector3 gaveUpFrom;
    private bool gaveUpMounted;
    /// <summary>The last target a click without the sight check was spent on, and when: once per target in <see cref="BlindAgainAfter"/>.</summary>
    private (ulong Target, DateTime At)? lastBlind;
    /// <summary>A target gets one click without the sight check in this long, however often its tries start afresh.</summary>
    public static readonly TimeSpan BlindAgainAfter = TimeSpan.FromMinutes(2);
    /// <summary>The next click goes out without the sight check.</summary>
    private bool blindDue;
    /// <summary>The last click wasn't taken by the game, and no refusal was heard for it.</summary>
    private bool notTaken;

    /// <summary>Given up on a target holds this long, or until the character moves (the player may walk round the counter).</summary>
    public static readonly TimeSpan GiveUpFor = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Why the clicks on <paramref name="id"/> were given up on, with the character at <paramref name="me"/>; null when they weren't.
    /// A give-up for clicks made on the mount doesn't hold once the character is off it (<paramref name="mounted"/>).
    /// </summary>
    public string? GivenUp(ulong id, Vector3 me, DateTime now, bool mounted = false)
        => gaveUp != null && id == target && now - gaveUpAt < GiveUpFor && Vector3.Distance(me, gaveUpFrom) <= SameSpot
           && !(gaveUpMounted && !mounted) ? gaveUp : null;

    /// <param name="stepRunning">The navigation is still walking the step asked for.</param>
    /// <param name="stepFailure">Why the navigation couldn't make the step (stuck on a roof with no way down), or null.</param>
    /// <param name="stepLanding">
    /// The step flies and is landing (or about to): never stopped then, its trip's own limits bound it (stopped in the
    /// air, the mount comes down wherever it is); <see cref="StepPatience"/> counts from when it is down.
    /// </param>
    /// <param name="otherWalkRunning">Another movement request owns the walk. Leave it to its caller.</param>
    /// <param name="waitingForMap">The owned step is waiting for its route's map tiles.</param>
    /// <param name="pathfinding">The navigator is still working out the route.</param>
    /// <param name="stepMapExpired">The owned step ended because the navigator could not verify its map in time.</param>
    /// <param name="mounted">The character is on its mount now.</param>
    /// <param name="mayStep">The caller permits a walk nearer after a refused click.</param>
    /// <param name="clickBlind">
    /// The caller allows one click without the game client's sight check: an NPC or a crystal (never a gathering node), with the
    /// game's own reach check saying the character is in reach.
    /// </param>
    /// <param name="stepReachedSpot">
    /// The step ended on the map spot it was sent to: a click is due there even when the step was shorter than
    /// <see cref="SameSpot"/> (a spot a few tenths round a stall's corner).
    /// </param>
    public TalkDecision Next(DateTime now, ulong id, Vector3 me, bool stepRunning, string? stepFailure = null,
        bool stepLanding = false, bool otherWalkRunning = false, bool waitingForMap = false, bool pathfinding = false,
        bool stepMapExpired = false, bool mounted = false, bool stepReachedSpot = false, bool clickBlind = false, bool mayStep = true)
    {
        if (id != target) Start(id);
        // The game refused a click made from the mount, and the character has got off it since (the gatherer lands when opening from
        // the mount fails): that refusal says nothing about the spot on foot, so the clicks start afresh from here (0.35.3 report: the
        // click from the mount was refused, and once off it at the same spot no click went out again). The gap between clicks holds.
        if (clickedMounted && !mounted && !stepRunning && (refused || stepping || gaveUp != null))
        {
            var last = clickedAt;
            Start(id);
            clickedAt = last;
        }
        if (gaveUp != null)
        {
            if (GivenUp(id, me, now, mounted) is { } why) return new TalkDecision(TalkMove.GiveUp, Reason: why);
            Start(id);
        }
        if (otherWalkRunning && (stepping || refused))
        {
            var since = stepping ? stepSince : clickedAt;
            return now - since < StepPatience ? new TalkDecision(TalkMove.Wait)
                : Give(now, me, L("another trip is moving the character"));
        }
        if (stepping)
        {
            if (stepRunning && (waitingForMap || pathfinding || stepLanding))
            {
                waitingForStepRoute = waitingForMap || pathfinding;
                stepSince = now;
                return new TalkDecision(TalkMove.Wait);
            }
            if (waitingForStepRoute)
            {
                stepSince = now;
                waitingForStepRoute = false;
            }
            if (stepRunning)
                return now - stepSince < StepPatience ? new TalkDecision(TalkMove.Wait) : new TalkDecision(TalkMove.StopStep);
            stepping = false;
            if (stepMapExpired)
            {
                if (mapStepRefunded) return Give(now, me, stepFailure ?? L("the map for this route is still being checked"));
                mapStepRefunded = true;
                steps--;
                refused = false;
            }
            else if (stepReachedSpot) refused = false;
            else if (Vector3.Distance(me, stepFrom) <= SameSpot)
            {
                // Nowhere nearer on this side (the way ends where the character stands: a node set in a cliff face): another side
                // first, while a step is left.
                if (steps < MaxSteps) return StepFrom(now, me, mayStep);
                return Give(now, me, stepFailure is { Length: > 0 } why
                    ? L($"the game doesn't let the character do that from where it stands, and stepping nearer failed: {why}")
                    : L("the game doesn't let the character do that from where it stands, and there's no ground nearer to it"));
            }
        }
        var sameSpot = Vector3.Distance(me, clickedFrom) <= SameSpot;
        // The client's sight line is refused where the game's reach says yes, and not the same way twice from one spot (Engerrand's
        // saved spot, Ferreol at 1.9 yalms, the plaza below Ul'dah's aetheryte): one click without it before stepping round.
        if (clickBlind && !mounted && !clickedMounted && sameSpot && !blindDue && BlindLeft(id, now)
            && (refused && LastRefusal == UnableFromHere || !refused && notTaken))
        {
            blindDue = true;
            refused = false;
        }
        if (refused && sameSpot)
        {
            if (steps >= MaxSteps) return Give(now, me, EvenNearer);
            return StepFrom(now, me, mayStep);
        }
        refused = false;
        return now - clickedAt < Gap ? new TalkDecision(TalkMove.Wait) : new TalkDecision(TalkMove.Click, NoSight: blindDue && clickBlind && !mounted && sameSpot);
    }

    private bool BlindLeft(ulong id, DateTime now) => lastBlind is not { } last || last.Target != id || now - last.At >= BlindAgainAfter;

    /// <summary>
    /// The next step, from where the character stands: the first one nearer, the second one to another side of the target
    /// (<see cref="TalkDecision.OtherSide"/>, <see cref="StepSpots"/>).
    /// </summary>
    private TalkDecision StepFrom(DateTime now, Vector3 me, bool mayStep)
    {
        if (!mayStep) return Give(now, me, L("the game doesn't let the character do that from where it stands"));
        stepping = true;
        waitingForStepRoute = true;
        stepSince = now;
        stepFrom = me;
        var otherSide = steps > 0;
        return new TalkDecision(TalkMove.Step, StepWithin[steps++], OtherSide: otherSide);
    }

    /// <summary>A click went out (to <paramref name="id"/>, from <paramref name="me"/>, on the mount or not, <paramref name="noSight"/>: without the client's sight check).</summary>
    public void Clicked(DateTime now, ulong id, Vector3 me, bool mounted = false, bool noSight = false)
    {
        if (id != target) Start(id);
        clickedAt = now;
        clickedFrom = me;
        clickedMounted = mounted;
        refused = false;
        notTaken = false;
        blindDue = false;
        // The once-per-target click without the sight check is used up only when it really went out.
        if (noSight) lastBlind = (id, now);
    }

    /// <summary>The last click wasn't taken by the game (its answer was no); a refusal heard for it (<see cref="Seen"/>) explains it.</summary>
    public void NotTaken() => notTaken = true;

    /// <summary>A log message the game showed: a refusal right after a click is its answer.</summary>
    public void Seen(DateTime now, uint logMessage)
    {
        if (!IsRefusal(logMessage) || target == 0 || now - clickedAt > AnswerWithin) return;
        refused = true;
        // The click's answer was heard: not a click the game took without a word.
        notTaken = false;
        LastRefusal = logMessage;
        if (refusedFrom.Count == 0 || Vector3.Distance(refusedFrom[^1], clickedFrom) > SameSpot) refusedFrom.Add(clickedFrom);
        // The last try refused: given up now, so the caller can say why before its own count of tries runs out.
        if (steps >= MaxSteps) Give(now, clickedFrom, EvenNearer);
    }

    /// <summary>A visit ended while its step nearer was running. A step belonging to another target is left alone.</summary>
    public bool CancelStep(ulong id)
    {
        if (!stepping || target != id) return false;
        Start(id);
        return true;
    }

    /// <summary>The step nearer is over, whichever target it was for; false when none was running.</summary>
    public bool CancelStep() => stepping && CancelStep(target);

    private static string EvenNearer => L("the game doesn't let the character do that from where it stands, even after stepping nearer");

    /// <summary>The game's last refusal heard for a click (its LogMessage id), for the debug log; 0 when none yet.</summary>
    public uint LastRefusal { get; private set; }

    private void Start(ulong id)
    {
        target = id;
        clickedAt = DateTime.MinValue;
        clickedMounted = false;
        refusedFrom.Clear();
        refused = false;
        steps = 0;
        mapStepRefunded = false;
        stepping = false;
        waitingForStepRoute = false;
        gaveUp = null;
        blindDue = notTaken = false;
    }

    private TalkDecision Give(DateTime now, Vector3 me, string why)
    {
        gaveUp = why;
        gaveUpAt = now;
        gaveUpFrom = me;
        gaveUpMounted = clickedMounted;
        return new TalkDecision(TalkMove.GiveUp, Reason: why);
    }
}
