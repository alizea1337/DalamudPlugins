using System;
using System.Collections.Generic;
using System.Numerics;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Links;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>Where a trip stands.</summary>
public enum TripPhase : byte
{
    /// <summary>The way is being worked out.</summary>
    Planning,
    Mount,
    TakeOff,
    /// <summary>Flying (or diving) along a flown leg.</summary>
    Cruise,
    /// <summary>Over the end of a flown leg: bringing the mount down.</summary>
    Land,
    /// <summary>Walking or riding along a leg on the ground.</summary>
    Walk,
    /// <summary>At a link's holder: the game side takes the link (talk, menu, Yes/No, the ride), the trip waits for its word.</summary>
    Link,
    /// <summary>Stuck: a short step to the side before a new path.</summary>
    StepAside,
    /// <summary>Waiting for the new path after the step aside.</summary>
    Replanning,
    Done,
    Failed,
    /// <summary>Running up to a ledge, leaving it, or waiting for a confirmed landing.</summary>
    Crossing,
    Door,
}

/// <summary>A game action the trip wants pressed this frame.</summary>
public enum TripPress : byte { None, Mount, Jump, Dismount, Sprint }

/// <summary>What the game side reads each frame for the trip.</summary>
/// <param name="Facing">The character's rotation.</param>
/// <param name="Busy">An action other than jumping (mounting, a cast) blocks input.</param>
/// <param name="Swimming">Swimming (on the mount or not): the speed there isn't the riding speed.</param>
/// <param name="SprintReady">The game would take a press of Sprint now (off its recast, allowed here); false when it can't tell.</param>
/// <param name="Sprinting">Sprint's own status is on the character.</param>
/// <param name="Jogging">Jog's status is on the character (<see cref="TripTimeModel.Jogging"/>).</param>
public readonly record struct TripSense(double Time, Vector3 Position, float Facing, bool Mounted, bool Flying, bool Diving, bool Busy,
    bool MayLearn = true, byte MoveState = 0, bool InCombat = false, bool? DoorOpen = null, bool Jumping = false, bool? ManualTakeOff = null,
    bool Swimming = false, bool SprintReady = false, bool Sprinting = false, bool Jogging = false)
{
    public bool Occupied => Busy || Jumping;

    // The client's FlyingControlType UInt entry (game 2026.11.25) has default 0, minimum 0 and maximum 1.
    // https://dalamud.dev/api/Dalamud.Game.Config/Enums/UiControlOption/#flyingcontroltype
    // Square Enix names Auto as the default in the 3.0 patch notes, under Taking Flight.
    // https://na.finalfantasyxiv.com/lodestone/topics/detail/464263b3ce6026cdf98a49bf8f98c204c6199e5a
    // The mapping to the take-off menu is unconfirmed in game. Only the delayed ground fallback uses this hint.
    public static bool? ReadManualTakeOff(uint? value) => value switch { 0 => false, 1 => true, _ => null };
}

/// <summary>What the trip wants this frame: move along a heading (and pitch, in the air or under water), and maybe an action.</summary>
/// <param name="Replan">Work the way out again from where the character is, and hand it to <see cref="Trip.Planned"/>.</param>
/// <param name="Take">
/// Take this link now (the game side does it, and says how it went: <see cref="Trip.LinkTaken"/> or
/// <see cref="Trip.LinkFailed"/>); null on every other frame.
/// </param>
/// <param name="Creep">
/// The input is a creep, pushed only <see cref="Trip.CreepInput"/> of the way (a stick barely tilted): the game turns a character only
/// while it is given movement input, so a turn on the spot is a slow creep along the way the character is to face (<see cref="Trip"/>).
/// </param>
/// <param name="Lift">
/// A straight climb or dive in the air: only up or down is put in, no push along the heading, which would carry the mount off the
/// corner it climbs to (a quarter of a second at full push takes it more than a yalm across, and it then turns back for it).
/// </param>
public readonly record struct TripOrder(bool Move, float Heading, float Pitch, TripPress Press, bool Replan, NavLink? Take = null,
    GroundLink? Rejected = null, bool ObservedCrossingFailure = false, bool Creep = false, bool Lift = false)
{
    public static TripOrder Still(TripPress press = TripPress.None) => new(false, 0, 0, press, false);
}

/// <summary>Whether the map says one walks straight to within a yalm of the point, for naming a closed gate.</summary>
public delegate bool OpenAhead(Vector3 from, Vector3 to);

/// <summary>Whether the ground goes straight on to the point itself: which way to step aside, and how far.</summary>
public delegate bool GroundTo(Vector3 from, Vector3 to);

/// <summary>
/// One trip, as a bounded sequence: mount (when the plan says so), take off, cruise, land, walk, leg by leg. Every step
/// has a time limit and is tried once more before the trip fails with a plain reason, except mounting for a leg on the
/// ground, which goes on on foot instead. At a link (a lift, a shard …) the trip gets off the mount and hands the link to
/// the game side, waiting for its word (bounded on its own); a link that fails is left out of one new way, and a second
/// failure ends the trip with its reason. Steering is smooth (<see cref="Steering"/>), with a short pause at a sharp
/// corner on foot and an arrival spot that varies a little within the trip's range. The stuck guard
/// (<see cref="StuckGuard"/>) judges the walking and flying: stuck once, a step aside and a new path; again before it got
/// well further on, on the ground a step to the other side as well, and then a reason.
/// The whole trip has a time limit from its length. It is done within its range of the goal itself, or at the way's end
/// when the goal is out of reach (<see cref="ShortBy"/> says by how much). Pure: the game side senses, presses and steers.
/// </summary>
public sealed partial class Trip
{
    /// <summary>Working out the way (each part of it bounded on its own) ends after this at the latest.</summary>
    public static readonly TimeSpan PlanLimit = TimeSpan.FromSeconds(38);
    /// <summary>
    /// Taking one link ends after this at the latest: the take's own bound with all its waits (<see cref="LinkTake.Longest"/>:
    /// another question left up, a scene at the far end), and a while for loading screens, which the game ends. Its time
    /// is held out of the trip's own time limit, as a talk's is.
    /// </summary>
    public static readonly TimeSpan LinkLimit = TimeSpan.FromSeconds(LinkTake.Longest + LoadingAllowance);
    /// <summary>Loading screens while a link is taken: not counted by the take, allowed this long in all.</summary>
    private const double LoadingAllowance = 60;
    /// <summary>Each try of mounting, taking off and landing gets this long; there are two tries.</summary>
    private const double MountTry = 5, TakeOffTry = 3, LandTry = 4;
    /// <summary>No cast this long after pressing Mount: the game lost the press (seen right after a teleport within the zone).</summary>
    private const double MountLost = 1;
    /// <summary>At a link, a busy character (getting off the mount) is waited for this long at most; then the link is handed over anyway.</summary>
    private const double LinkBusyWait = 10;
    private const int Tries = 2;
    /// <summary>A second jump this long into a take-off try (the first may only hop).</summary>
    private const double SecondJump = 1.2;
    private const double AirborneRetryInterval = 0.12;
    private const int AirbornePressLimit = 2;
    /// <summary>
    /// A forward take-off keeps moving this long after its second jump while the game reports the ground (move state 0) and not yet the
    /// flight: the take-off traces show about 0.3 s of it, the mount let go of in the middle of its take-off. A trial value.
    /// </summary>
    private const double FollowUpMoves = 0.5;
    private const double StepAsideFor = 1.2;
    /// <summary>A step aside with less room than this (yalms) on the map isn't made.</summary>
    private const float AsideLeast = 0.6f;
    /// <summary>With this much room the step goes to the side drawn, however much more the other one has.</summary>
    private const float AsideEnough = 1.8f;
    /// <summary>Each shorter step tried is this share of the one before.</summary>
    private const float AsideShorter = 0.9f;
    /// <summary>
    /// With the room for it a step aside ends this far (yalms) short of where the map's ground does: a way worked out from right at an edge
    /// runs along it, and cuts its first corner over it.
    /// </summary>
    private const float AsideClear = 0.4f;
    /// <summary>
    /// The step to the other side is cut short like that only as far as it still gets this far (yalms) beyond where the last one began: from
    /// the middle of a crate a yalm across to past its side, and a little for the stride it may stop short.
    /// </summary>
    private const float AsideBeyond = 0.9f;
    /// <summary>A walk leg followed this long while the mount flies (or the character dives) is worked out again from there.</summary>
    private const double WalkInAirFor = 1.0;
    /// <summary>A trip worked out again this many times in a row for a walk leg in the air ends: the ways keep coming back on the ground.</summary>
    private const int WalkInAirReplans = 3;
    /// <summary>A corner sharper than this, on foot, earns a short pause.</summary>
    private const float SharpCorner = 100f * MathF.PI / 180f;
    private const double PauseShortest = 0.15, PauseLongest = 0.4;
    /// <summary>A ridden corner turned standing ends once the character really faces this close to the way on.</summary>
    private const float RiddenFacing = 8f * MathF.PI / 180f;
    /// <summary>
    /// A turn on the spot (before a forward take-off, at a ridden corner turned standing) is a creep: the game turns a character only
    /// while it gets movement input, so standing still it never comes round. The input is pushed this far (of 1, a stick barely tilted),
    /// towards the way to face, until the character really faces it. A starting value: how the game moves a character at this push
    /// (a slow walk, as a barely tilted stick does) is unconfirmed in game; a creep that turns nothing ends at its bound.
    /// </summary>
    public const float CreepInput = 0.1f;
    /// <summary>A creep's input points at most this far off the way the character faces (never behind it: no backing up).</summary>
    private const float CreepLead = 90f * MathF.PI / 180f;
    /// <summary>A creep ends after this long, or once this far from where it began (across), facing the way or not.</summary>
    private const double CreepMost = 1.5;
    internal const float CreepFarthest = 0.75f;
    /// <summary>A frame longer than this in the middle of a ridden curve drops the curve (<see cref="Following"/>).</summary>
    private const double CurveHitch = 0.15;

    /// <summary>Six updates in 400 ms can include a 72 ms frame, plus one tick for rounding.</summary>
    internal const double LongestRidingFrame = .072 + 1d / TimeSpan.TicksPerSecond;
    /// <summary>Allow one late stride when entering a joined turn, even on an otherwise fast ride.</summary>
    internal const float LateStrideSeconds = .1f;
    /// <summary>A leg that isn't the last ends within this; a flight that lands, within <see cref="LandArrive"/>.</summary>
    private const float LegArrive = 0.8f, LandArrive = 2f;
    /// <summary>Put down by a link further than this from where the next leg starts: the rest is worked out again.</summary>
    private const float LandedOff = 5f;
    /// <summary>
    /// A flight that lands is brought down once the character is this near its spot, across: the game brings the mount
    /// straight down (a dive steered at the spot swings past it, the flight's turns being gradual).
    /// </summary>
    private const float LandOver = 1f;
    /// <summary>
    /// The same for a trip that lands on its goal itself (<see cref="TripRequest.LandOnGoal"/>: a vista on a plank about two yalms
    /// wide): the mount comes straight down, so this near the middle keeps it on the plank.
    /// </summary>
    private const float LandOnGoalOver = 0.4f;
    /// <summary>Down within this across of the spot is down on it, for such a trip (the trip's own reach, as Travel arrives).</summary>
    internal const float LandOnGoalNear = 1f;
    /// <summary>Getting back over the spot gets this long; then the mount is brought down where it is.</summary>
    private const double LandSettle = 6;
    /// <summary>
    /// The mount counts as still coming down while it dropped this much (yalms) within the last <see cref="StillAfter"/> seconds: the
    /// presses having run out then is no refusal yet. At most <see cref="LandLongest"/> seconds in all from the start of the landing.
    /// </summary>
    private const float Descending = 0.05f;
    private const double StillAfter = 1, LandLongest = 30;
    /// <summary>
    /// Down on the ground at most this far across and this far above or below the spot is down on it; further, the
    /// character came down elsewhere (drifted onto a roof or a ledge beside it) and the way on is worked out again.
    /// </summary>
    private const float LandedNear = 2.5f, LandedLevel = 1.2f;
    private const int MostLandedAway = 2;
    /// <summary>
    /// The last leg ends within the trip's range of the goal (on the way's last stretch), or this near the way's end: where
    /// the goal itself is out of reach (behind a counter), that end is as close as the map gets and is walked to.
    /// </summary>
    internal const float EndArrive = 0.5f;
    /// <summary>After a close miss of a varied end or one short of the goal, turn back at reduced input within this distance.</summary>
    private const float SpotCorrectionRange = 3f;
    /// <summary>The rise check applies within this horizontal distance of the mapped opening.</summary>
    private const float SurfaceBeside = 2.5f;
    private const double SurfaceLimit = 2;
    private double? surfacingSince;
    /// <summary>The trip's time limit: this, plus three times the time its length takes at <see cref="SlowSpeed"/>.</summary>
    private const double BaseLimit = 30, SlowSpeed = 5, LongestLimit = 900;
    /// <summary>Steepest pitch while also travelling towards a corner horizontally.</summary>
    private const float SteepestPitch = 80f * MathF.PI / 180f;
    /// <summary>Hover until facing this close to the route or landing spot.</summary>
    private const float FlightFacing = 25f * MathF.PI / 180f;
    private static readonly float MinFlightAlignment = MathF.Cos(FlightFacing);
    /// <summary>A mount held to turn in the air (beyond <see cref="FlightFacing"/>) sets off again only once it faces its way this closely.</summary>
    private const float FlightResume = 15f * MathF.PI / 180f;
    private static readonly float MinResumeAlignment = MathF.Cos(FlightResume);
    /// <summary>The map is asked whether the way straight on is open this far ahead.</summary>
    private const float OpenAheadDistance = 3f;

    private TripRequest request;
    private readonly Random rng;
    private readonly OpenAhead? openAhead;
    private readonly GroundTo? groundTo;
    private readonly Solid? solid;
    private readonly StuckGuard groundGuard = new(StuckLimits.OnFoot);
    private double groundObservableSince;
    /// <summary>The last step aside on the ground, and whether a way that is shut was seen before it: no headway over the whole window, not only a push.</summary>
    private (Vector3 Position, float Heading, bool Shut)? observedRecovery;
    private bool asideIssued;
    private readonly StuckGuard airGuard = new(StuckLimits.Flying);
    private float finalArrive;
    private IReadOnlyList<TripLeg> legs = Array.Empty<TripLeg>();
    private int leg;
    private PathFollower? follower;
    private Steering? steering;
    /// <summary>The last frame's order in flight, held turning towards a corner included; null when it stood or wasn't flying (<see cref="Steer"/>).</summary>
    private TripOrder? flown;
    private bool steeringInAir;
    private double phaseSince;
    private double planSince = double.NaN;
    private double deadline = double.MaxValue;
    private int tries;
    private bool mountOrJumpPending;
    /// <summary>The character was seen busy (casting, mounting) since Mount was last pressed; the one free repeat of a lost press is used up.</summary>
    private bool mountCast, mountRepeated;
    private double triedAt;
    private enum Hop { None, Pressed, Crouching, Airborne, FollowUpIssued }
    private Hop hop;
    /// <summary>When the jump in the air was pressed that is waiting for the flight (NaN: none, refused, or come down again).</summary>
    private double followedUpAt = double.NaN;
    /// <summary>A forward take-off's creep round to face its way has begun, and is over (<see cref="FaceRamp"/>).</summary>
    private bool rampTurning, rampFaced;
    /// <summary>The way a forward take-off's creep turns round (+1 or -1; 0: none, the map showed no ground for it).</summary>
    private int rampSide;
    /// <summary>The way the character faced when the creep under way began, and the last creep's debug-log line (<see cref="EndCreep"/>).</summary>
    private float creepFacing;
    private string? creepLine;
    /// <summary>Where the creep under way began (<see cref="Creep"/>), and when (NaN: none under way at a ridden corner).</summary>
    private Vector3 creepFrom;
    private double creepSince = double.NaN;
    /// <summary>The last flight order held the mount to turn towards its corner (<see cref="FlightResume"/>).</summary>
    private bool flightHeld;
    /// <summary>The last frame's order was a lift (<see cref="FlyOnFromLift"/>).</summary>
    private bool lifting;
    /// <summary>The last frame's order was a creep.</summary>
    private bool crept;
    private double shortStepSince = double.NaN;
    private int shortStepCorner;
    private float shortStepGap;
    private int airbornePresses;
    private double nextAirbornePress;
    private double pauseUntil;
    private bool turningStanding;
    /// <summary>The corner turned standing is pinned: turned without a creep (<see cref="SteerToCorner"/>).</summary>
    private bool standingPinned;
    /// <summary>How far off the way the character was when the creep at a ridden corner began.</summary>
    private float creepBeside;
    /// <summary>The standing turn under way follows a long frame that dropped a curve (<see cref="CurveHitch"/>).</summary>
    private bool afterHitch;
    /// <summary>The eased curve a ridden sharp corner is being turned on (null: none under way).</summary>
    private RiddenCurve? curve;
    /// <summary>
    /// The mount's speed on the ground as the frames show it; until it has moved, the riding speed the plan was made with (the
    /// speed book's for this character and zone, once measured), else the starting value.
    /// </summary>
    private float rideSpeed = TripTimeModel.StartingRideSpeed;
    private bool rideSpeedSeen;
    private float asideHeading;
    /// <summary>Where the step aside began, and how far it may go: as far as the map has ground for it (no limit but its time in the air, or with no map to ask).</summary>
    private Vector3 asideFrom;
    private float asideLength;
    /// <summary>How far short of where the map's ground ends the step aside is to stay.</summary>
    private float asideClear;
    /// <summary>The character has stood on the map's ground during this step aside.</summary>
    private bool asideOnGround;
    /// <summary>How long the step aside under way may take.</summary>
    private double asideFor;
    /// <summary>
    /// The side the last step aside on the ground didn't take, with where it began and the way the trip was headed (null: none, taken since,
    /// or the trip got past that place).
    /// </summary>
    private (Vector3 From, float Heading, float Side)? otherSide;
    /// <summary>
    /// The way the character was sent along at full push in the last frame, and since when and for how many frames without a break or a jump
    /// in the heading (null: it wasn't: a pause, a creep).
    /// </summary>
    private (float Heading, double Since, int Frames)? sent;
    /// <summary>
    /// The character has stood on the map's ground since it set off, landed or came off a link. Before that (it sets off from behind a counter)
    /// nothing can push it off that ground.
    /// </summary>
    private bool beenOnTheMap;
    /// <summary>
    /// The trip before stopped at an edge here (<see cref="AtAnEdge"/>), perhaps already off the map's ground: a push over the brink counts
    /// from the start.
    /// </summary>
    internal bool FromAnEdge { init => fromAnEdge = value; }
    private bool fromAnEdge;
    /// <summary>Something pushed the character aside, and it isn't back on the way yet (<see cref="PushedOffTheMap"/>).</summary>
    private bool pushedAside;
    /// <summary>The new ways worked out because the old one led off the map from where a push had left the character.</summary>
    private int pushedWays;
    /// <summary>Since when a walk leg has been followed in the air or under water (NaN: it isn't).</summary>
    private double walkInAirSince = double.NaN;
    private int walkInAirReplans;
    private Vector3 previous;
    private bool hasPrevious;
    // While the old legs still steer, keep the reason to retry if they end before a new route is accepted.
    private static string AwaitingRetarget => L("The route to the new destination was not ready in time.");
    private (string Reason, bool NeedsMap)? unfinishedRetarget;
    internal bool FollowingPreviousRoute => unfinishedRetarget.HasValue;
    /// <summary>The time of the last frame seen (ticked or waited).</summary>
    private double lastSeen = double.NaN;
    /// <summary>A link failed and a way without it was asked for: a second failure ends the trip.</summary>
    private bool linkReplanned;
    /// <summary>Times a link put the character down away from where the way went on (each a new way, at most <see cref="MostLandedOff"/>).</summary>
    private int landedOff;
    private const int MostLandedOff = 2;
    /// <summary>Times a flight came down away from its spot (each a new way, at most <see cref="MostLandedAway"/>).</summary>
    private int landedAway;
    /// <summary>Came down away from its spot: the way on from there is being worked out.</summary>
    private bool downElsewhere;
    /// <summary>
    /// The landing the game wouldn't set the mount down on (null: none so far): the trip works out a way to land elsewhere once, and a
    /// second refusal ends it (<see cref="TripVariation.RefusedLanding"/>).
    /// </summary>
    private Vector3? refusedLanding;
    /// <summary>
    /// A landing the game refused an earlier trip to the same place (null: none): only kept away from (<see cref="TripVariation.RefusedBefore"/>);
    /// this trip's own refusals still get their re-plan and are the only ones it names.
    /// </summary>
    private readonly Vector3? refusedBefore;
    /// <summary>
    /// Landings near the goal the game refused on earlier days, from the persisted store, and the last trip's second one (null: none):
    /// kept away from like <see cref="refusedBefore"/>.
    /// </summary>
    private readonly IReadOnlyList<Vector3>? refusedKnown;
    /// <summary>Still up after a refused landing: the way to land elsewhere is being worked out.</summary>
    private bool upAfterRefusal;
    /// <summary>The lowest the mount has been while landing, and when it last got lower (NaN: not landing yet).</summary>
    private float descentLow = float.NaN;
    private double descentAt = double.NaN;

    /// <summary>The landing the game wouldn't set the mount down on this trip (null: none): the driver hands it to its next trip to the same place.</summary>
    internal Vector3? RefusedLanding => refusedLanding;
    /// <summary>
    /// The second landing refused, which ended the trip (null: none, or one so near the first that it is the same place refused once more:
    /// one bad moment there must not count twice in <see cref="RefusedLandings"/>).
    /// </summary>
    internal Vector3? RefusedAgain { get; private set; }
    /// <summary>The time real time was last counted up to (<see cref="Clock"/>), and whether the character was mounted then.</summary>
    private double clockAt = double.NaN;
    private bool clockMounted;

    /// <summary>
    /// Bringing the character down: a flight that lands lies ahead (mounting and taking off for it included) or is
    /// under way, or the way on is being worked out after coming down away from its spot. Nothing else should stop or
    /// cut into the trip then: stopped in the air, the mount comes down wherever it is. Not while working out a first
    /// way, nor walking after the landing.
    /// </summary>
    public bool Landing
    {
        get
        {
            if (Over) return false;
            if (Phase == TripPhase.Replanning) return downElsewhere || upAfterRefusal || awaitFeet;
            if (Phase == TripPhase.Planning) return false;
            for (var i = leg; i < legs.Count; i++)
                if (legs[i] is { Kind: LegKind.Fly, Land: true } or { Kind: LegKind.Crossing }) return true;
            return false;
        }
    }

    /// <summary>
    /// Walking to the varied spot its way ends at (<see cref="EndSpot"/>), for the goal it was planned for: the caller lets the trip
    /// finish there instead of stopping it at the edge of its own range, which the spot lies inside of.
    /// </summary>
    public bool ToEndSpot => !Over && endSpot != null && ReferenceEquals(endSpotFor, request);

    /// <param name="seed">
    /// The trip's seed: for the small variations of the movement (the wander, pauses, where it stops) and, as
    /// <see cref="Variation"/>, for every plan of the trip.
    /// </param>
    /// <param name="openAhead">Null: never said.</param>
    /// <param name="exact">Exact mode was on when the trip was asked for (it keeps it to the end).</param>
    /// <param name="asidesBefore">
    /// The steps aside earlier trips took (a retry after one got stuck): exact mode goes on taking them left and right by
    /// turns, so a retry doesn't step into the same wall.
    /// </param>
    /// <param name="refusedBefore">A landing the game refused an earlier trip to the same place (null: none): no plan comes down near it.</param>
    /// <param name="refusedKnown">Landings near the goal the game refused on earlier days, and the last trip's second one (null: none): no plan comes down near them.</param>
    /// <param name="groundTo">Null: never asked, a step aside is taken blind.</param>
    /// <param name="solid">Null: never asked, where the map's ground ends there is an edge.</param>
    public Trip(TripRequest request, int seed, OpenAhead? openAhead, bool exact = false, int asidesBefore = 0,
        Vector3? refusedBefore = null, IReadOnlyList<Vector3>? refusedKnown = null, GroundTo? groundTo = null, Solid? solid = null)
    {
        this.solid = solid;
        this.refusedKnown = refusedKnown;
        this.groundTo = groundTo;
        asides = this.asidesBefore = asidesBefore;
        this.refusedBefore = refusedBefore;
        this.request = request;
        variation = new TripVariation(seed, exact);
        rng = new Random(seed);
        this.openAhead = openAhead;
        finalArrive = Arrival(request.Range);
    }

    /// <summary>
    /// Varies ordinary arrivals within the trip's range (in exact mode always the middle of that band). A measured
    /// standing position uses its requested radius.
    /// </summary>
    private float Arrival(float range)
    {
        if (request.PreciseEnd) return range;
        var share = variation.Exact ? (ArrivalLeast + ArrivalMost) / 2 : ArrivalLeast + (ArrivalMost - ArrivalLeast) * (float)rng.NextDouble();
        return MathF.Max(0.5f, range * share);
    }

    /// <summary>An ordinary arrival stops between these shares of the trip's range.</summary>
    private const float ArrivalLeast = 0.65f, ArrivalMost = 0.9f;

    public TripPhase Phase { get; private set; } = TripPhase.Planning;

    public bool Over => Phase is TripPhase.Done or TripPhase.Failed;

    /// <summary>Why the trip failed (null while it hasn't).</summary>
    public string? Failure { get; private set; }
    /// <summary>Only a grounded, observed guard failure after its recovery is evidence for future searches.</summary>
    public (StuckCause Cause, float Heading)? GroundFailure { get; private set; }

    /// <summary>The failure passes (the map round there is still being built): asking again shortly may work.</summary>
    public bool FailureRetryable { get; private set; }
    internal bool FailureNeedsMap { get; private set; }
    /// <summary>The trip failed on the planner's answer from the map (<see cref="TripPlan.MapAnswer"/>).</summary>
    public bool FailureMapAnswer { get; private set; }
    internal bool FlightOnlyRefusal { get; private set; }
    internal bool GoalOffGround { get; private set; }
    /// <summary>A link failed, and the trip has no way without it since.</summary>
    internal bool FailedAtLink { get; private set; }

    /// <summary>A plain word on a choice made on the way (the ground for a failed flight map, on foot for a mount that didn't come).</summary>
    public string Note { get; private set; } = "";

    /// <summary>The trip's time limit in seconds from when its way was found (known once it has been).</summary>
    public double TimeLimit { get; private set; }

    public TripRequest Request => request;

    /// <summary>
    /// The seed and exact mode every plan of this trip is made with (a re-plan or a new goal keeps them), the side its bows
    /// went to (kept for the whole trip), and the kind of way chosen, which a re-plan for a map change or a new goal keeps
    /// where it can. A re-plan after getting stuck chooses afresh and takes the best (<see cref="TripVariation.TakeBest"/>):
    /// being stuck is evidence against the way taken.
    /// </summary>
    public TripVariation Variation => variation with
    {
        Keep = stuckReplan ? null : PassedThrough() ? Plain(Chosen) : Chosen, Through = stuckReplan || PassedThrough() ? null : through,
        TakeBest = stuckReplan, SkipShortcuts = HasOwnSnag || ZoneSnagAt.HasValue, BowSide = bowSide, Raise = raise,
        RaisedBy = RaisedNow(), EndSpot = endSpot, Landing = landing, BlockedEnd = blockedEnd, BlockedLanding = blockedLanding,
        RefusedLanding = refusedLanding, RefusedBefore = refusedBefore, RefusedKnown = refusedKnown,
    };

    /// <summary>
    /// Whether the second way's point is behind the trip, measured along the way it follows (the corner nearest the point passed, or a later
    /// leg): from there on its way is the plain way from where it is, and a re-plan keeps the plain kind. Measured along the way, not by how
    /// far the point lies from the goal, so a way that bends round in a U still goes through its point.
    /// </summary>
    private bool PassedThrough()
    {
        if (through == null || Chosen is not { } chosen || !RouteChoice.IsSecond(chosen)) return false;
        if (throughPassed) return true;
        if (throughAt is not { } at) return false;
        return leg > at.Leg || leg == at.Leg && follower != null && follower.Next > at.Corner;
    }

    /// <summary>The plain kind of a second way (the ground for the second ground, the flight for the second flight); any other as it is.</summary>
    private static RouteKind? Plain(RouteKind? kind) => kind switch
    {
        RouteKind.SecondGround => RouteKind.Ground,
        RouteKind.SecondFlight => RouteKind.Flight,
        _ => kind,
    };

    /// <summary>The leg and corner of <paramref name="legs"/> nearest <paramref name="point"/> (walks and flights only), or null.</summary>
    private static (int Leg, int Corner)? Nearest(IReadOnlyList<TripLeg> legs, Vector3 point)
    {
        (int, int)? best = null;
        var least = float.MaxValue;
        for (var l = 0; l < legs.Count; l++)
        {
            if (legs[l].Kind is not (LegKind.Walk or LegKind.Fly)) continue;
            for (var c = 0; c < legs[l].Points.Count; c++)
            {
                var d = Vector3.DistanceSquared(legs[l].Points[c], point);
                if (d >= least) continue;
                least = d;
                best = (l, c);
            }
        }
        return best;
    }

    /// <summary>
    /// How far the mount cruises above the flight map's line where it is now (the raise of the flight being flown there, null when
    /// not cruising a raised flight): a re-plan from here starts its own raise at that height.
    /// </summary>
    private float? RaisedNow()
    {
        if (Phase != TripPhase.Cruise || !hasPrevious || follower is not { Flying: true } f || leg >= legs.Count || legs[leg].Raised is not { } lifts
            || lifts.Count != f.Points.Count) return null;
        var i = Math.Clamp(f.Next, 1, f.Points.Count - 1);
        var (a, b) = (f.Points[i - 1], f.Points[i]);
        var ab = b - a;
        var t = ab.LengthSquared() < 1e-6f ? 1 : Math.Clamp(Vector3.Dot(previous - a, ab) / ab.LengthSquared(), 0f, 1f);
        return lifts[i - 1] + (lifts[i] - lifts[i - 1]) * t;
    }
    /// <summary>The varied spot the trip's way ends at (null: none), kept for re-plans while it lies inside the goal's range.</summary>
    private Vector3? endSpot;
    /// <summary>The point the second way the trip chose passes through (null: none), kept for re-plans that keep it.</summary>
    private Vector3? through;
    /// <summary>Where on the legs being followed the second way passes its point (the leg, and the corner nearest the point); null: not on them.</summary>
    private (int Leg, int Corner)? throughAt;
    /// <summary>The trip has gone past the second way's point (or a re-plan found the plain way from here to be that way): it is behind.</summary>
    private bool throughPassed;
    /// <summary>The varied spot the trip got stuck on the way to (null: none): no later plan ends near it.</summary>
    private Vector3? blockedEnd;
    /// <summary>The drawn landing the trip had when it got stuck (null: none): no later plan draws a landing near it.</summary>
    private Vector3? blockedLanding;
    /// <summary>The landing a plan drew among several (null: none yet), kept for re-plans while it still works.</summary>
    private Vector3? landing;
    /// <summary>The request the way to <see cref="endSpot"/> was planned for: a new goal meanwhile stops the way as before.</summary>
    private TripRequest? endSpotFor;
    /// <summary>The side the trip's first bowed plan bowed to (null before): the line doesn't switch sides on a re-plan.</summary>
    private int? bowSide;
    /// <summary>How much higher the trip's first plan with a long flight cruises (null before): kept for every re-plan.</summary>
    private float? raise;
    private readonly TripVariation variation;
    /// <summary>The re-plan under way follows getting stuck, with or without a step aside.</summary>
    private bool stuckReplan;
    // Only a later trip uses the zone timer. This trip gets one detour, even
    // if the target keeps moving or the next map update takes over a minute.
    internal double? ShortcutSnagAt { get; private set; }
    internal bool HasOwnSnag => ShortcutSnagAt.HasValue;
    internal double? ZoneSnagAt { get; set; }
    private bool asideForShortcut;
    internal bool SteppingOffShortcut => Phase == TripPhase.StepAside && asideForShortcut;
    internal bool WaitingForTransfer { get; private set; }
    private bool mountDeclined;
    /// <summary>The trip rode out of a shut-in place to fly on from there: without a mount the rest is walked.</summary>
    private bool rodeOut;
    private bool ClimbingRamp => Phase == TripPhase.Cruise && legs[leg].Ramp is { } ramp && follower?.Next == ramp.End;
    /// <summary>The steps aside so far (with those of earlier trips handed in): exact mode takes them left and right by turns.</summary>
    internal int Asides => asides;
    private int asides;
    private readonly int asidesBefore;

    /// <summary>This trip stepped aside itself (not only an earlier trip to the same goal whose count it carries on).</summary>
    internal bool SteppedAside => asides > asidesBefore;
    internal bool NoHeadway { get; private set; }
    /// <summary>It stopped because something pushed the character towards an edge.</summary>
    internal bool AtAnEdge { get; private set; }
    internal bool TakeOffRefused { get; private set; }
    internal bool LandingRefused { get; private set; }

    /// <summary>
    /// The kind of way the trip took: its first plan's, or the one a re-plan after getting stuck took (null until a way is
    /// planned).
    /// </summary>
    public RouteKind? Chosen { get; private set; }
    internal RoutePlanWindow InitialPlanWindow { get; private set; }
    // At the old endpoint a follow-up may still be waiting for tiles or already running.
    private bool queryQueued;
    private TripRequest? releasedQuery;
    internal bool QueryPending => queryQueued || releasedQuery != null;
    internal bool WaitingForReplanMap => HasOwnSnag && Phase == TripPhase.Replanning && queryQueued;
    internal bool SearchRunning => releasedQuery != null;

    internal void QueueQuery() => queryQueued = true;

    internal void CheckShortcutTime(double now)
    {
        if (ZoneSnagAt is { } at && !TripDriver.RecentSnag(at, now)) ZoneSnagAt = null;
    }

    internal TripRequest ReleaseQuery(double now)
    {
        ArrivalWindow = null;
        // A map wait can use up the rest of the minute before a plan starts.
        CheckShortcutTime(now);
        // A search released after the old route ended starts here, at rest.
        if (Phase == TripPhase.Replanning) unfinishedRetarget = null;
        queryQueued = false;
        releasedQuery = request;
        return request;
    }

    internal void CancelQuery()
    {
        // A replacement may have the same destination. It still needs its own
        // identity so the abandoned worker cannot publish into the new search.
        if (ReferenceEquals(releasedQuery, request)) request = request with { };
        CompleteQuery();
    }

    private void CompleteQuery()
    {
        queryQueued = false;
        releasedQuery = null;
    }

    // Keep the caller's travel mode for matching later requests. Only the
    // actual searches must respect a failed mount for the rest of this trip.
    internal TripRequest Departing(TripRequest goal, Vector3 from, bool mounted, bool flying, bool diving)
        => goal with { From = from, Mounted = mounted, Flying = flying, Diving = diving,
            MayMount = goal.MayMount && !mountDeclined, MayFly = goal.MayFly && !GroundAfterLaunch };

    // Keep the map wait and any restrictions from a retry, but plan to the
    // latest goal before releasing the query under that goal's identity.
    internal TripRequest MapDestination(TripRequest original)
        => (SearchRunning && !ReferenceEquals(releasedQuery, request)
            || HasOwnSnag && (queryQueued || Phase == TripPhase.StepAside && !asideForShortcut))
            ? request with { MayFly = request.MayFly && original.MayFly, WalkOff = request.WalkOff && original.WalkOff,
                WalkOffMissed = request.WalkOffMissed || original.WalkOffMissed }
            : original;

    internal bool OwnsQuery(TripRequest owner) => !WaitingForTransfer
        && (ReferenceEquals(owner, request) || (Phase == TripPhase.Planning || HasOwnSnag) && ReferenceEquals(owner, releasedQuery));

    internal void UpdatePlanningRequest(TripRequest updated, RoutePlanWindow? window = null)
    {
        if (window.HasValue) InitialPlanWindow = window.Value;
        var rangeChanged = request.Range != updated.Range || request.PreciseEnd != updated.PreciseEnd;
        request = updated;
        if (rangeChanged) finalArrive = Arrival(request.Range);
    }

    /// <summary>
    /// How far the way's end lies from the goal when the goal is out of the trip's reach (by the planner's own rule,
    /// <see cref="TripPlanner.GetsThere"/>; 0: the way gets there). A flight that lands is planned to land there.
    /// </summary>
    public float ShortBy { get; private set; }

    /// <summary>Where the planned way ends (the goal, or the nearest point to it the map reaches).</summary>
    public Vector3? WayEnd => legs.Count > 0 ? legs[^1].Points[^1] : null;

    /// <summary>The legs planned (the last plan).</summary>
    public IReadOnlyList<TripLeg> Legs => legs;

    /// <summary>The leg being followed.</summary>
    public int Leg => leg;

    /// <summary>How long the first way should have taken, per kind (null until a way is planned).</summary>
    public TripSeconds? Estimate { get; private set; }

    /// <summary>
    /// The real time so far, per kind (a copy): each stretch between two frames counted under the phase it was in, and
    /// the frames held by a talk or a wait on their own (the mount's own cast counts as mounting).
    /// </summary>
    public TripSeconds Real => real.Copy();
    private readonly TripSeconds real = new();

    /// <summary>The ways the trip was given (the first, and each new one after a step aside, a new goal or a map change).</summary>
    public int Ways { get; private set; }

    /// <summary>The estimate beside the real time, per kind and in total, and how the trip ended, for the debug log at its end.</summary>
    public string TimesLine => TripSeconds.Line(Estimate, real, Ways, Ended, airStands.Text);
    private readonly AirStands airStands = new();

    /// <summary>How the trip ended (null while it hasn't): arrived, failed by itself, stopped from outside or replaced by a new trip.</summary>
    public TripEnd? Ended => Phase == TripPhase.Done ? TripEnd.Arrived : Phase == TripPhase.Failed ? stoppedAs ?? TripEnd.Failed : null;
    private TripEnd? stoppedAs;

    /// <summary>Working the way out starts now.</summary>
    public void Begin(double now, double? shortcutSnagAt = null)
    {
        ShortcutSnagAt = shortcutSnagAt;
        Phase = TripPhase.Planning;
        clockAt = now;
        planSince = now;
        InitialPlanWindow = new RoutePlanWindow(now, request.MapWaitSeconds);
    }

    private bool walkingToLaunch, triedLaunch;
    private double launchWalkLimit = 6;

    /// <summary>
    /// How long a walk to open ground may take: six seconds for a short straight one, more for a longer way round (at a slow
    /// walking pace, plus room to line up at its end).
    /// </summary>
    internal static double LaunchWalkLimit(IReadOnlyList<Vector3> points)
    {
        var length = 0f;
        for (var i = 1; i < points.Count; i++) length += Vector3.Distance(points[i - 1], points[i]);
        return Math.Max(6, length / 4f + 3);
    }
    internal bool GroundAfterLaunch { get; private set; }

    // Called only after the actual departure ray failed. Never detour for a local move or
    // a mid-trip replan. The point must have dry, direct ground both ways and open sky.
    internal TripPlan? LaunchApproach(TripRequest start, Func<Vector3, Vector3?> open)
        => LaunchWalk(start, from => open(from) is { } spot ? [from, spot] : null);

    /// <summary>As <see cref="LaunchApproach"/>, along a way of several corners (round a tent to open ground).</summary>
    internal TripPlan? LaunchWalk(TripRequest start, Func<Vector3, IReadOnlyList<Vector3>?> way)
    {
        if (Phase != TripPhase.Planning || triedLaunch || !start.MayMount || !start.MayFly
            || start.InAir || start.PreciseEnd || Vector3.Distance(start.From, start.To) <= TripPlanner.RideFrom + start.Range
            || way(start.From) is not { Count: >= 2 } walk) return null;
        var points = new List<Vector3>(walk);
        points[0] = start.From;
        return new TripPlan([new TripLeg(LegKind.Walk, points)], false, "", null) { WalkToLaunch = true };
    }

    /// <summary>The last answer to <see cref="Planned"/> found no way to the goal's new place, and the way under way was kept, as it ends in reach of it.</summary>
    internal bool KeptItsWay { get; private set; }

    /// <summary>The way is worked out (first, or again after a step aside).</summary>
    public void Planned(TripPlan plan, double now)
    {
        KeptItsWay = false;
        var pending = QueryPending;
        CompleteQuery();
        if (Over || planPredatesMapChange) return;
        Clock(now);
        // A new way to a moving target can finish on the thread pool while we are mid-jump.
        // Start a fresh search from the landing rather than steering to its old ground path in the air.
        if (LeavingLedge || awaitFeet || replanOnLanding && (FlyingToLanding || Phase == TripPhase.Replanning && !pending))
        {
            replanOnLanding = true;
            return;
        }
        mapChangedDuringTransfer = false;
        replanOnLanding = false;
        if (plan.Failure != null)
        {
            if (unfinishedRetarget.HasValue && plan.Retryable && Phase is not (TripPhase.Planning or TripPhase.Replanning))
            {
                unfinishedRetarget = (plan.Failure, plan.NeedsTiles);
                return;
            }
            // No way to the goal's new place, but the one under way still ends within reach of it: nothing to give up for.
            if (unfinishedRetarget.HasValue && !plan.Retryable && !HasOwnSnag && Phase is not (TripPhase.Planning or TripPhase.Replanning)
                && WayReaches(request))
            {
                unfinishedRetarget = null;
                endSpotFor = request;
                KeptItsWay = true;
                return;
            }
            // Only the first plan's: a re-plan comes after getting stuck, a landing away from its spot or a link's detour, where the
            // usual unsticking still applies.
            NoHeadway = plan.StartBlocked;
            FlightOnlyRefusal = plan.FlightOnlyRefusal;
            GoalOffGround = plan.GoalOffGround;
            Fail(!plan.Retryable && Misses.LeftOut.Any
                ? L($"{plan.Failure} A jump, drop or ledge went wrong earlier on this trip and isn't tried the same way again.") : plan.Failure,
                plan.Retryable, plan.MapAnswer && Ways == 0);
            return;
        }
        FailedAtLink = recovering = false;
        if (plan.Note.Length > 0) Note = plan.Note;
        Misses.Recovering = false;
        // An arrival check can cause a replan before the first timed route.
        // A short approach to a launch cannot set the whole journey's budget either.
        var again = TimeLimit > 0 && Phase == TripPhase.Replanning && !walkingToLaunch;
        GroundAfterLaunch = false; // Only the immediate fallback plan must stay on the ground.
        walkingToLaunch = plan.WalkToLaunch;
        triedLaunch |= walkingToLaunch;
        if (walkingToLaunch) launchWalkLimit = LaunchWalkLimit(plan.Legs[0].Points);
        downElsewhere = false;
        upAfterRefusal = false;
        var swap = unfinishedRetarget.HasValue;
        unfinishedRetarget = null;
        legs = plan.Legs;
        if (!walkingToLaunch) Ways++;
        if (plan.Times is { } model)
        {
            planned = model;
            if (!rideSpeedSeen) rideSpeed = model.RideSpeed;
        }
        Estimate ??= plan.Estimate;
        if (stuckReplan) Chosen = plan.Kind ?? Chosen;
        else Chosen ??= plan.Kind;
        // The second way's point, from the plan that took it (a later one through the same point says it again), and where on the new
        // legs it is passed. A re-plan that took the plain kind instead found the plain way from here to be the second way's own rest.
        if (plan.Kind == Chosen && plan.Through is { } passes)
        {
            through = passes;
            throughAt = Nearest(plan.Legs, passes);
            throughPassed = false;
        }
        else if (Chosen is { } kept && RouteChoice.IsSecond(kept) && plan.Kind == Plain(kept)) throughPassed = true;
        if (plan.BowSide != 0) bowSide ??= plan.BowSide;
        raise ??= plan.Raise;
        // Every plan says where it ends: a re-plan keeps the spot while it still fits, a new goal may need another or none.
        // (A spot outside the range now asked, the request having changed while the plan was made, isn't one.)
        endSpot = plan.EndSpot is { } spot && Across(spot, request.To) < request.SpotRange ? spot : null;
        endSpotFor = request;
        if (plan.Landing is { } drawn)
        {
            // A new landing belongs to a flight not taken yet: being on an earlier flight says nothing about it.
            if (drawn != landing) flightReached = false;
            landing = drawn;
        }
        stuckReplan = false;
        if (request.PreciseEnd && !PathFollower.AtStandingPosition(WayEnd ?? request.From, request.To, request.Range))
        {
            Fail(L("The mapped walk ends short of the standing position."));
            return;
        }
        leg = 0;
        var length = 0f;
        foreach (var l in legs) length += l.Length;
        var limit = Math.Min(LongestLimit, BaseLimit + 3 * length / SlowSpeed);
        // A new way may be far longer than the first (round a link that failed): it gets the time its own length needs, and never less than before.
        if (again) deadline = Math.Max(deadline + BaseLimit, now + limit);
        else if (swap) deadline = Math.Max(deadline, now + limit);
        else
        {
            TimeLimit = limit;
            deadline = now + TimeLimit;
        }
        // A way to a varied spot gets there: the spot is placed only on a way that does, inside the caller's own range.
        ShortBy = !walkingToLaunch && endSpot == null && WayEnd is { } end && legs[^1] is not { Kind: LegKind.Fly, Land: true } and not { Kind: LegKind.Link }
            ? DistanceShort(end, legs[^1].Kind == LegKind.Fly) : 0f;
        groundGuard.Recovered(now);
        airGuard.Recovered(now);
        if (legs.Count == 0)
        {
            Phase = TripPhase.Done;
            return;
        }
        // A replanned or re-aimed flight mounts first too (a mount that's there already passes at once).
        if (plan.MountFirst) Enter(TripPhase.Mount, now);
        else StartLeg(now);
    }

    /// <summary>
    /// A new goal while walking or flying (a moving target): the trip goes on along the way it has until the new way,
    /// worked out meanwhile, is handed to <see cref="Planned"/>. False while there is no way to follow yet.
    /// </summary>
    public bool Retarget(Vector3 to, float range, float rise = TripPlanner.BesideRise)
    {
        if (Phase is not (TripPhase.Walk or TripPhase.Cruise)) return false;
        FollowPreviousRoute(request with { To = to, Range = range, Rise = rise });
        return true;
    }

    /// <summary>
    /// The goal was found close to where it was looked for: the way under way is kept for it when it ends within reach of it, end
    /// spot and landing included, with only the exact goal taken over. False when the way has to be worked out again.
    /// </summary>
    internal bool KeepWayFor(TripRequest latest)
    {
        if (Phase is not (TripPhase.Mount or TripPhase.TakeOff or TripPhase.Walk or TripPhase.Cruise or TripPhase.Land)
            || HasOwnSnag || QueryPending || unfinishedRetarget.HasValue || walkingToLaunch || WaitingForTransfer || replanOnLanding
            || planPredatesMapChange || upAfterRefusal || downElsewhere || !WayReaches(latest)) return false;
        UpdatePlanningRequest(request with
        {
            To = latest.To, Range = latest.Range, Floor = latest.Floor, FloorHint = latest.FloorHint, KnownHeight = latest.KnownHeight,
        });
        endSpotFor = request;
        ShortBy = 0;
        return true;
    }

    /// <summary>The way under way ends where <paramref name="latest"/> counts as reached: at its varied end spot, by a landing, on foot or in the air.</summary>
    private bool WayReaches(TripRequest latest)
    {
        if (latest.Floor != RouteFloor.Exact || latest.PreciseEnd || walkingToLaunch || legs.Count == 0 || WayEnd is not { } end) return false;
        if (endSpot is { } spot)
            return latest.VariedEnd && Across(spot, latest.To) < latest.SpotRange && MathF.Abs(end.Y - latest.To.Y) <= latest.Rise;
        return legs[^1] is { Kind: LegKind.Fly, Land: true }
            ? TripPlanner.GetsThere(end - TripPlanner.Hover * Vector3.UnitY, latest.To, latest.Range, latest.Rise)
            : TripDriver.EndsInReach(legs[^1], end, latest);
    }

    /// <summary>
    /// The trip can take another goal while it keeps moving (<see cref="Redirect"/>): walking or flying along its way, with no
    /// detour of its own and nothing under way that has to finish first (a ramp, a ledge, a link, a landing, a way on after a landing
    /// refused or come down elsewhere, a walk to a take-off point chosen for the old goal).
    /// </summary>
    internal bool CanRedirect => Phase is TripPhase.Walk or TripPhase.Cruise && !HasOwnSnag && !TransferUnderWay && !upAfterRefusal && !downElsewhere
        && !walkingToLaunch;

    /// <summary>
    /// The caller's goal changed for another (a quest's target came into view on the way to its marker), however far from the old one:
    /// the trip goes on along the way it has until the new way, worked out meanwhile, is handed to <see cref="Planned"/>. What was
    /// drawn for the old goal (its landing, its end spot, the second way's point) isn't kept for the new one, and the new goal's landings
    /// and links get their own tries. False when it can't
    /// (<see cref="CanRedirect"/>).
    /// </summary>
    internal bool Redirect(TripRequest latest)
    {
        if (!CanRedirect) return false;
        FollowPreviousRoute(request with
        {
            From = latest.From, To = latest.To, Range = latest.Range, Rise = latest.Rise, Floor = latest.Floor, FloorHint = latest.FloorHint,
            KnownHeight = latest.KnownHeight,
            Mounted = latest.Mounted, Flying = latest.Flying, Diving = latest.Diving, Occupied = latest.Occupied,
        });
        landing = null;
        endSpot = null;
        endSpotFor = null;
        through = null;
        throughAt = null;
        throughPassed = false;
        refusedLanding = null;
        landedAway = landedOff = 0;
        linkReplanned = false;
        return true;
    }

    // A pad fires on contact, so wait on its approach while we can still stop.
    private bool ApproachingPad => Phase == TripPhase.Walk && leg + 1 < legs.Count
        && legs[leg + 1].Link?.Holder.Type == LinkTrigger.Pad;

    private const float EntranceApproach = 5;

    // At the edge the lift may have fired before we see a change in height.
    internal bool NearPad(Vector3 here) => ApproachingPad
        && (Vector3.Distance(here, legs[leg + 1].Link!.From) <= EntranceApproach || OnPad(here));

    internal bool CanWaitAtEntrance => Phase is TripPhase.Door or TripPhase.Mount or TripPhase.TakeOff or TripPhase.Crossing or TripPhase.Link
        || ApproachingPad || ApproachingWalkOff;

    internal bool WaitingAtOldEntrance(Vector3 here) => unfinishedRetarget.HasValue && !TransferUnderWay && CanWaitAtEntrance
        && (!ApproachingWalkOff || Vector3.Distance(here, legs[leg].Points[legs[leg].Drop]) <= EntranceApproach);

    // Travel must not dismount under a roof while a crossing is in progress.
    // Entering a phase alone does not mean the first action has happened yet.
    internal bool TransferUnderWay => WaitingForTransfer || LeavingLedge || awaitFeet || Phase switch
    {
        TripPhase.Door => walkingThroughDoor,
        TripPhase.Link => LinkUnderWay,
        TripPhase.Mount or TripPhase.TakeOff => mountOrJumpPending,
        TripPhase.Land => true,
        _ => ClimbingRamp,
    };

    // Finish an action already under way before planning
    // from the exit for the latest destination.
    internal bool DeferUntilTransferEnds(TripRequest latest)
    {
        if (!TransferUnderWay && !(Phase == TripPhase.Link && OnPad(latest.From))) return false;
        UpdatePlanningRequest(latest);
        WaitingForTransfer = true;
        return true;
    }

    // Check once more on the movement tick, after player input and loading
    // have had the chance to stop the trip. The target can move again meanwhile.
    private bool? checkArrivalInAir;
    internal RoutePlanWindow? ArrivalWindow { get; private set; }

    internal bool CheckArrivalNextTick(TripPlan plan, Vector3 here, bool inAir, double now, RoutePlanWindow window)
    {
        if (replanOnLanding || awaitFeet || plan.Failure != null || plan.Legs.Count != 1) return false;
        var last = plan.Legs[0];
        if (last.Kind != (inAir ? LegKind.Fly : LegKind.Walk) || last.Land || last.Surface || !WithinReach(here, inAir))
            return false;
        // A target pacing in and out of reach must not restart either clock.
        if (Phase == TripPhase.Replanning) CancelQuery();
        else Enter(TripPhase.Replanning, now);
        ArrivalWindow = window;
        checkArrivalInAir = inAir;
        return true;
    }

    private bool WithinReach(Vector3 here, bool inAir)
        => request.Floor == RouteFloor.Exact && !request.VariedEnd && !request.PreciseEnd
            && PathFollower.Near(here, request.To, request.Range, inAir)
            && (inAir || TripPlanner.GetsThere(here, request.To, request.Range, request.Rise));

    // If the moving rider has left the new path, take the next sample at rest.
    internal void WaitForNewStart(double now) => Enter(TripPhase.Replanning, now);

    private bool ReplanAfterTransfer(double now)
    {
        if (!WaitingForTransfer) return false;
        Enter(TripPhase.Replanning, now);
        return true;
    }

    internal string RetargetLine(Vector3 to, TripRequest? plan)
    {
        var action = plan != null ? "working out the way while moving"
            : replanOnLanding ? "working out the way after landing"
            : SearchRunning ? "waiting for the current search"
            : WaitingForReplanMap ? "waiting for the map"
            : "waiting to plan from the next position";
        return $"new goal {NavText.Where(to)}; {action}";
    }

    // The initial worker can also supply a route that mounts or takes off before the new goal's route arrives.
    internal void FollowPreviousRoute(TripRequest latest)
    {
        request = latest;
        (observedRecovery, otherSide) = (null, null);
        finalArrive = Arrival(latest.Range);
        planPredatesMapChange = false;
        unfinishedRetarget = (AwaitingRetarget, false);
        // How short of the new goal the way ends is known once its way is there.
        ShortBy = 0;
    }

    internal void RetargetExpired(string reason, bool mapRetry)
        => UpdateRetargetWait(reason, mapRetry || unfinishedRetarget is { NeedsMap: true });

    internal void UpdateRetargetWait(string? reason, bool needsMap)
    {
        if (unfinishedRetarget.HasValue) unfinishedRetarget = (reason ?? AwaitingRetarget, needsMap);
    }

    /// <summary>
    /// A frame the character can't move (talking to someone, a cast): nothing is steered, the stuck guard is held and
    /// the time limits wait too. Its time counts as held, and the step under way gives no sample.
    /// </summary>
    public TripOrder Wait(double now)
    {
        if (!Over) Clock(now, held: true);
        stepHeld = true;
        return WaitFrame(new TripSense { Time = now });
    }

    /// <summary>
    /// A busy frame with a known footing can still confirm the mount is in the same hop. <paramref name="talking"/>: held
    /// by someone's talk, not a cast. A cast while mounting is the mount's own summoning and counts as mounting; anything
    /// else counts as held, and the step under way gives no sample.
    /// </summary>
    public TripOrder Wait(TripSense s, bool talking = false)
    {
        var held = talking || Phase != TripPhase.Mount;
        if (held) stepHeld = true;
        if (!Over) Clock(s.Time, s.Mounted, held);
        return WaitFrame(s);
    }

    private TripOrder WaitFrame(TripSense s)
    {
        if (Over) return TripOrder.Still();
        WatchFrameGap(s.Time);
        airStands.Held();
        if (Phase == TripPhase.TakeOff)
        {
            if (s.MoveState == 0) hop = Hop.None;
            else ObserveHop(s);
        }
        var now = s.Time;
        EndSpeedStretch();
        flown = null;
        if (Phase == TripPhase.StepAside) observedRecovery = null;
        // The mount's own cast is held here, not ticked.
        mountCast |= s.Busy;
        var dt = double.IsNaN(lastSeen) ? 0 : Math.Max(0, now - lastSeen);
        lastSeen = now;
        lastTime = now;
        deadline += dt;
        phaseSince += dt;
        feetSince += dt;
        triedAt += dt;
        shortStepSince += dt;
        walkInAirSince += dt;
        surfacingSince += dt;
        pauseUntil += dt;
        if (!double.IsNaN(planSince)) planSince += dt;
        Hold(now);
        return TripOrder.Still();
    }

    /// <summary>
    /// Ends the trip at once with this reason (the player took over, a zone change, a cutscene), or because a new trip
    /// replaces it (<paramref name="how"/>).
    /// </summary>
    public void Stop(string reason, TripEnd how = TripEnd.Stopped)
    {
        if (Over) return;
        EndSpeedStretch();
        Fail(reason);
        stoppedAs = how;
    }

    /// <summary>
    /// The link of the leg under way was taken: the trip walks on from its far end, or works the rest out again when the
    /// character was put down away from where the way goes on (<paramref name="at"/>).
    /// </summary>
    public void LinkTaken(double now, Vector3? at = null)
    {
        if (Phase != TripPhase.Link) return;
        Clock(now);
        LinkArrived(now);
        if (mapChangedDuringTransfer) { ReplanAfterMapChange(now); return; }
        NextLeg(now);
        if (at is { } here && Phase == TripPhase.Walk && Vector3.Distance(here, legs[leg].Points[0]) > LandedOff)
        {
            if (++landedOff > MostLandedOff)
            {
                Fail(L($"Links put the character down away from the way {landedOff} times; stopped at {NavText.Where(here)}."));
                return;
            }
            Enter(TripPhase.Replanning, now);
        }
    }

    /// <summary>
    /// The link of the leg under way couldn't be taken. Its own failure (<paramref name="bad"/>: the game side has marked
    /// it bad for the session): the first time a way without it is asked for from where the character stands, the second
    /// time the trip ends with the reason. Anything else (a fight, another window, a menu worded otherwise) ends the trip
    /// with the reason at once, <paramref name="retryable"/> or not.
    /// </summary>
    public void LinkFailed(string why, double now, bool bad = true, bool retryable = false)
    {
        if (Phase != TripPhase.Link) return;
        Clock(now);
        mapChangedDuringTransfer = false;
        FailedAtLink = true;
        if (!bad)
        {
            Fail(why, retryable);
            return;
        }
        if (linkReplanned)
        {
            Fail(why);
            return;
        }
        linkReplanned = true;
        Note = why;
        Enter(TripPhase.Replanning, now);
    }

    /// <summary>One frame.</summary>
    public TripOrder Tick(TripSense s)
    {
        if (Over) return TripOrder.Still();
        Clock(s.Time, s.Mounted);
        WatchFrameGap(s.Time);
        if (!double.IsNaN(lastSeen) && (s.Time < lastSeen || s.Time - lastSeen > TripLearning.LongestSampleGap))
        {
            groundObservableSince = s.Time;
            if (Phase == TripPhase.StepAside) observedRecovery = null;
        }
        // A link's time (a talk, a ride, a loading screen) is bounded on its own, not by the trip's time limit; so is working out a new way.
        if (Phase is TripPhase.Link or TripPhase.Replanning && !double.IsNaN(lastSeen) && s.Time > lastSeen) deadline += s.Time - lastSeen;
        groundSpeed = hasPrevious && !double.IsNaN(lastSeen) && s.Time > lastSeen ? Across(s.Position, previous) / (float)(s.Time - lastSeen) : 0f;
        var ranOut = RecoveryRanOut(double.IsNaN(lastSeen) ? 0 : s.Time - lastSeen);
        lastSeen = s.Time;
        if (ranOut) return TripOrder.Still();
        var before = hasPrevious ? previous : s.Position;
        previous = s.Position;
        hasPrevious = true;
        var stride = Flat(s.Position - before);
        airStands.Frame(s.Time, s.Position, (s.Flying || s.Diving) && Phase != TripPhase.Land);
        WatchPace(s, stride);
        if (Phase == TripPhase.Planning)
        {
            if (double.IsNaN(planSince)) planSince = s.Time;
            if (s.Time - planSince > PlanLimit.TotalSeconds) Fail(L("Working out the way there took too long."));
            return TripOrder.Still();
        }
        if (s.Time > deadline)
        {
            Fail(L("Took too long to get there."));
            return TripOrder.Still();
        }
        if ((ApproachingPad || Phase == TripPhase.Link && FollowingPreviousRoute) && OnPad(s.Position, before))
        {
            var boarding = Phase == TripPhase.Walk;
            if (boarding) NextLeg(s.Time);
            if (FollowingPreviousRoute) WaitingForTransfer = true;
            if (boarding) return TripOrder.Still();
        }
        // Even flights already in the air enter TakeOff. They can continue
        // straight into cruise without starting a launch on the old route.
        var alreadyFlying = Phase == TripPhase.TakeOff && (s.Flying || s.Diving) && legs[leg].Ramp == null;
        if (!alreadyFlying && WaitingAtOldEntrance(s.Position) && unfinishedRetarget is { } pending)
        {
            // Stay still but retain the pad until the pending search answers or times out.
            if (QueryPending && NearPad(s.Position))
            {
                Hold(s.Time);
                return TripOrder.Still();
            }
            WaitAtOldEnd(pending, s.Time, keepPending: true);
            return TripOrder.Still();
        }

        var phase = Phase;
        var order = Phase switch
        {
            TripPhase.Mount => Mounting(s),
            TripPhase.TakeOff => TakingOff(s),
            TripPhase.Land => Land(s),
            TripPhase.Cruise or TripPhase.Walk => Following(s, before),
            TripPhase.StepAside => SteppingAside(s, before),
            TripPhase.Link => Linking(s),
            TripPhase.Crossing => CrossLedge(s, before),
            TripPhase.Door => ThroughDoor(s),
            TripPhase.Replanning => Replanning(s),
            _ => TripOrder.Still(),
        };
        WatchSpeed(s, order, phase);
        crept = order.Creep;
        flown = s.Flying && (order.Move || flightHeld) ? order : null;
        sent = !order.Move || order.Creep ? null
            : sent is { } last && MathF.Abs(Heading.Wrap(order.Heading - last.Heading)) < PushedAside / 2 ? (order.Heading, last.Since, last.Frames + 1)
            : (order.Heading, s.Time, 1);
        if (sent == null) ordered.Clear();
        else ordered.Enqueue((s.Time, order.Heading));
        while (ordered.Count > PushedAfterFrames + 1 && s.Time - ordered.Peek().At > PushedAfter) ordered.Dequeue();
        return order;
    }

    /// <summary>When this Link phase last handed the link over (NaN, or before <c>phaseSince</c>: not in this phase).</summary>
    private double linkHandedAt = double.NaN;

    internal bool LinkUnderWay => Phase == TripPhase.Link
        && (linkHandedAt >= phaseSince || WaitingForTransfer || hasPrevious && OnPad(previous));

    /// <summary>At a link: off the mount first (bounded), then the game side is asked to take it, every frame until it says how it went.</summary>
    private TripOrder Linking(TripSense s)
    {
        Hold(s.Time);
        var link = legs[leg].Link!;
        if (s.Time - phaseSince > LinkLimit.TotalSeconds)
        {
            Fail(L($"Taking {link.What} at {NavText.Where(link.From)} took too long."));
            return TripOrder.Still();
        }
        if (s.Mounted)
        {
            var press = Try(s, MountTry, TripPress.Dismount);
            if (press == null)
            {
                Fail(L($"Couldn't get off the mount to take {link.What}."));
                return TripOrder.Still();
            }
            return TripOrder.Still(press.Value);
        }
        // The mount flag goes before getting off has finished, and a holder talked to meanwhile says no (seen at a cosmoliner).
        // Only before the handover: once the take is under way, a busy frame (a cast, the ride's own flags) must not drop it.
        if (s.Busy && !(linkHandedAt >= phaseSince) && s.Time - phaseSince < LinkBusyWait) return TripOrder.Still();
        linkHandedAt = s.Time;
        LinkHandedOver(s.Time);
        return new TripOrder(false, 0, 0, TripPress.None, false, link);
    }

    // Keep the attempt in the retry budget. A refused press started no cast, so the one free repeat covers it like a lost one.
    public void MountRefused() => mountOrJumpPending = false;

    private TripOrder Mounting(TripSense s)
    {
        Hold(s.Time);
        if (s.Mounted)
        {
            Mounted(s.Time);
            StartLeg(s.Time);
            return TripOrder.Still();
        }
        if (s.InCombat && (StartOnFoot(s.Time) || WalkOnAfterRide(s.Time))) return TripOrder.Still();
        if (WaitingForTransfer && s.Time - triedAt >= MountTry)
        {
            if (!StartOnFoot(s.Time)) ReplanAfterTransfer(s.Time);
            return TripOrder.Still();
        }
        mountCast |= s.Busy;
        // A press the game lost is repeated without waiting out its try, once per mounting and outside the two tries.
        if (tries > 0 && !mountCast && !mountRepeated && !WaitingForTransfer && !s.Occupied
            && s.Time - triedAt is >= MountLost and < MountTry)
        {
            mountRepeated = mountOrJumpPending = true;
            triedAt = s.Time;
            // More than one press: how long mounting took can't be told.
            StopStep();
            return TripOrder.Still(TripPress.Mount);
        }
        var press = Try(s, MountTry, TripPress.Mount);
        if (press == null)
        {
            if (!StartOnFoot(s.Time) && !WalkOnAfterRide(s.Time)) Fail(L("Couldn't mount up to fly there."));
            return TripOrder.Still();
        }
        if (press == TripPress.Mount)
        {
            mountCast = false;
            MountPressed(s.Time);
        }
        return TripOrder.Still(press.Value);
    }

    /// <summary>The mount was lost on the ride out (a fight) or is refused at its end: the rest is planned again on foot, once.</summary>
    private bool WalkOnAfterRide(double now)
    {
        if (!rodeOut || mountDeclined || legs[leg].Kind != LegKind.Fly) return false;
        mountDeclined = true;
        Note = L("Continuing on foot.");
        Enter(TripPhase.Replanning, now);
        return true;
    }

    private bool StartOnFoot(double now)
    {
        if (legs[leg].Kind is not (LegKind.Walk or LegKind.Crossing)) return false;
        // No mount for the flight at the end of this walk either (a fight, a refused mount): from there the way goes on on foot.
        if (HasOwnSnag || leg + 1 < legs.Count && legs[leg + 1].Kind == LegKind.Fly) mountDeclined = true;
        Note = L("Continuing on foot.");
        StartLeg(now);
        return true;
    }

    /// <summary>
    /// A refused first press owns no hop (and the take-off no longer goes as planned: it gives no sample). A refused airborne press can
    /// retry during the same hop.
    /// </summary>
    public void TakeOffJumpRefused()
    {
        if (hop != Hop.FollowUpIssued)
        {
            takeOffPlanned = false;
            mountOrJumpPending = false;
        }
        hop = hop == Hop.FollowUpIssued ? Hop.Airborne : Hop.None;
        followedUpAt = double.NaN;
    }

    private TripOrder TakingOff(TripSense s)
    {
        Hold(s.Time);
        var ramp = legs[leg].Ramp;
        if (s.Flying || s.Diving)
        {
            if (tries > 0 && ramp == null && !s.Diving && !mapChangedDuringTransfer) return SetOff(s);
            TookOff(s);
            if (mapChangedDuringTransfer)
            {
                // No climb is measured across the pause for the new way.
                climb = null;
                ReplanAfterMapChange(s.Time);
                return TripOrder.Still();
            }
            BeginFollow(s, TripPhase.Cruise);
            // In the air already (a new way taken over in flight): flown on from this frame, turning as at any corner. A frame without an
            // order let go of the mount at full speed. Under water it still stands for the frame.
            if (ramp == null) return s.Diving ? TripOrder.Still() : Following(s, s.Position);
            // Taking off forward: the take-off's corners lie behind or below the mount; it flies on for the ramp's end without a pause,
            // already climbing as the ramp does (not easing up from level).
            while (follower!.Next < ramp.End) follower.PassCorner();
            Steer(s, true).Reset(s.Facing, RampPitch(ramp));
            return Following(s, s.Position);
        }
        if (!s.Mounted)
        {
            if (!WalkOnAfterRide(s.Time)) Fail(L("The mount was lost before taking off."));
            return TripOrder.Still();
        }
        if (s.MoveState > 5)
        {
            // Flight can be reported a few frames after the jump action. Do not send input on unknown footing.
            hop = Hop.None;
            if (tries == 0 || s.Time - triedAt >= TakeOffTry)
                Fail(L("Could not tell whether the mount was on the ground before taking off."), retryable: true);
            return TripOrder.Still();
        }
        if (tries == 0 && s.Time - phaseSince >= TakeOffTry * Tries)
        {
            Fail(L("The mount could not start taking off in time."), retryable: true);
            return TripOrder.Still();
        }
        // Taking off forward: crept round to face the ramp first (bounded), so the mount doesn't swing out sideways as it sets off.
        if (ramp != null && tries == 0 && !rampFaced && FaceRamp(s, ramp) is { } turning) return turning;
        // Taking off forward after a ground run: ridden to the take-off spot first, no jump before it.
        if (ramp != null && tries == 0 && ramp.Spot > 0 && !AtTakeOffSpot(s.Position, ramp)) return OnTheRamp(s, ramp, TripPress.None, moving: true);
        // The Auto hint brings the next ground attempt forward. Give the last hop its full time to take off.
        var interval = s.ManualTakeOff == false && tries < Tries ? SecondJump : TakeOffTry;
        // A second press in the same hop is fine. A new ground attempt needs the new route.
        if (s.MoveState == 0 && s.Time - triedAt >= interval && ReplanAfterTransfer(s.Time))
            return TripOrder.Still();
        // The hop came down without flying (or the jump was refused, so none is under way): the map change held for it is
        // worked out from the ground before another try. Not after the last try: that fails as a refused take-off.
        if (mapChangedDuringTransfer && tries < Tries && (!mountOrJumpPending || s.MoveState == 0 && s.Time - triedAt >= interval))
        {
            ReplanAfterMapChange(s.Time);
            return TripOrder.Still();
        }
        var press = Try(s with { Busy = s.Busy || s.MoveState != 0 }, interval, TripPress.Jump);
        if (press == null)
        {
            // Ridden out to here only to fly: the rest is ridden too then, once, as it would have been without the flight.
            if (rodeOut && landedAway == 0)
            {
                rodeOut = false;
                return PlanFromLaunch(s, reached: false);
            }
            // Travel owns the one retry after a refused jump, even after a pre-flight detour.
            TakeOffRefused = true;
            Fail(L($"Couldn't take off at {NavText.Where(s.Position)} (the game didn't let the mount fly)."));
            return TripOrder.Still();
        }
        if (press == TripPress.Jump)
        {
            hop = Hop.Pressed;
            airbornePresses = 0;
            nextAirbornePress = s.Time;
            TakeOffPressed(s);
        }
        else if (SecondTakeOffPress(s)) (press, followedUpAt) = (TripPress.Jump, s.Time);
        // Coming down again: that jump came to nothing.
        if (s.MoveState == 5) followedUpAt = double.NaN;
        if (ramp == null) return TripOrder.Still(press.Value);
        // Forward from the jump on, while it is under way (a refused jump stands until the next one: no riding on along the ground).
        return OnTheRamp(s, ramp, press.Value, moving: press == TripPress.Jump || hop != Hop.None || s.MoveState != 0
            || s.Time - followedUpAt < FollowUpMoves);
    }

    /// <summary>
    /// The first frame in the air after a jump from standing: straight towards the first corner. The mount goes along the heading it is
    /// told at once and its model comes round behind, but only while it is told to move: held until the heading had come round, it
    /// hovered half a second over where it took off.
    /// </summary>
    private TripOrder SetOff(TripSense s)
    {
        TookOff(s);
        BeginFollow(s, TripPhase.Cruise);
        // Corners the hop has already passed are left behind first.
        follower!.Advance(s.Position, s.Position);
        var to = follower.Target - s.Position;
        Steer(s, true).Reset(Heading.Of(to), Math.Clamp(Heading.Pitch(to), -SteepestPitch, SteepestPitch));
        return Following(s, s.Position);
    }

    /// <summary>A forward take-off's ground run ends this near (along it) the take-off spot.</summary>
    private const float TakeOffSpotReach = 0.5f;

    /// <summary>The take-off's way is followed by heading for a point this far ahead on it (a gentle pull back where the mount is beside it).</summary>
    private const float RampPull = 4f;

    /// <summary>The mount is at the ramp's end this near it, or under it within this across (it then climbs straight up to it).</summary>
    private const float RampDone = 0.6f, RampUnder = 1f;

    /// <summary>The character has ridden its ground run to the forward take-off's spot.</summary>
    private bool AtTakeOffSpot(Vector3 at, TakeOffRamp ramp)
    {
        var (start, spot) = (legs[leg].Points[0], legs[leg].Points[ramp.Spot]);
        var run = Flat(spot - start);
        return run.LengthSquared() < 1e-6f || Vector3.Dot(Flat(at - start), Vector3.Normalize(run)) >= run.Length() - TakeOffSpotReach;
    }

    /// <summary>
    /// A frame of a forward take-off on the ground (<see cref="ForwardTakeOff"/>): the ground run, or the hop after the jump, heading along
    /// the take-off's way (for a point a little ahead on it, so it never wanders off sideways and never turns back) and pitched to climb
    /// a little steeper than the ramp. Moving only while <paramref name="moving"/> and no further than the ramp's end across: past it the
    /// take-off no longer goes as planned, and the mount stands until it flies or the next jump.
    /// </summary>
    private TripOrder OnTheRamp(TripSense s, TakeOffRamp ramp, TripPress press, bool moving)
    {
        var (heading, along, length) = RampHeading(s, ramp);
        if (moving && along > length)
        {
            moving = false;
            takeOffPlanned = false;
        }
        // The ground steering keeps the heading the mount was sent along, so the flight's steering starts from it.
        Steer(s, false).Reset(heading);
        return new TripOrder(moving, heading, RampPitch(ramp), press, false);
    }

    /// <summary>
    /// The heading along a forward take-off's way from where the character stands (for a point <see cref="RampPull"/> ahead on it), how far
    /// along it the character is, and its length across: the ground run while it lasts, then from the take-off spot to the ramp's end.
    /// </summary>
    private (float Heading, float Along, float Length) RampHeading(TripSense s, TakeOffRamp ramp)
    {
        var points = legs[leg].Points;
        var (start, end) = (ramp.Spot > 0 && !AtTakeOffSpot(s.Position, ramp) ? points[0] : points[ramp.Spot], points[ramp.End]);
        var way = Flat(end - start);
        var d = way.LengthSquared() < 1e-6f ? Heading.Direction(s.Facing) : Vector3.Normalize(way);
        var along = Vector3.Dot(Flat(s.Position - start), d);
        return (Heading.Of(start + d * (MathF.Max(along, 0) + RampPull) - s.Position), along, way.Length());
    }

    /// <summary>
    /// Before a forward take-off's first move: the mount creeps round (<see cref="Creep"/>) until it really faces the way within
    /// <see cref="RampFacing"/> (or for <see cref="CreepMost"/> at most, or <see cref="CreepFarthest"/> from where it began), so it sets off
    /// along the ramp instead of swinging out sideways while it comes round. A creep moves the way the character faces as it comes round,
    /// so it goes only over the ground the map showed round the spot (<see cref="TakeOffRamp.CreepGround"/>): round the short way, else the
    /// long way, else not at all (the take-off then turns as it sets off), and it ends where the way it moves next has none. Null once it
    /// faces the way (and from then on in this take-off).
    /// </summary>
    private TripOrder? FaceRamp(TripSense s, TakeOffRamp ramp)
    {
        var wanted = RampHeading(s, ramp).Heading;
        var still = Heading.Wrap(wanted - s.Facing);
        if (!rampTurning)
        {
            rampTurning = true;
            if (MathF.Abs(still) > RampFacing)
            {
                var shorter = still >= 0 ? 1 : -1;
                rampSide = ramp.CreepsRound(s.Facing, s.Facing + shorter * MathF.Min(CreepLead, MathF.Abs(still)), shorter) ? shorter
                    : ramp.CreepsRound(s.Facing, s.Facing - shorter * CreepLead, -shorter) ? -shorter : 0;
                if (rampSide != 0) StartCreep(s);
                else EndCreep(s, "take-off: no ground shown round the spot, turning as it sets off", crept: false);
            }
        }
        if (MathF.Abs(still) <= RampFacing || rampSide == 0 || s.Time - phaseSince >= CreepMost || Across(s.Position, creepFrom) >= CreepFarthest)
        {
            if (rampSide != 0) EndCreep(s, MathF.Abs(still) <= RampFacing ? "take-off: faces the ramp" : "take-off: bound reached");
            rampFaced = true;
            return null;
        }
        // Round the side chosen: what is left to turn that way, at most the creep's lead.
        var left = still * rampSide;
        if (left < 0) left += 2 * MathF.PI;
        var heading = Heading.Wrap(s.Facing + rampSide * MathF.Min(CreepLead, left));
        if (!ramp.CreepsRound(s.Facing, heading, rampSide))
        {
            EndCreep(s, "take-off: no ground shown further round");
            rampFaced = true;
            return null;
        }
        return CreepAlong(s, heading);
    }

    /// <summary>
    /// A frame of a turn on the spot: the input barely pushed (<see cref="CreepInput"/>) towards <paramref name="wanted"/>, at most
    /// <see cref="CreepLead"/> off the way the character really faces, so the game turns it (it turns a character only while it gets
    /// movement input) as it creeps a little, never backing up. The ground steering follows the input.
    /// </summary>
    private TripOrder Creep(TripSense s, float wanted)
        => CreepAlong(s, Heading.Wrap(s.Facing + Math.Clamp(Heading.Wrap(wanted - s.Facing), -CreepLead, CreepLead)));

    private TripOrder CreepAlong(TripSense s, float heading)
    {
        Steer(s, false).Reset(heading);
        return new TripOrder(true, heading, 0, TripPress.None, false, Creep: true);
    }

    /// <summary>A creep begins here: where, when and facing which way (for its bounds and its debug-log line).</summary>
    private void StartCreep(TripSense s) => (creepFrom, creepSince, creepFacing) = (s.Position, s.Time, s.Facing);

    /// <summary>
    /// A creep is over: how far the character really turned, in how long and over how much ground, for the debug log
    /// (<see cref="TakeCreepLine"/>), so <see cref="CreepInput"/> can be tuned if the game turns nothing at so small an input.
    /// </summary>
    private void EndCreep(TripSense s, string how, bool crept = true)
    {
        var turned = Heading.Wrap(s.Facing - creepFacing) * 180 / MathF.PI;
        creepLine = crept
            ? FormattableString.Invariant($"creep ({how}): turned {turned:0} degrees in {s.Time - creepSince:0.00} s over {Across(s.Position, creepFrom):0.00} y")
            : $"creep ({how})";
        creepSince = double.NaN;
    }

    /// <summary>The last creep's debug-log line (<see cref="EndCreep"/>), once; null when said already or none has ended.</summary>
    public string? TakeCreepLine()
    {
        var line = creepLine;
        creepLine = null;
        return line;
    }

    /// <summary>A forward take-off sets off once the mount faces its way this nearly (a starting value).</summary>
    private const float RampFacing = 25f * MathF.PI / 180f;

    /// <summary>The pitch a forward take-off climbs at: its ramp's, and a little steeper (<see cref="ForwardTakeOff.ClimbExtraDegrees"/>).</summary>
    private float RampPitch(TakeOffRamp ramp)
    {
        var points = legs[leg].Points;
        return Math.Clamp(Heading.Pitch(points[ramp.End] - points[ramp.Lift]) + ForwardTakeOff.ClimbExtraDegrees * MathF.PI / 180f, 0, SteepestPitch);
    }

    /// <summary>
    /// Flying the ramp of a forward take-off to its end (the flight map's way starts there): along the ramp's line, pitched to climb a
    /// little steeper than the line still needs to its end (<see cref="ForwardTakeOff.ClimbExtraDegrees"/>: a mount that can't climb as
    /// steeply as told then shows how steeply it can, for the measured climb). A mount that climbed less steeply than expected comes in
    /// under the ramp's end and climbs straight up to it, still facing along the ramp, never turning back. At the end (or past it, level
    /// with it), the flight goes on as followed. Null when the trip isn't on a ramp.
    /// </summary>
    private TripOrder? RampClimb(PathFollower f, TripSense s)
    {
        if (Phase != TripPhase.Cruise || legs[leg].Ramp is not { } ramp || f.Next != ramp.End) return null;
        var (spot, end) = (f.Points[ramp.Spot], f.Points[ramp.End]);
        var way = Flat(end - spot);
        if (way.LengthSquared() < 1e-6f) return null;
        var d = Vector3.Normalize(way);
        var left = Vector3.Dot(Flat(end - s.Position), d);
        var rise = end.Y - s.Position.Y;
        if (Vector3.Distance(s.Position, end) <= RampDone || left <= RampUnder && rise <= RampDone)
        {
            f.PassCorner();
            return null;
        }
        var steering = Steer(s, true);
        var dt = (float)Frame(s);
        if (left <= RampUnder)
        {
            // Close under the ramp's end: straight up as at any corner above (SteerToCorner), only up put in.
            if (!s.Flying)
            {
                steering.Reset(s.Facing, MathF.PI / 2);
                return new TripOrder(true, s.Facing, MathF.PI / 2, TripPress.None, false);
            }
            lifting = true;
            return new TripOrder(true, s.Facing, MathF.PI / 2, TripPress.None, false, Lift: true);
        }
        var along = Vector3.Dot(Flat(s.Position - spot), d);
        var wanted = Heading.Of(spot + d * (along + RampPull) - s.Position);
        var pitch = Math.Clamp(MathF.Atan2(rise, left) + ForwardTakeOff.ClimbExtraDegrees * MathF.PI / 180f, -SteepestPitch, SteepestPitch);
        FlyOnFromLift(s, steering, wanted, pitch);
        var (heading, steered) = steering.Step(wanted, pitch, dt);
        return new TripOrder(true, heading, steered, TripPress.None, false);
    }

    /// <summary>
    /// The frame after a lift, over its corner or let go short of it: straight along the way on. A mount going up or down alone has no
    /// heading to come round from, and it goes along the one it is told at once while its model comes round behind; steered round from
    /// the way it faced, it hovered for its heading and pitch.
    /// </summary>
    private void FlyOnFromLift(TripSense s, Steering steering, float wanted, float pitch)
    {
        if (!lifting) return;
        lifting = false;
        // Gone down into water: there it comes round from the way it faces, as before.
        steering.Reset(s.Flying ? wanted : s.Facing, pitch);
    }

    private static Vector3 Flat(Vector3 v) => new(v.X, 0, v.Z);

    private bool SecondTakeOffPress(TripSense s)
    {
        ObserveHop(s);
        if (hop == Hop.Airborne && !s.Busy && airbornePresses < AirbornePressLimit && s.Time >= nextAirbornePress)
        {
            airbornePresses++;
            hop = Hop.FollowUpIssued;
            nextAirbornePress = s.Time + AirborneRetryInterval;
            return true;
        }
        return false;
    }

    private void ObserveHop(TripSense s)
    {
        // A first press has a short window to start its hop. Once aloft, follow the observed hop until landing.
        if (!s.Mounted || s.Flying || s.Diving || hop is (Hop.Pressed or Hop.Crouching) && s.Time - triedAt >= SecondJump)
        {
            hop = Hop.None;
            return;
        }
        hop = s.MoveState switch
        {
            0 when hop == Hop.Pressed => Hop.Pressed,
            1 or 2 when hop is Hop.Pressed or Hop.Crouching => Hop.Crouching,
            3 or 4 when hop is Hop.Pressed or Hop.Crouching or Hop.Airborne => Hop.Airborne,
            _ => Hop.None, // Includes state 5 (landing) and a follow-up that the game accepted.
        };
    }

    /// <summary>
    /// Over the spot (back over it first, facing it before moving: a turn while moving swings wide), the mount is brought
    /// down. Down on the ground: on the spot, the next leg; elsewhere (drifted onto a roof or a ledge beside it), the way
    /// on is worked out again from there, at most <see cref="MostLandedAway"/> times.
    /// </summary>
    private TripOrder Land(TripSense s)
    {
        Hold(s.Time);
        var spot = legs[leg].Points[^1] - new Vector3(0, TripPlanner.Hover, 0);
        if (!s.Flying && !s.Diving)
        {
            Landed(s.Time);
            // Off a plank or an awning there is no way back up on foot: the trip ends rather than working one out (before any re-plan).
            if (Request.LandOnGoal)
            {
                if (Across(s.Position, spot) <= LandOnGoalNear && MathF.Abs(s.Position.Y - spot.Y) <= LandedLevel) NextLeg(s.Time);
                else Fail(L($"Came down away from the landing spot {NavText.Where(spot)}, at {NavText.Where(s.Position)}."));
                return TripOrder.Still();
            }
            if (mapChangedDuringTransfer)
            {
                ReplanAfterMapChange(s.Time);
                return TripOrder.Still();
            }
            if (replanOnLanding)
            {
                Enter(TripPhase.Replanning, s.Time);
                return TripOrder.Still();
            }
            if (Across(s.Position, spot) <= LandedNear && MathF.Abs(s.Position.Y - spot.Y) <= LandedLevel)
            {
                NextLeg(s.Time);
                return TripOrder.Still();
            }
            if (++landedAway > MostLandedAway)
            {
                Fail(L($"Came down away from the landing spot {NavText.Where(spot)} {landedAway} times, last at {NavText.Where(s.Position)}."));
                return TripOrder.Still();
            }
            Note = L($"Came down at {NavText.Where(s.Position)}, not on the landing spot {NavText.Where(spot)}; working out the way on from here.");
            downElsewhere = true;
            Enter(TripPhase.Replanning, s.Time);
            return TripOrder.Still();
        }
        var over = Request.LandOnGoal ? LandOnGoalOver : LandOver;
        if (tries == 0 && Across(s.Position, spot) > over)
        {
            if (s.Time - phaseSince < LandSettle)
            {
                var wanted = Heading.Of(spot - s.Position);
                var (heading, pitch) = Steer(s, true).Step(wanted, 0f, (float)Frame(s));
                return new TripOrder(MathF.Abs(Heading.Wrap(heading - wanted)) <= FlightFacing, heading, pitch, TripPress.None, false);
            }
            // Brought down beside a plank, the mount would land on the ground far below: the trip ends in the air instead.
            if (Request.LandOnGoal)
            {
                Fail(L($"Couldn't get right over the landing spot {NavText.Where(spot)}; not landing beside it."));
                return TripOrder.Still();
            }
        }
        // Still coming down (a high or slow descent): not refused yet, however long the presses ago, within a bound.
        if (float.IsNaN(descentLow) || s.Position.Y < descentLow - Descending)
            (descentLow, descentAt) = (s.Position.Y, s.Time);
        var press = Try(s, LandTry, TripPress.Dismount);
        // A later press for a spot on a plank: only while still right over it (the mount may have drifted after the first).
        if (press == TripPress.Dismount && Request.LandOnGoal && Across(s.Position, spot) > over)
        {
            Fail(L($"Couldn't get right over the landing spot {NavText.Where(spot)}; not landing beside it."));
            return TripOrder.Still();
        }
        if (press == null && s.Time - descentAt < StillAfter && s.Time - phaseSince < LandLongest) return TripOrder.Still();
        if (press == null && Request.LandOnGoal)
        {
            // Landing elsewhere is no use for a spot on a plank: the trip ends with the mount still up.
            LandingRefused = true;
            Fail(L($"Couldn't land at {NavText.Where(spot)}"));
            return TripOrder.Still();
        }
        if (press == null)
        {
            // Still up after Dismount twice: the game won't set the mount down here (Heritage Found's aetheryte base). Bringing it down on
            // the same spot again does nothing, so once the way is worked out again with no landing near this one.
            if (refusedLanding is { } before)
            {
                LandingRefused = true;
                if (Vector3.Distance(before, spot) >= LandingChoice.AwayFromRefused) RefusedAgain = spot;
                Fail(NavText.Where(before) == NavText.Where(spot) ? L($"Couldn't land at {NavText.Where(spot)}")
                    : L($"The game wouldn't let the mount land at {NavText.Where(before)}, nor at {NavText.Where(spot)}."));
                return TripOrder.Still();
            }
            refusedLanding = spot;
            landing = null;
            upAfterRefusal = true;
            Note = L($"The game wouldn't let the mount land at {NavText.Where(spot)}; landing elsewhere.");
            Enter(TripPhase.Replanning, s.Time);
            return TripOrder.Still();
        }
        if (press == TripPress.Dismount) LandPressed(s.Time);
        return TripOrder.Still(press.Value);
    }

    /// <summary>A bounded step: presses at the start of each try; null once both tries have run out.</summary>
    private TripPress? Try(TripSense s, double each, TripPress press)
    {
        if (tries > 0 && s.Time - triedAt < each) return TripPress.None;
        if (tries >= Tries) return null;
        if (s.Occupied) return TripPress.None;
        tries++;
        mountOrJumpPending = press is TripPress.Mount or TripPress.Jump;
        triedAt = s.Time;
        return press;
    }

    private TripOrder PlanFromLaunch(TripSense s, bool reached)
    {
        GroundAfterLaunch = !reached;
        Enter(TripPhase.Replanning, s.Time);
        return Replanning(s);
    }

    internal bool OnPad(Vector3 here, Vector3? before = null)
    {
        // Solution Nine's pads fire within 3.9 yalms (the small pair in the west within 1.9), before the follower reaches the centre.
        // Yield to the ride even if a busy frame took us straight to the landing.
        // In game, only the east outbound pad (10611851) is confirmed to fire this early; the other five lanes are derived, and their
        // PadStop is a guess. If one fires later, the character waits short of it until the link's own wait runs out (the link is then
        // marked unusable for the session). Not measured on those lanes yet.
        var link = ApproachingPad ? legs[leg + 1].Link : Phase == TripPhase.Link ? legs[leg].Link : null;
        var from = before ?? (hasPrevious ? previous : here);
        return link is { Holder.Type: LinkTrigger.Pad } pad
            && (Vector3.Distance(here, pad.From) <= pad.PadStop || pad.NearPadLanding(here)
                || Vector3.Distance(from, pad.From) <= EntranceApproach && MathF.Abs(here.Y - pad.From.Y) > 2);
    }

    private TripOrder Following(TripSense s, Vector3 before)
    {
        var f = follower!;
        var cornerBefore = f.Next;
        // The way on from beside a corner can cut across an edge: after a step aside or a push, which may end within reach of the corner it
        // was made at, and at a sharp one on a mount. With longer strides a mount has overrun the corner before it turns, and would only turn
        // later still.
        f.CornerGround = !f.Flying && (SteppedAside || pushedWays > 0
            || s.Mounted && f.TurnAt(f.Next) > RiddenTurn.SharpCorner && Across(before, s.Position) <= CreepCorridor) ? groundTo : null;
        f.Advance(before, s.Position);
        if (walkingToLaunch)
        {
            if (s.Flying || s.Diving || s.Swimming || request.Mounted && !s.Mounted || s.Time - phaseSince >= launchWalkLimit)
                return PlanFromLaunch(s, false);
            if (f.Arrived) return PlanFromLaunch(s, Vector3.Distance(s.Position, f.End) <= 1);
        }
        if (!f.Flying && WatchWalkOff(s, f)) return Phase == TripPhase.Replanning ? Replanning(s) : TripOrder.Still();
        if (f.OvershotStandingPosition)
        {
            Fail(L("Moved past the standing position."));
            return TripOrder.Still();
        }
        // The last segment may cover the whole swim. Only time the rise at the opening.
        // Arrived stays set after a crossing, so check the current position even after drifting away.
        var surface = legs[leg].Surface;
        var atOpening = surface && (f.Arrived || f.Next == f.Points.Count - 1)
            && Across(s.Position, f.End) <= SurfaceBeside
            && (!s.Diving || s.Position.Y >= f.End.Y - f.Arrive);
        if (!atOpening) surfacingSince = null;
        else
        {
            surfacingSince ??= s.Time;
            if (s.Time - surfacingSince.Value >= SurfaceLimit)
            {
                Fail(L("Took too long to get there."), retryable: true);
                return TripOrder.Still();
            }
            // The diving flag can clear before the position catches up. Surface swimming ignores
            // pitch, so pushing up here could send the character forwards out of the opening.
            if (!s.Diving && s.Position.Y < f.End.Y - f.Arrive) return TripOrder.Still();
            // The rise needs close alignment. Once out, accept the next leg's boarding range.
            var across = s.Diving ? f.Reach : MathF.Max(f.Reach, f.Arrive);
            if (Across(s.Position, f.End) > across)
                return new TripOrder(true, Heading.Of(f.End - s.Position), 0, TripPress.None, false);
            if (s.Diving) return new TripOrder(true, s.Facing, MathF.PI / 2, TripPress.None, false);
        }
        if (surface ? atOpening : f.Arrived || AtTheGoal(f, s.Position) || OverTheSpot(f, s.Position))
        {
            var current = legs[leg];
            if (current.Kind == LegKind.Fly && current.Land)
            {
                Enter(TripPhase.Land, s.Time);
                return TripOrder.Still();
            }
            // At the end of its leg while still falling from a walk-off: nothing further before the landing is confirmed (WatchWalkOff bounds it).
            if (ledgeTaken is { WalkOff: true } && !StandsAtTheEnd(s, f))
            {
                Hold(s.Time);
                return TripOrder.Still();
            }
            NextLeg(s.Time);
            return TripOrder.Still();
        }

        // The character may have become known after this route was installed.
        // Leave any automatic pad or landing above to finish first.
        if (ZoneSnagAt is { } at && !f.Flying && legs[leg].HasShortcut && TripDriver.RecentSnag(at, s.Time)
            && !LeavingLedge && s.MoveState == 0 && !s.Flying && !s.Diving)
        {
            Enter(TripPhase.Replanning, s.Time);
            return Replanning(s);
        }

        var guard = f.Flying ? airGuard : groundGuard;
        // A corner just passed on foot: a sharp one earns a short pause.
        if (f.Next != cornerBefore && !f.Flying && !s.Mounted && f.TurnAt(cornerBefore) > SharpCorner)
            pauseUntil = s.Time + (variation.Exact ? (PauseShortest + PauseLongest) / 2 : PauseShortest + (PauseLongest - PauseShortest) * rng.NextDouble());
        var approachBevel = false;
        // On the mount: a sharp corner is turned in early on an eased curve, moving on (standing only where no curve fits).
        if (!f.Flying && s.Mounted)
        {
            // A step crept on the last frame isn't the mount's riding speed.
            if (!crept) NoteRideSpeed(s, before);
            // A frame that came late in the middle of a curve carried the mount on along one heading: the curve is dropped and the
            // mount stopped for this frame, then turned standing to the way on, so the drift doesn't grow.
            if (curve != null && FrameSoFar(s) > CurveHitch)
            {
                curve = null;
                turningStanding = true;
                afterHitch = true;
                Frame(s);
                guard.Hold(s.Time);
                groundObservableSince = s.Time;
                return TripOrder.Still();
            }
            RiddenCorner(f, s, cornerBefore);
            // At low frame rates one full stride can carry a mount past a sharp corner
            // and outside the map margin. Close the last gap with reduced input instead.
            var frame = FrameSoFar(s);
            var stride = rideSpeed * frame;
            var gap = Across(s.Position, f.Target);
            // At a hairpin that cannot take a curve, leave room to turn. A full stride to the apex
            // would use up the creep's clearance before a slowly turning mount could face the exit.
            var shortCorner = f.Next < f.Points.Count - 1
                && (stride > gap + CreepCorridor && f.TurnAt(f.Next) > RiddenTurn.SharpCorner
                    || stride > f.Reach && stride + f.Reach >= gap && f.TurnAt(f.Next) > RiddenTurn.SharpestCurved);
            // A full stride can clear a shortcut's whole bevel. Once turning on the spot,
            // SteerToCorner owns the reduced input and its time, distance and clearance limits.
            approachBevel = !afterHitch && ShortenBevelStep(f, frame, gap);
            var correctSpot = ReturningToSpot(f, s.Position, gap);
            // Alternating reduced and full input isn't progress. Keep watching a blocked
            // shortcut until the mount actually gets closer, turns or passes the corner.
            var sameStep = f.Next == shortStepCorner && !double.IsNaN(shortStepSince) && gap > shortStepGap - .1f;
            var watchBevel = approachBevel || sameStep && f.AtShortcutBend;
            var slow = shortCorner || correctSpot || approachBevel;
            if (curve == null && !turningStanding && (slow || watchBevel))
            {
                if (!sameStep)
                    (shortStepSince, shortStepCorner, shortStepGap) = (s.Time, f.Next, gap);
                if (s.Time - shortStepSince >= 1)
                {
                    if (watchBevel && !HasOwnSnag) return RetryWithoutShortcut(s);
                    NoHeadway = true;
                    // A fresh plan may choose a different end spot. At a blocked corner let
                    // NavEndRule use its no-headway recovery instead of asking for the same route.
                    Fail(L("Took too long to get there."), retryable: correctSpot || watchBevel);
                    return TripOrder.Still();
                }
                if (slow)
                {
                    Frame(s);
                    guard.Hold(s.Time);
                    // Join a short step near its start. On a longer step pull towards
                    // the last reach instead, so one slow stride can't turn us across it.
                    var along = f.BetweenShortcutBends
                        ? WayOnAhead(f, s.Position, MathF.Max(CreepCorridor / 2, gap - f.Reach)) : null;
                    return Creep(s, along ?? Heading.Of(f.Target - s.Position));
                }
            }
            else shortStepSince = double.NaN;
        }
        if (s.Time < pauseUntil)
        {
            guard.Hold(s.Time);
            groundObservableSince = s.Time;
            return TripOrder.Still();
        }

        // On a forward take-off's ramp: climbing to its end (first, as reaching it leaves the ramp behind and the corner aimed at moves on).
        var ramped = RampClimb(f, s);
        if (ramped == null && ReplanAfterTransfer(s.Time)) return Replanning(s);
        var to = f.Target - s.Position;
        var wanted = Heading.Of(to);
        var turnRate = 0f;
        // Along the curve of a ridden turn under way (until it is left along the way out).
        if (curve != null)
        {
            if (curve.Heading(s.Position, rideSpeed * (float)FrameSoFar(s), f.LeavingShortcutBend) is { } along)
                (wanted, turnRate) = (along, curve.Rate);
            else curve = null;
        }
        else if (s.Mounted && !f.Flying && !turningStanding && f.AtShortcutBend && !f.BetweenShortcutBends
            && HeadingIntoBend(f, s.Position) is { } into)
            (wanted, turnRate) = (into, RiddenTurn.SteerRate);
        // A side step can cover several yalms. Making headway beyond the obstruction, or reaching a
        // different floor, means the recovery worked here. A later stop does not inherit that evidence.
        if (observedRecovery is { } previousBlock && GotPast(previousBlock.Position, previousBlock.Heading, s.Position)) observedRecovery = null;
        if (otherSide is { } last && GotPast(last.From, last.Heading, s.Position)) otherSide = null;
        var order = ramped ?? SteerToCorner(s, f, to, wanted, approachBevel, turnRate);
        if (order.Creep || approachBevel && !order.Move)
        {
            // Neither a standing turn nor its final held frame is evidence of getting stuck.
            guard.Hold(s.Time);
            groundObservableSince = s.Time;
            return order;
        }
        if (Phase == TripPhase.Cruise) Climbing(s, order);
        if (!s.MayLearn || s.Occupied || s.Flying || s.Diving) groundObservableSince = s.Time;
        if (!f.Flying && !s.Occupied && (s.Flying || s.Diving))
        {
            // A walk leg in the air or under water steers level and never comes down to its corners: worked out again from here.
            if (double.IsNaN(walkInAirSince)) walkInAirSince = s.Time;
            else if (s.Time - walkInAirSince >= WalkInAirFor)
            {
                if (++walkInAirReplans > WalkInAirReplans)
                {
                    Fail(L("The mount kept flying while a walking route was followed; try again from the ground."), retryable: true);
                    return TripOrder.Still();
                }
                Enter(TripPhase.Replanning, s.Time);
                return Replanning(s);
            }
        }
        else
        {
            walkInAirSince = double.NaN;
            // Followed as planned (on the ground, or a flight leg in the air): the re-plans for a walk in the air count only in a row.
            if (f.Flying || !s.Flying && !s.Diving) walkInAirReplans = 0;
        }
        if (!f.Flying && (s.Occupied || s.Flying || s.Diving))
        {
            // Mid-jump or mounting: keep steering, but the grounded guard has no evidence here.
            guard.Hold(s.Time);
            return order;
        }
        var went = Flat(s.Position - before);
        var steppingOff = SteppingOffALedge(s, f);
        var pushed = !steppingOff && PushedOffTheMap(s, went, f);
        if (!pushed && !steppingOff && !walkingToLaunch && WayLeavesTheMap(s, went))
        {
            pushedWays++;
            stuckReplan = true;
            Enter(TripPhase.Replanning, s.Time);
            return Replanning(s);
        }
        // No headway shows only over the guard's whole window, a push within a few frames.
        var observed = !f.Flying && s.Time - groundObservableSince >= (pushed ? PushedAfter : StuckLimits.OnFoot.Window.TotalSeconds);
        var open = !f.Flying && openAhead != null && openAhead(s.Position, s.Position + Heading.Direction(wanted) * OpenAheadDistance);
        var verdict = pushed ? guard.Pushed(s.Time, open) : guard.Check(s.Time, f.Remaining(s.Position), s.Position, order.Move ? order.Heading : null, open);
        // Turning in advances the follower past both corners while the mount is still on the curve.
        var snag = verdict != StuckVerdict.Fine
            && (s.Mounted && (f.AtShortcutBend || curve != null && f.LeavingShortcutBend)
                || f.OnShortcut(s.Position, legs[leg].ShortcutLines));
        var noHeadway = guard.Cause is StuckCause.NoHeadway or StuckCause.BlockedWhereOpen;
        var onceMore = noHeadway && !f.Flying && !PreciseFinalCorner(f) && otherSide != null;
        switch (verdict)
        {
            case StuckVerdict.StepAside when walkingToLaunch:
            case StuckVerdict.Fail when walkingToLaunch:
                return PlanFromLaunch(s, false);
            // Pushed towards an edge with the end still some way off, it steps aside like any other walk.
            case StuckVerdict.StepAside when PreciseFinalCorner(f) && (!pushed || Across(s.Position, f.End) <= SpotCorrectionRange):
                Fail(L("Couldn't stand close enough at the end of the walk."));
                return TripOrder.Still();
            case StuckVerdict.StepAside:
                var left = variation.Exact ? asides % 2 == 0 : rng.Next(2) == 0;
                (asideHeading, asideLength, asideClear, asideFor) = (Heading.Wrap(wanted + (left ? 1 : -1) * MathF.PI / 2), float.MaxValue, 0, StepAsideFor);
                otherSide = null;
                if (!f.Flying && groundTo != null)
                {
                    KeepAsideOnTheMap(s, groundTo);
                    if (asideLength > 0) otherSide = (s.Position, wanted, Heading.Wrap(asideHeading + MathF.PI));
                    // A new way would lead back into the push, with nothing left between it and the edge, unless it leaves out a shortcut.
                    else if (pushed && (!snag || HasOwnSnag)) return StopAtTheEdge(s);
                }
                return StepAside(s, f, wanted, observed, snag, pushed);
            case StuckVerdict.Fail when snag && !HasOwnSnag && noHeadway:
                // A plain stretch may already have used the step aside before this shortcut was planned.
                return RetryWithoutShortcut(s);
            // The map can't tell a side that is shut from the open one: the other is tried before giving up.
            case StuckVerdict.Fail when onceMore && ToTheOtherSide(s):
                otherSide = null;
                return StepAside(s, f, wanted, observed, snag, pushed);
            // No room there: a new way from where the character has slid to by now may still lead past. Not at an edge: it would only be
            // pushed on over it.
            case StuckVerdict.Fail when onceMore && !pushed:
                otherSide = null;
                stuckReplan = true;
                Enter(TripPhase.Replanning, s.Time);
                return Replanning(s);
            case StuckVerdict.Fail when pushed:
                return StopAtTheEdge(s);
            case StuckVerdict.Fail:
                NoHeadway = noHeadway;
                if (NoHeadway && observed && observedRecovery is { Shut: true } recovery && MathF.Abs(Heading.Wrap(wanted - recovery.Heading)) <= MathF.PI / 2)
                    GroundFailure = (guard.Cause, wanted);
                Fail(guard.Cause switch
                {
                    StuckCause.SteeredElsewhere => L("Something else is steering the character at the same time (another plugin?); stopped."),
                    StuckCause.BlockedWhereOpen => L($"The way is blocked at {NavText.Where(s.Position)} where the map has it open: most likely a closed gate or door."),
                    _ => L($"Stuck at {NavText.Where(s.Position)}; a step aside and a new path didn't help."),
                });
                return TripOrder.Still();
        }
        return f.Flying ? order : WithSprint(order, s, f);
    }

    /// <summary>
    /// Pushed towards an edge with no step left. Not a stuck spot to remember: a crate beside a cliff may be gone by the next trip, or be
    /// passed on its other side.
    /// </summary>
    private TripOrder StopAtTheEdge(TripSense s)
    {
        NoHeadway = AtAnEdge = true;
        Fail(L($"Something in the way at {NavText.Where(s.Position)} pushes the character towards the edge of the path; stopped there."));
        return TripOrder.Still();
    }

    /// <summary>A push this near (yalms, a gate's width) to where a way that is shut was seen is at the same thing.</summary>
    internal const float SamePlace = 3f;

    /// <summary>A step aside as drawn or chosen (<see cref="asideHeading"/>, <see cref="asideLength"/>, <see cref="asideFor"/>), and then a new way.</summary>
    private TripOrder StepAside(TripSense s, PathFollower f, float wanted, bool observed, bool snag, bool pushed)
    {
        if (!f.Flying) observedRecovery = observed ? (s.Position, wanted, !pushed
            || observedRecovery is { Shut: true } shut && Across(s.Position, shut.Position) <= SamePlace) : null;
        asideIssued = asideOnGround = false;
        asides++;
        asideFrom = s.Position;
        stuckReplan = true;
        asideForShortcut = snag;
        if (snag) BlockShortcut(s);
        // Stuck on the way to the varied spot: what blocks it is likely there, and the draws (keyed on the goal) would give it again.
        if (ToEndSpot && leg == legs.Count - 1) (blockedEnd, endSpot) = (endSpot, null);
        // So is the landing drawn for the way, once the trip has been on its flight: getting stuck there or after is evidence
        // against it, and the draws would give it again. Stuck on foot before any take-off (also on a walk re-planned from there)
        // says nothing about where a flight comes down.
        if (landing != null && flightReached) (blockedLanding, landing) = (landing, null);
        Enter(TripPhase.StepAside, s.Time);
        // At an edge it sets off along its own way at once: easing round from the old one would push on over the edge first.
        if (pushed) Steer(s, false).Reset(asideHeading);
        return TripOrder.Still();
    }

    /// <summary>A stride this far off the way it was sent along (radians), at no more than this share of the walk's own pace, is a push.</summary>
    private const float PushedAside = 30f * MathF.PI / 180f, PushedPace = 0.9f;
    /// <summary>So soon after a pause, a creep or a jump in the heading (seconds, and frames: one can be long) a slow stride another way may still be that one's.</summary>
    private const double PushedAfter = 0.1;
    private const int PushedAfterFrames = 3;

    /// <summary>
    /// Something the map doesn't know (a crate, a cart) stands on the way and pushes the character along its side, and another stride like the
    /// last would push it off the map's ground and over the edge of a cliff path or a pier (<see cref="FallsAway"/>). A push slows the walk
    /// down; a walk close along the edge goes on at full pace, and a turn that comes some frames late, slower or not, stays within what the way
    /// has turned through.
    /// </summary>
    private bool PushedOffTheMap(TripSense s, Vector3 stride, PathFollower f)
    {
        if (f.Flying || groundTo == null || s.Swimming) return false;
        beenOnTheMap = beenOnTheMap || groundTo(s.Position, s.Position);
        if (!beenOnTheMap && !fromAnEdge || s.MoveState != 0 || sent is not { } last) return false;
        var aside = OffTheOrder(stride) >= PushedAside && !FollowsLate(stride, last.Heading);
        var push = aside && groundSpeed <= OwnPace(s) * PushedPace && s.Time - last.Since >= PushedAfter && last.Frames >= PushedAfterFrames;
        if (push) pushedAside = true;
        else if (!aside && BesideTheWay(f, s.Position) <= CreepCorridor) pushedAside = false;
        return push && !groundTo(s.Position, s.Position + stride) && FallsAway(s.Position, Heading.Of(stride));
    }

    /// <summary>The headings the character was sent along within <see cref="PushedAfter"/>, oldest first; empty after a pause or a creep.</summary>
    private readonly Queue<(double At, float Heading)> ordered = new();

    /// <summary>The stride lies within what the way has turned through of late: the character only comes round some frames behind it.</summary>
    private bool FollowsLate(Vector3 stride, float heading)
    {
        var (least, most) = (0f, 0f);
        foreach (var sentAlong in ordered)
        {
            var off = Heading.Wrap(sentAlong.Heading - heading);
            (least, most) = (MathF.Min(least, off), MathF.Max(most, off));
        }
        var went = Heading.Wrap(Heading.Of(stride) - heading);
        return went > least - PushedAside && went < most + PushedAside;
    }

    /// <summary>Whether the ground falls away just ahead, by the game's collision; without one to ask (a test), where the map's ground ends it does.</summary>
    private bool FallsAway(Vector3 at, float heading) => solid == null || OpenDrop.Ahead(solid, at, heading, beyondTheMap: fromAnEdge && !beenOnTheMap);

    /// <summary>The map is asked this far ahead (yalms) whether the way comes back onto it: its border runs ragged.</summary>
    private const float WayAhead = 1.5f;
    private const int MostPushedWays = 3;

    /// <summary>
    /// A push has left the character where its way now leads off the map, over the edge: a mount that had already turned for the bend slips
    /// past the crate and cuts the corner. It isn't pushed any more, so a new way from there does, without a step aside.
    /// </summary>
    private bool WayLeavesTheMap(TripSense s, Vector3 stride)
        => pushedAside && pushedWays < MostPushedWays && groundTo != null && s.MoveState == 0 && !s.Swimming && sent is { } last && !groundTo(s.Position, s.Position + stride)
           && !groundTo(s.Position, s.Position + Heading.Direction(last.Heading) * WayAhead)
           && FallsAway(s.Position, last.Heading);

    /// <summary>The way goes off a ledge on purpose here: within a stride or two of its edge, and past it, the map's ground ends as planned.</summary>
    private bool SteppingOffALedge(TripSense s, PathFollower f)
        => legs[leg].Drop is >= 0 and var drop && (f.Next > drop || f.Next == drop && Across(s.Position, f.Target) <= WayAhead);

    /// <summary>How far a stride went off the way the character was sent along (radians); NaN where it stood or wasn't sent at full push.</summary>
    private float OffTheOrder(Vector3 stride)
        => sent is { } last && stride.Length() >= 1e-4f ? MathF.Abs(Heading.Wrap(Heading.Of(stride) - last.Heading)) : float.NaN;

    /// <summary>The trip has got past the place it stuck at, headed <paramref name="heading"/>: well beyond it, on another floor or far away.</summary>
    private static bool GotPast(Vector3 stuck, float heading, Vector3 at)
    {
        var moved = at - stuck;
        return Vector3.Dot(moved, Heading.Direction(heading)) > 1.5f || MathF.Abs(moved.Y) > 1.5f || moved.LengthSquared() > 16f * 16f;
    }

    private void BlockShortcut(TripSense s)
    {
        ShortcutSnagAt ??= s.Time;
        CancelQuery();
        // A retarget released before the snag may still come back with the
        // shortcut. Give the recovery a fresh request so OwnsQuery rejects it.
        if (unfinishedRetarget.HasValue) request = request with { From = s.Position };
    }

    // Choose the best route afresh without shortcuts. Keep the ordinary step-aside budget as it is.
    private TripOrder RetryWithoutShortcut(TripSense s)
    {
        BlockShortcut(s);
        stuckReplan = true;
        Enter(TripPhase.Replanning, s.Time);
        return Replanning(s);
    }

    /// <summary>The mount's speed on the ground, from the last frame's step (kept while it stands or a frame is long).</summary>
    private void NoteRideSpeed(TripSense s, Vector3 before)
    {
        var dt = double.IsNaN(lastTime) ? 0 : s.Time - lastTime;
        if (dt is > 0 and < 0.2 && Across(s.Position, before) / (float)dt is var speed and > 1f) (rideSpeed, rideSpeedSeen) = (speed, true);
    }

    // A single late update has already taken its stride. If the other two frames
    // were short, don't predict another pair of late strides at the next bend.
    private bool IsolatedLateFrame(double frame)
    {
        if (frame > CurveHitch || previousFrame > CurveHitch || earlierFrame > CurveHitch) return false;
        var late = 0;
        if (frame > LongestRidingFrame) late++;
        if (previousFrame > LongestRidingFrame) late++;
        if (earlierFrame > LongestRidingFrame) late++;
        return late == 1;
    }

    // At riding speed a late frame can cross the first corner. Aim along the
    // next checked step and, on a very short step, just into the checked exit.
    private float? HeadingIntoBend(PathFollower path, Vector3 position)
    {
        var lead = rideSpeed * LateStrideSeconds - Across(path.Target, position);
        if (lead <= 0) return null;
        var end = path.Points[path.Next + 1];
        var on = Flat(end - path.Target);
        var length = on.Length();
        if (length <= .001f) return null;
        var aim = path.Target + on * MathF.Min(1, MathF.Min(lead, path.Reach) / length);
        if (lead > length && path.Next + 2 < path.Points.Count)
        {
            var exit = Flat(path.Points[path.Next + 2] - end);
            var available = exit.Length();
            if (available > .001f) aim = end + exit * MathF.Min(1, MathF.Min(lead - length, path.Reach) / available);
        }
        return Heading.Of(aim - position);
    }

    private bool ShortenBevelStep(PathFollower path, double frame, float gap)
    {
        if (!path.AtShortcutBend) return false;
        // A single longer frame can cover both bends if the step between them is tiny.
        // Only reserve a whole stride when it could run past the second bend.
        var between = path.BetweenShortcutBends;
        if (between && gap < path.Reach) return true;
        // Only a gentle approach can start turning into the next step at full speed.
        // A sharp first corner needs the same clearance as the exit.
        var step = path.TightShortcutBend ? 0f : Across(path.Target, path.Points[path.Next + 1]);
        var room = Math.Clamp(step, CreepCorridor, path.Reach);
        if (rideSpeed * LateStrideSeconds > gap + step + room) return true;
        if (rideSpeed * frame > gap + CreepCorridor) return true;
        // Between bends we've already reserved a late stride to the exit. On
        // approach allow two strides on uneven frames, one at steady 15 FPS.
        var longest = Math.Max(frame, Math.Max(previousFrame, earlierFrame));
        var change = rideSpeed * Math.Max(Math.Abs(frame - previousFrame), Math.Abs(previousFrame - earlierFrame));
        var reserve = 2 * longest;
        if (IsolatedLateFrame(frame) || longest <= LongestRidingFrame && (between || change <= path.Reach * CreepInput))
            reserve = Math.Min(reserve, LongestRidingFrame);
        if (rideSpeed * reserve <= gap + CreepCorridor) return false;
        // Start within one reach diameter, plus the observed change on uneven frames.
        return gap < 2 * path.Reach + change;
    }

    /// <summary>
    /// A sharp corner on the mount the planner left plain (<see cref="RiddenTurn"/>), turned while moving where a curve fits, the
    /// corner left behind as the turn starts:
    /// <list type="number">
    /// <item>on an eased curve inside the corner, started its lead (and half a frame's step) before it, cut as deep as the drawn share
    /// of the room the map shows there allows (<see cref="TurnCut"/>);</item>
    /// <item>where the room inside is too little (a corner hugging a wall), on the curve that swings out to the open side, as far as the
    /// map shows room for (<see cref="TripLeg.TurnOut"/>, <see cref="RiddenTurn.Swing"/>);</item>
    /// <item>where neither fits, on the inside curve that does fit, at the faster rate it needs, up to <see cref="RiddenTurn.FastestRate"/>
    /// for that corner only.</item>
    /// </list>
    /// One turn at a time: a corner whose lead comes while another curve is under way, or that the way left before it is too short
    /// for, is passed at its point and turned standing, as is every pinned corner (a crossing's run-up, a lift's lead-in, a walk-over,
    /// an exact end's last stretch: they keep their exact line) and one where no curve fits. The steering hands the game a direction
    /// only, and whether a mount can be ridden slower without dropping to a walk isn't known, so it isn't slowed: turning on the spot
    /// is the last resort, as a creep round (<see cref="Creep"/>: the game turns a mount only while it gets movement input; at a pinned
    /// corner without one, the steering coming round standing).
    /// </summary>
    private void RiddenCorner(PathFollower f, TripSense s, int cornerBefore)
    {
        if (turningStanding) return;
        var pins = legs[leg].Pinned;
        // A sharp corner passed at its point (not turned in for): turned standing there.
        var bends = f.ShortcutBends;
        if (f.Next != cornerBefore && (PassedTurn(f.Points, cornerBefore, pins) > RiddenTurn.SharpCorner || bends.Contains(cornerBefore)))
        {
            curve = null;
            turningStanding = true;
            standingPinned = pins.Contains(cornerBefore);
            return;
        }
        // The map measured the pair as a whole. If its curve didn't fit,
        // the second bend has no separate clearance for a moving turn.
        if (curve != null || f.BetweenShortcutBends) return;
        if (RiddenTurn.CornerAt(f.Points, f.Next, pins) is not { Turn: > RiddenTurn.SharpCorner and <= RiddenTurn.SharpestCurved } k) return;
        var joined = bends.Contains(k.First + 1);
        if (joined)
        {
            var current = FrameSoFar(s);
            var frame = Math.Max(previousFrame, current);
            if (frame > LongestRidingFrame && IsolatedLateFrame(current)) frame = LongestRidingFrame;
            var limit = frame <= LongestRidingFrame ? 2 * f.Reach : f.Reach + CreepCorridor;
            if (rideSpeed * frame > limit) return;
        }
        var away = Across(s.Position, k.Apex);
        var halfStep = rideSpeed * (float)Math.Max(FrameSoFar(s), 1 / 60.0) / 2;
        var (most, room) = TurnMost(f, s, k);
        if (joined) most = MathF.Min(most, RiddenTurn.JoinedRoom(k, room));
        var least = RiddenTurn.LeastCut(k.Turn, rideSpeed);
        if (least <= most)
        {
            var cut = TurnCut(k, least, most);
            if (joined)
            {
                // A shallow turn's apex can be past the first bend. Start before the follower
                // passes it, allowing one stride, and stay inside the room the map checked.
                var lead = RiddenTurn.JoinedLead(f.Points, k, least, f.Reach, rideSpeed);
                cut = MathF.Min(most, MathF.Max(cut, RiddenTurn.CutFor(k.Turn, lead)));
            }
            if (away > RiddenTurn.Lead(k.Turn, cut) + halfStep) return;
            // Within its lead: turned in now, no deeper than the way left before the corner allows; standing if that is too little.
            var fitted = MathF.Min(cut, RiddenTurn.CutFor(k.Turn, MathF.Max(away, 0) + halfStep));
            if (fitted < least * 0.98f) return;
            Turn(f, k, RiddenTurn.Ride(k.Before, k.Apex, k.After, fitted));
            return;
        }
        // Too little room inside: swung out where the map has room outside, started over its whole approach.
        if (Swing(f, s, k, room - RiddenTurn.SafeCut, least) is { } swing)
        {
            var lead = RiddenTurn.SwingLead(k.Turn, swing.Cut, swing.Out);
            if (away > lead + halfStep) return;
            if (away >= lead - halfStep - SwingLate)
            {
                Turn(f, k, RiddenTurn.Swing(k.Before, k.Apex, k.After, swing.Cut, swing.Out));
                return;
            }
        }
        // The inside curve that fits, at the rate it needs (up to the fastest), before standing.
        if (most <= 0 || away > RiddenTurn.Lead(k.Turn, most) + halfStep) return;
        var tight = MathF.Min(most, RiddenTurn.CutFor(k.Turn, MathF.Max(away, 0) + halfStep));
        var peak = RiddenTurn.PeakRate(k.Turn, tight, rideSpeed);
        if (peak > RiddenTurn.FastestRate) return;
        Turn(f, k, RiddenTurn.Ride(k.Before, k.Apex, k.After, tight, RiddenTurn.SteerRateFor(peak)));
    }

    /// <summary>
    /// How sharply the way turns at a corner just passed: a pinned corner on its own (passed exactly), any other as the turn-in judges it
    /// (<see cref="RiddenTurn.CornerAt"/>, never joined across a pinned corner).
    /// </summary>
    private static float PassedTurn(IReadOnlyList<Vector3> points, int c, IReadOnlySet<int> pins)
    {
        if (c <= 0 || c >= points.Count - 1) return 0;
        return pins.Contains(c) ? RiddenTurn.TurnAt(points[c - 1], points[c], points[c + 1]) : RiddenTurn.CornerAt(points, c, pins)?.Turn ?? 0;
    }

    /// <summary>The turn at a corner starts on its curve: its corners (a bevelled corner has several) are left behind.</summary>
    private void Turn(PathFollower f, TurnCorner k, RiddenCurve on)
    {
        curve = on;
        for (var i = k.First; i <= k.Last; i++) f.PassCorner();
    }

    /// <summary>A swung curve is still started this much (and half a frame's step) inside its lead; later, the corner isn't swung.</summary>
    private const float SwingLate = 0.5f;

    /// <summary>
    /// How deep a ridden corner may be cut at most: the map's room inside it (<see cref="TripLeg.TurnRoom"/>, else the corner's safe cut, <see cref="RiddenTurn.Safe"/>), no
    /// deeper than lets the turn end where the way stops running straight (<see cref="RiddenTurn.WayAfter"/>), and, where the way on
    /// also fits the next sharp corner's own least turn, leaving that much of it to it. The room is handed back too.
    /// </summary>
    private (float Most, float Room) TurnMost(PathFollower f, TripSense s, TurnCorner k)
    {
        var room = legs[leg].TurnRoom.TryGetValue(k.First, out var shown) ? shown : RiddenTurn.Safe(k);
        var after = WayOn(f, s, k, RiddenTurn.LeastCut(k.Turn, rideSpeed));
        return (MathF.Min(room, RiddenTurn.CutFor(k.Turn, after)), room);
    }

    /// <summary>
    /// How far the way runs on straight after a corner's apex for its turn: up to the next bend (<see cref="RiddenTurn.WayAfter"/>), less
    /// the next sharp corner's own least lead (with a frame's step and a little more to spare: the next turn starts only once this one
    /// is seen over) where what is left still fits this turn's least lead (<paramref name="least"/>).
    /// </summary>
    private float WayOn(PathFollower f, TripSense s, TurnCorner k, float least)
    {
        var pins = legs[leg].Pinned;
        var (after, n) = RiddenTurn.WayAfter(f.Points, k, pins);
        if (RiddenTurn.CornerAt(f.Points, n, pins) is { Turn: > RiddenTurn.SharpCorner and <= RiddenTurn.SharpestCurved } next)
        {
            var nextLead = RiddenTurn.Lead(next.Turn, RiddenTurn.LeastCut(next.Turn, rideSpeed)) + Across(next.Apex, f.Points[n]) + rideSpeed * (float)FrameSoFar(s) + 0.1f;
            if (after - nextLead >= RiddenTurn.Lead(k.Turn, least)) return after - nextLead;
        }
        return after;
    }

    /// <summary>
    /// How deep a ridden corner is cut on the inside: the least cut that keeps the eased turn under its cap at the mount's speed, plus
    /// a share of the room above it up to <paramref name="most"/> (<see cref="TurnMost"/>), drawn per corner from the trip's seed (the
    /// middle in exact mode), at most <see cref="RiddenTurn.CutVary"/>.
    /// </summary>
    private float TurnCut(TurnCorner k, float least, float most)
    {
        var share = variation.Exact ? 0.5f : (float)variation.At(TripStream.RiddenCut, k.Apex).NextDouble();
        return least + share * MathF.Min(most - least, RiddenTurn.CutVary);
    }

    /// <summary>
    /// The swung curve for a corner with too little room inside (<see cref="RiddenTurn.Swing"/>): its innermost point at the depth the
    /// map showed inside (<paramref name="inside"/>, the corner itself for one hugging a wall), swung out by the smallest of
    /// <see cref="RiddenTurn.SwingTries"/> that gives the turn its least cut (<paramref name="least"/>) within the swing room the map
    /// showed (<see cref="TripLeg.TurnOut"/>), its approach and its way back fitting the way before and after the corner. Null where none does.
    /// </summary>
    private (float Cut, float Out)? Swing(PathFollower f, TripSense s, TurnCorner k, float inside, float least)
    {
        if (k.Turn > RiddenTurn.SwingMost || !legs[leg].TurnOut.TryGetValue(k.First, out var wide)) return null;
        inside = MathF.Max(inside, 0);
        var after = WayOn(f, s, k, least);
        var before = RiddenTurn.WayBefore(f.Points, k, legs[leg].Pinned);
        foreach (var swing in RiddenTurn.SwingTries)
        {
            if (swing > wide + 1e-3f) break;
            if (inside + swing < least) continue;
            var lead = RiddenTurn.SwingLead(k.Turn, inside + swing, swing);
            return lead <= after && lead <= before ? (inside + swing, swing) : null;
        }
        return null;
    }

    private TripOrder SteerToCorner(TripSense s, PathFollower path, Vector3 to, float wanted, bool approachBevel, float turnRate)
    {
        // Request the first checked heading immediately on ordinary ground legs. A mount may
        // still take time to turn, but the steering adds no extra swing from the old facing.
        var ordinaryWalk = !path.Flying && !walkingToLaunch && !PreciseFinalCorner(path);
        var steering = Steer(s, path.Flying, ordinaryWalk ? wanted : null);
        var dt = (float)Frame(s);
        if (path.CanPassVertically(s.Position, lift: s.Flying))
        {
            // Directly above or below, any horizontal steering turns the mount back towards its own drift. In the air the climb or dive
            // is a lift: put in straight (the order's pitch, no push), and the steering set for the way on once it is over
            // (FlyOnFromLift). Anywhere else (under water, or a mount come down onto water or ground mid-flight) it keeps its push along the
            // facing: whether the game moves a swimmer on up or down alone is unconfirmed, and walking or swimming takes no up at all.
            var vertical = MathF.CopySign(MathF.PI / 2, to.Y);
            flightHeld = false;
            if (!s.Flying)
            {
                lifting = false;
                steering.Reset(s.Facing, vertical);
                return new TripOrder(true, s.Facing, vertical, TripPress.None, false);
            }
            lifting = true;
            return new TripOrder(true, s.Facing, vertical, TripPress.None, false, Lift: true);
        }

        if (!path.Flying && turningStanding)
        {
            // At a bevel the mount can still be beside the first bend. Pull it onto the exit within one
            // reach diameter or one long stride, then aim down the rest of the stretch.
            var joined = !afterHitch && (path.BetweenShortcutBends || path.LeavingShortcutBend);
            var pull = joined ? MathF.Max(2 * path.Reach, rideSpeed * dt) : WayPull;
            var on = WayOnAhead(path, s.Position, pull) ?? wanted;
            if (standingPinned)
            {
                // A pinned corner (a crossing's run-up, a lift's lead-in, a walk-over) is a narrow exact spot: no creep, which would carry
                // the mount off its line. The steering comes round standing, and the mount sets off headed along the way on.
                var (round, _) = steering.Step(on, 0, dt);
                if (MathF.Abs(Heading.Wrap(round - on)) > RiddenFacing) return new TripOrder(false, round, 0, TripPress.None, false);
            }
            else
            {
                // Turned on the spot by a creep (the game turns the mount only while it gets movement input), until it really faces the
                // way on, bounded in time and distance, and never carried further off the way than the margin the map keeps off the wall.
                if (double.IsNaN(creepSince))
                {
                    StartCreep(s);
                    creepBeside = BesideTheWay(path, s.Position);
                }
                var faces = MathF.Abs(Heading.Wrap(on - s.Facing)) <= RiddenFacing;
                var step = rideSpeed * CreepInput * MathF.Max(dt, 1 / 60f);
                var outside = BesideTheWay(path, s.Position) + step > MathF.Max(CreepCorridor, creepBeside);
                if (!faces && !outside && s.Time - creepSince < CreepMost && Across(s.Position, creepFrom) < CreepFarthest)
                    return Creep(s, on);
                EndCreep(s, faces ? "ridden corner: faces the way on" : outside ? "ridden corner: at the margin of the way" : "ridden corner: bound reached");
            }
            // Stopped after a long frame mid-curve, beside the way: it sets off straight for the way on, not a few degrees off it, which
            // would carry it further out.
            // A creep can also end at the clearance limit before the mount faces the exit.
            // Resume on the checked segment rather than carrying the old heading into the wall.
            if (joined) wanted = on;
            steering.Reset(afterHitch ? wanted : on);
            turningStanding = standingPinned = afterHitch = false;
            creepSince = double.NaN;
            // The turn is over. If a full stride would miss the next bend, let the approach
            // choose the step on the next frame, with a fresh position and frame duration.
            if (approachBevel) return TripOrder.Still();
        }
        var pitch = path.Flying ? Math.Clamp(Heading.Pitch(to), -SteepestPitch, SteepestPitch) : 0f;
        FlyOnFromLift(s, steering, wanted, pitch);
        var (heading, steeredPitch) = steering.Step(wanted, pitch, dt, path.Flying ? 0 : turnRate);
        if (walkingToLaunch && path.Next == path.Points.Count - 1 || PreciseFinalCorner(path))
        {
            // On a narrow ledge, line up before walking the last short segment. Steer directly to its mapped end.
            var aligned = MathF.Abs(Heading.Wrap(heading - wanted)) <= MathF.PI / 36f;
            return new TripOrder(aligned, aligned ? wanted : heading, 0, TripPress.None, false);
        }
        // On a steep climb the pitch alone can look well aligned even when pointing away from the corner. A mount held to turn sets
        // off again only once it faces the way within FlightResume: at the same bound it set off at the edge and was held again
        // the next frames as the way swung on (a hover and a jolt at each corner).
        var facing = flightHeld ? FlightResume : FlightFacing;
        var move = !path.Flying ||
            (MathF.Abs(Heading.Wrap(heading - wanted)) <= facing &&
             Vector3.Dot(Heading.Direction(heading, steeredPitch), to) >= to.Length() * (flightHeld ? MinResumeAlignment : MinFlightAlignment));
        flightHeld = path.Flying && !move;
        return new TripOrder(move, heading, steeredPitch, TripPress.None, false);
    }

    /// <summary>
    /// After a corner passed at its point: the heading for a point <see cref="WayPull"/> ahead on the way on from beside it (a corner is
    /// passed within the follower's reach of it, so a mount turned to the way's far end would ride on beside it all the way). Null where
    /// the way on is shorter than that.
    /// </summary>
    private const float WayPull = 2f;

    /// <summary>
    /// A creep at a ridden corner keeps within this of the way (in or on, across): the lines the planner checked keep the map's margin
    /// off the edge of walkable ground (0.4 yalms), and a creep never comes nearer the real wall than that. A starting value.
    /// </summary>
    internal const float CreepCorridor = 0.35f;

    /// <summary>How far, across, <paramref name="at"/> lies off the way round the corner last passed: the stretch into it and the stretch on.</summary>
    private static float BesideTheWay(PathFollower f, Vector3 at)
    {
        var p = new Vector2(at.X, at.Z);
        var best = float.MaxValue;
        for (var i = Math.Max(1, f.Next - 1); i <= Math.Min(f.Points.Count - 1, f.Next); i++)
        {
            var a = new Vector2(f.Points[i - 1].X, f.Points[i - 1].Z);
            var ab = new Vector2(f.Points[i].X, f.Points[i].Z) - a;
            var t = ab.LengthSquared() < 1e-8f ? 0 : Math.Clamp(Vector2.Dot(p - a, ab) / ab.LengthSquared(), 0f, 1f);
            best = MathF.Min(best, Vector2.Distance(p, a + ab * t));
        }
        return best == float.MaxValue ? 0 : best;
    }

    private static float? WayOnAhead(PathFollower f, Vector3 at, float pull)
    {
        if (f.Next <= 0 || f.Next >= f.Points.Count) return null;
        var (from, to) = (f.Points[f.Next - 1], f.Points[f.Next]);
        var way = Flat(to - from);
        if (way.LengthSquared() < 1e-6f) return null;
        var d = Vector3.Normalize(way);
        var ahead = MathF.Max(Vector3.Dot(Flat(at - from), d), 0) + pull;
        return ahead >= way.Length() ? null : Heading.Of(from + d * ahead - at);
    }

    /// <summary>
    /// A step aside on the ground goes only where the map has ground all the way (not off a pier or a cliff path), and as far as it has it,
    /// up to a whole step: to the side drawn where that has <see cref="AsideEnough"/>, else to the other, and first of all to one where it
    /// can end <see cref="AsideClear"/> short of the edge. Where neither has <see cref="AsideEnough"/> (a narrow street) a shorter one is
    /// made, the side drawn first again; with no room for <see cref="AsideLeast"/> on either the step has no length and the way is worked
    /// out again at once.
    /// </summary>
    private void KeepAsideOnTheMap(TripSense s, GroundTo ground)
    {
        var (drawn, other) = (asideHeading, Heading.Wrap(asideHeading + MathF.PI));
        var whole = AsideSpeed(s) * (float)StepAsideFor;
        if (AsideRoom(s, ground, drawn, whole, AsideEnough, AsideClear) || AsideRoom(s, ground, other, whole, AsideEnough, AsideClear)
            || AsideRoom(s, ground, drawn, whole, AsideEnough) || AsideRoom(s, ground, other, whole, AsideEnough)
            || AsideRoom(s, ground, drawn, AsideEnough, AsideLeast) || AsideRoom(s, ground, other, AsideEnough, AsideLeast)) return;
        (asideHeading, asideLength) = (drawn, 0);
    }

    private static float AsideSpeed(TripSense s) => s.Mounted ? TripTimeModel.StartingRideSpeed : TripTimeModel.StartingRunSpeed;

    /// <summary>
    /// The longest step from <paramref name="most"/> down to <paramref name="least"/> yalms the map has ground for on this side, and for
    /// <paramref name="clear"/> yalms beyond its end, becomes the step aside.
    /// </summary>
    private bool AsideRoom(TripSense s, GroundTo ground, float heading, float most, float least, float clear = 0)
    {
        var towards = Heading.Direction(heading);
        for (var length = most; length >= least; length *= AsideShorter)
        {
            if (!ground(s.Position, s.Position + towards * (length + clear))) continue;
            (asideHeading, asideLength, asideClear) = (heading, length, clear);
            return true;
        }
        return false;
    }

    /// <summary>
    /// The step to the side the last one didn't take: back past where that one began and on beyond it, so it gets the time for the way back
    /// as well. It stops short of an edge as far as that leaves it <see cref="AsideBeyond"/>. False where the map has no ground that far.
    /// </summary>
    private bool ToTheOtherSide(TripSense s)
    {
        var (from, _, side) = otherSide!.Value;
        var back = MathF.Max(0, Vector3.Dot(from - s.Position, Heading.Direction(side)));
        asideFor = StepAsideFor + back / AsideSpeed(s);
        if (!AsideRoom(s, groundTo!, side, AsideSpeed(s) * (float)asideFor, back + AsideLeast)) return false;
        if (groundTo!(s.Position, s.Position + Heading.Direction(side) * (asideLength + AsideClear))) asideClear = AsideClear;
        else if (MathF.Min(AsideClear, asideLength - back - AsideBeyond) is var cut and > 0) (asideLength, asideClear) = (asideLength - cut, cut);
        return true;
    }

    /// <summary>
    /// Another stride like the last would carry the step aside off the map's ground: turning into it, the character (a mount most of all)
    /// first slides on the way it was going. Asked once it has stood on that ground; pressed against a wall it may begin beside it. A step
    /// that is to end short of the edge stops that far before it, once it is <see cref="AsideLeast"/> on.
    /// </summary>
    private bool AsideLeavesGround(TripSense s, Vector3 before)
    {
        if (groundTo == null || s.Flying || s.Diving) return false;
        asideOnGround |= groundTo(s.Position, s.Position);
        var stride = s.Position - before;
        if (Across(s.Position, asideFrom) > AsideLeast && Across(s.Position, before) > 1e-3f) stride += Vector3.Normalize(stride) * asideClear;
        return asideOnGround && !groundTo(s.Position, s.Position + stride);
    }

    private TripOrder SteppingAside(TripSense s, Vector3 before)
    {
        // The game reports last frame's input. The first step is still to be issued.
        if (asideIssued && (!s.MayLearn || s.Occupied || s.Flying || s.Diving)) observedRecovery = null;
        // Over when its time is up, or when another stride like the last would carry it further than the map has ground for it.
        if (s.Time - phaseSince >= asideFor || Across(s.Position, asideFrom) + Across(s.Position, before) >= asideLength || AsideLeavesGround(s, before))
        {
            if (!asideIssued) observedRecovery = null;
            Enter(TripPhase.Replanning, s.Time);
            return Replanning(s);
        }
        var inAir = s.Flying || s.Diving;
        asideIssued = true;
        // In the air: aside and up a little.
        var (heading, pitch) = Steer(s, inAir).Step(asideHeading, inAir ? 0.5f : 0f, (float)Frame(s));
        return new TripOrder(true, heading, pitch, TripPress.None, false);
    }

    private TripOrder Replanning(TripSense s)
    {
        Hold(s.Time);
        if (!OnItsFeet(s) && (awaitFeet || recovering))
        {
            // It stood, and slid off again: what was asked from there is void.
            if (!awaitFeet)
            {
                awaitFeet = true;
                feetSince = s.Time;
                CancelQuery();
            }
            // Asked again from the air, a trip would plan from a spot nobody stands on: only one that flies by now may be.
            if (s.Time - feetSince >= FeetLimit)
                Fail(L("The character did not reach the ground after leaving the ledge."), retryable: s.Flying || !recovering);
            return TripOrder.Still();
        }
        awaitFeet = false;
        if (upAfterRefusal && !s.Flying && !s.Diving)
        {
            // The mount came down after all, late: no refusal. The way on is worked out from the ground (a new request replaces the
            // one asked in the air, which would take off again).
            var spot = refusedLanding ?? s.Position;
            (refusedLanding, upAfterRefusal) = (null, false);
            downElsewhere = true;
            Note = L($"Came down at {NavText.Where(s.Position)}, not on the landing spot {NavText.Where(spot)}; working out the way on from here.");
            Enter(TripPhase.Replanning, s.Time);
            return TripOrder.Still();
        }
        if (s.Time - phaseSince > PlanLimit.TotalSeconds)
        {
            Fail(L("Working out a new way took too long."));
            return TripOrder.Still();
        }
        if (QueryPending) return TripOrder.Still();
        if (checkArrivalInAir is { } air)
        {
            checkArrivalInAir = null;
            if (air == (s.Flying || s.Diving) && WithinReach(s.Position, air))
            {
                ShortBy = 0;
                Phase = TripPhase.Done;
                return TripOrder.Still();
            }
        }
        planPredatesMapChange = false;
        QueueQuery();
        return new TripOrder(false, 0, 0, TripPress.None, true);
    }

    private void StartLeg(double now)
    {
        if (ReplanAfterTransfer(now)) return;
        var current = legs[leg];
        if (current.Kind == LegKind.Fly) flightReached = true;
        if (current.Kind == LegKind.Fly) Enter(TripPhase.TakeOff, now);
        else if (current.Kind == LegKind.Link) Enter(TripPhase.Link, now);
        else if (current.Crossing is { Kind: LinkKind.Door })
        {
            Enter(TripPhase.Door, now);
            StartStep(now);
        }
        else if (current.Kind == LegKind.Crossing) BeginCrossing(now);
        else BeginFollow(null, TripPhase.Walk, now);
    }

    private float DistanceShort(Vector3 at, bool flying)
    {
        var distance = Vector3.Distance(at, request.To);
        var reached = flying ? distance <= MathF.Max(request.Range, TripPlanner.Beside)
            : request.PreciseEnd ? PathFollower.AtStandingPosition(at, request.To, request.Range)
            : TripPlanner.GetsThere(at, request.To, request.Range, request.Rise);
        return reached ? 0f : distance;
    }

    private void NextLeg(double now)
    {
        (observedRecovery, otherSide) = (null, null);
        if (ledgeTaken is { WalkOff: true })
        {
            LedgeOutcome("walk ended before the landing was confirmed");
            // A goal changed during the fall still needs a grounded departure.
            if (replanOnLanding || mapChangedDuringTransfer)
            {
                awaitFeet = true;
                ReplanFromLedge(now);
                return;
            }
        }
        if (ReplanAfterTransfer(now)) return;
        leg++;
        if (leg >= legs.Count)
        {
            if (unfinishedRetarget is { } pending)
            {
                WaitAtOldEnd(pending, now, keepPending: HasOwnSnag);
                return;
            }
            Phase = TripPhase.Done;
            return;
        }
        // Ridden out to the open: the take-off is planned and checked from where the character really stands.
        if (legs[leg].Kind == LegKind.Fly && legs[leg - 1].Kind == LegKind.Walk)
        {
            rodeOut = true;
            Enter(TripPhase.Replanning, now, keepQuery: QueryPending);
            return;
        }
        StartLeg(now);
    }

    private void WaitAtOldEnd((string Reason, bool NeedsMap) pending, double now, bool keepPending)
    {
        if (keepPending && QueryPending)
        {
            Enter(TripPhase.Replanning, now, keepQuery: true);
            return;
        }
        unfinishedRetarget = null;
        FailureNeedsMap = pending.NeedsMap;
        Fail(pending.Reason, retryable: true);
    }

    /// <summary>Following the current leg starts: its follower, from the character's facing.</summary>
    private void BeginFollow(TripSense? s, TripPhase phase, double now = double.NaN)
    {
        var current = legs[leg];
        var last = leg == legs.Count - 1;
        var precise = last && current.Kind == LegKind.Walk && request.PreciseEnd;
        var arrive = precise ? request.Range : current.Kind == LegKind.Fly && current.Land ? LandArrive : last ? EndArrive : LegArrive;
        if (current.Kind == LegKind.Fly) flightReached = true;
        follower = new PathFollower(current.Points, current.Kind == LegKind.Fly, arrive, preciseEnd: precise)
        {
            ShortcutBends = current.ShortcutBends,
        };
        steering = null;
        turningStanding = standingPinned = afterHitch = false;
        shortStepSince = creepSince = double.NaN;
        flightHeld = lifting = false;
        curve = null;
        pushedAside = false;
        Enter(phase, s?.Time ?? now);
    }

    /// <summary>The trip has been on a flight leg (taken off, or started in the air): from then on a stuck spot can count against its landing.</summary>
    private bool flightReached;

    /// <summary>A flight that lands, on its way down to its spot (its last corner) and over it.</summary>
    private bool OverTheSpot(PathFollower f, Vector3 at)
        => legs[leg] is { Kind: LegKind.Fly, Land: true } && f.Next == f.Points.Count - 1 && Across(at, f.End) <= LandOver && at.Y >= f.End.Y - TripPlanner.Hover;

    private static float Across(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));

    // A varied spot, and the end of a way that stops short of its goal, have no early stop at the goal.
    // After riding past it, easing round at full speed can circle it. Keep the reduced input through
    // the turn until the spot is reached.
    private bool ReturningToSpot(PathFollower path, Vector3 at, float gap)
    {
        if (!(ToEndSpot || ShortBy > 0) || leg != legs.Count - 1 || walkingToLaunch || request.PreciseEnd
            || path.Next == 0 || path.Next != path.Points.Count - 1 || MathF.Abs(at.Y - path.End.Y) > PathFollower.FloorRise)
            return false;
        if (shortStepCorner == path.Next && !double.IsNaN(shortStepSince)) return true;
        if (gap > SpotCorrectionRange) return false;
        // A repeated end point has no direction. Use the last real ground segment.
        for (var i = path.Next - 1; i >= 0; i--)
        {
            var approach = (path.End - path.Points[i]) with { Y = 0 };
            if (approach.LengthSquared() > 1e-4f) return Vector3.Dot(approach, path.End - at) <= 0;
        }
        return false;
    }

    private bool PreciseFinalCorner(PathFollower f)
        => request.PreciseEnd && !f.Flying && leg == legs.Count - 1 && f.Next == f.Points.Count - 1;

    /// <summary>
    /// On the last stretch of the last leg (not a flight that lands), within the trip's arrival range of the goal itself. A way
    /// to a varied end spot is never cut short so: it ends at the spot (within the end arrival of its last point), which lies
    /// inside the range already (<see cref="EndSpot"/>), so the stop distance would only stop it short of the spot.
    /// </summary>
    private bool AtTheGoal(PathFollower f, Vector3 at)
    {
        if (leg != legs.Count - 1 || legs[leg] is { Kind: LegKind.Fly, Land: true } || f.Next != f.Points.Count - 1) return false;
        if (endSpot != null && ReferenceEquals(endSpotFor, request)) return false;
        var goal = request.To;
        if (f.Flying) return Vector3.Distance(at, goal) <= finalArrive;
        if (request.PreciseEnd) return PathFollower.AtStandingPosition(at, goal, finalArrive);
        // A caller that allows more height than usual (a big target reached from lower down: TripRequest.Rise) is stopped at that height too.
        var rise = MathF.Max(PathFollower.FloorRise, finalArrive);
        if (request.Rise > TripPlanner.BesideRise) rise = MathF.Max(rise, request.Rise);
        return Vector2.Distance(new Vector2(at.X, at.Z), new Vector2(goal.X, goal.Z)) <= finalArrive && MathF.Abs(at.Y - goal.Y) <= rise;
    }

    private Steering Steer(TripSense s, bool inAir, float? initialHeading = null)
    {
        if (steering == null || steeringInAir != inAir)
        {
            // Exact mode steers without the wander, so two trips of the same way move alike.
            steering = new Steering(inAir ? SteerLimits.Flying : SteerLimits.OnFoot, rng.Next(), wobble: !variation.Exact);
            steering.Reset(initialHeading ?? s.Facing);
            steeringInAir = inAir;
            // Another way taken over in flight: on from the heading and pitch the mount is flown along. Its model can still be coming round,
            // and it is seldom level: steered from those, it hovered although the new way led on as before. A straight climb or dive has no
            // heading to come round from: straight along the new way. The mount takes any pitch at once, so it starts level where the new way
            // is nearer to that; and one held to turn hasn't left yet, so it starts from where it still faces if the new way leads there.
            if (inAir && s.Flying && flown is { } on)
            {
                var to = follower!.Target - s.Position;
                float heading = Heading.Of(to), pitch = Math.Clamp(Heading.Pitch(to), -SteepestPitch, SteepestPitch);
                if (on.Lift) steering.Reset(heading, pitch);
                else
                {
                    var facesIt = !on.Move && MathF.Abs(Heading.Wrap(s.Facing - heading)) < MathF.Abs(Heading.Wrap(on.Heading - heading));
                    steering.Reset(facesIt ? s.Facing : on.Heading, MathF.Abs(pitch) < MathF.Abs(pitch - on.Pitch) ? 0 : on.Pitch);
                }
            }
        }
        return steering;
    }

    /// <summary>
    /// Counts the real time since the last count under the phase the trip was in meanwhile (a walk on the mount as a
    /// ride; held by a talk or a wait, as held), then notes whether the character is mounted now, when that is known.
    /// </summary>
    private void Clock(double now, bool? mounted = null, bool held = false)
    {
        if (!double.IsNaN(clockAt) && now > clockAt && (held && Phase != TripPhase.Planning ? TripTimeKind.Held : KindOf(Phase, clockMounted)) is { } kind)
            real.Add(kind, now - clockAt);
        if (double.IsNaN(clockAt) || now > clockAt) clockAt = now;
        if (mounted is { } on) clockMounted = on;
    }

    private static TripTimeKind? KindOf(TripPhase phase, bool mounted) => phase switch
    {
        TripPhase.Planning => TripTimeKind.Planning,
        TripPhase.Mount => TripTimeKind.Mount,
        TripPhase.TakeOff => TripTimeKind.TakeOff,
        TripPhase.Cruise => TripTimeKind.Fly,
        TripPhase.Land => TripTimeKind.Land,
        TripPhase.Walk => mounted ? TripTimeKind.Ride : TripTimeKind.Walk,
        TripPhase.Link => TripTimeKind.Link,
        TripPhase.Crossing or TripPhase.Door => TripTimeKind.Crossing,
        TripPhase.StepAside or TripPhase.Replanning => TripTimeKind.Replanning,
        _ => null,
    };

    private void Enter(TripPhase phase, double now, bool keepQuery = false)
    {
        if (phase == TripPhase.Replanning)
        {
            WaitingForTransfer = false;
            if (!keepQuery) CancelQuery();
        }
        if (phase is TripPhase.StepAside or TripPhase.Replanning) LedgeOutcome("a new way was worked out before it came down");
        Phase = phase;
        walkingThroughDoor = false;
        if (HasOwnSnag && FollowingPreviousRoute && phase == TripPhase.Land) WaitingForTransfer = true;
        phaseSince = feetSince = now;
        surfacingSince = null;
        tries = 0;
        mountOrJumpPending = mountRepeated = false;
        descentLow = float.NaN;
        hop = Hop.None;
        followedUpAt = double.NaN;
        rampTurning = rampFaced = false;
        rampSide = 0;
        shortStepSince = creepSince = walkInAirSince = double.NaN;
        flightHeld = lifting = false;
        StopStep();
        if (!double.IsNaN(now)) Hold(now);
    }

    private void Hold(double now)
    {
        groundObservableSince = now;
        sent = null;
        groundGuard.Hold(now);
        airGuard.Hold(now);
    }

    private void Fail(string why, bool retryable = false, bool mapAnswer = false)
    {
        LedgeOutcome($"the trip stopped: {why}");
        Failure = why;
        FailureRetryable = retryable;
        FailureMapAnswer = mapAnswer;
        Phase = TripPhase.Failed;
    }

    private double lastTime = double.NaN;
    private double previousFrame, earlierFrame;

    /// <summary>The last frame's length as <see cref="Frame"/> will count it, without counting it.</summary>
    private double FrameSoFar(TripSense s) => Math.Clamp(double.IsNaN(lastTime) ? 1 / 30.0 : s.Time - lastTime, 0, 0.2);

    /// <summary>The time since the last frame (a thirtieth of a second for the first).</summary>
    private double Frame(TripSense s)
    {
        earlierFrame = previousFrame;
        previousFrame = FrameSoFar(s);
        lastTime = s.Time;
        return previousFrame;
    }
}
