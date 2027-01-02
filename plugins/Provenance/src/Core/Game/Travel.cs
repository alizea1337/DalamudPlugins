using System;
using Dalamud.Game.ClientState.Objects.Enums;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Nav.Move;
using Provenance.Core.Logic.Run;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Game;

/// <summary>
/// Gets the character to a spot: teleport to the zone when needed, wait for the zone's map, take the
/// city's aethernet when a shard is much closer to the target than walking, then walk.
/// The active trip checks progress. Travel bounds repeated requests that get nowhere and handles recoverable stops.
/// A covered start may need a walk outside before take-off. The planner finds the landing and the route up to a
/// raised target. Ticked on the framework thread.
/// </summary>
internal sealed unsafe partial class Travel
{
    public enum State { Idle, Teleporting, ToCrystal, Aethernet, Arriving, WaitingForMap, Walking, Arrived, Failed, ToFirmament, FirmamentMenu, ToBorder, Crossing }

    /// <summary>The Firmament: no aetheryte of its own; reached from Foundation's aetheryte ("Travel to the Firmament").</summary>
    public const uint Firmament = 886;
    private const uint Foundation = 418;
    private const uint FoundationAetheryte = 70;

    /// <summary>The aetheryte menu's aethernet entry, should the game's own text for it not be readable.</summary>
    private static readonly string[] AethernetEntry = { "Aethernet", "Ätherytennetz", "Réseau de transport urbain", "都市転送網" };
    /// <summary>How close to walk to a main aetheryte (big, with a wide base) and to an aethernet shard (small).</summary>
    /// <remarks>
    /// A main aetheryte: as far as the navigation's own walk to a town's crystal may end (its base keeps the ground 8.2 yalms off in
    /// Solution Nine); nearer, the game's own reach check decides where the walk stops (<see cref="ReachFromHere"/>).
    /// </remarks>
    private const float MainCrystalRange = Logic.Nav.Links.LinkPlanner.CrystalReach;
    /// <summary>On the way to the Firmament (a retry goes back to Foundation's aetheryte menu).</summary>
    private bool viaFoundation;

    /// <summary>The walk into the goal's zone across zone lines, when no unlocked aetheryte or shard leads there.</summary>
    private readonly BorderWalk border = new();

    /// <summary>A trip's walk across zone lines into the goal's zone (<see cref="Borders"/>): its route and how far along it is.</summary>
    private sealed class BorderWalk
    {
        /// <summary>The zone lines walked across into the goal's zone, planned once a trip; null when the trip walks across none.</summary>
        public BorderRoute? Route;
        /// <summary>The line of <see cref="Route"/> walked to now.</summary>
        public int At;
        /// <summary>The walk to the line under way has stood in the line's zone (a zone change after that is the crossing, or a wrong one).</summary>
        public bool Reached;
        /// <summary>The walk into the line's box was asked for once more after the walk to it arrived without a zone change.</summary>
        public bool CrossingPushed;
        /// <summary>The move across the line was announced to the Security check (once on the approach, once more on the wait at the line).</summary>
        public bool CrossingExpected;
        /// <summary>Where the character stood as it came within reach of the line: the walk on into the box goes on in that direction.</summary>
        public Vector3? ApproachFrom;
        /// <summary>Where the character stood when the wait at the line began (moving off from there is the player's doing).</summary>
        public Vector3? CrossingFrom;
        /// <summary>A walk to a zone line for another trip: it never plans its own border walk (the route is planned once, by that trip).</summary>
        public bool NoBorders;
        /// <summary>The trip may take the aethernet (<see cref="GoTo"/>'s <c>useAethernet</c>): the walk to a zone line takes it as the trip would.</summary>
        public bool MayHop;
        /// <summary>The zone lines that didn't take the character across on this trip: planned round once, then the trip fails.</summary>
        public readonly List<ZoneBorder> Shut = [];
        /// <summary>A walk to a line has paid for a teleport within its zone: no other way in is paid for on top.</summary>
        public bool PaidInZone;

        /// <summary>A new trip: no route yet. <see cref="NoBorders"/> (what kind of trip this is) and <see cref="CrossingFrom"/> stay.</summary>
        public void Reset(bool mayHop)
        {
            Route = null;
            At = 0;
            MayHop = mayHop;
            Shut.Clear();
            PaidInZone = false;
            NewLine(reached: false);
        }

        /// <summary>The walk to a line begins: nothing of the last line's crossing carries over.</summary>
        public void NewLine(bool reached)
        {
            Reached = reached;
            CrossingPushed = CrossingExpected = false;
            ApproachFrom = null;
        }
    }
    /// <summary>How close to the middle of a zone line's box the walk to it goes (inside the box: its narrowest is about 3 yalms deep).</summary>
    private const float BorderRange = 1f;
    /// <summary>Arrived in a zone line's box without a zone change: this long for the change, the walk asked once more into it, then the way is planned round that line, once.</summary>
    private const double CrossingPatience = 12;
    /// <summary>How long a move is expected after the approach to a line, or the wait at it, begins (the zone change is the game's, not the player's).</summary>
    private const double CrossingMoveSeconds = 40;
    /// <summary>The approach to a line begins this close to it (yalms): the move is announced and where it came from noted.</summary>
    private const float CrossingApproach = 40f;

    /// <summary>
    /// The Firmament's aethernet: not in the game's aetheryte data; its shards open a menu of destinations named by
    /// place. Place names and positions (X, Z) are facts as Lifestream lists them.
    /// </summary>
    private static readonly (uint Place, Vector2 At)[] FirmamentShards =
    {
        (3436, new Vector2(23.9f, 169.4f)),    // The Mendicant's Court
        (3473, new Vector2(76.0f, 10.3f)),     // The Mattock
        (3475, new Vector2(149.5f, 98.6f)),    // The New Nest
        (3474, new Vector2(207.8f, -25.6f)),   // Saint Roelle's Dais
        (3525, new Vector2(-78.8f, 76.0f)),    // Featherfall
        (3528, new Vector2(-132.6f, -14.7f)),  // Hoarfrost Hall
        (3646, new Vector2(-91.7f, -115.2f)),  // Western Risensong Quarter
        (3645, new Vector2(114.3f, -107.4f)),  // Eastern Risensong Quarter
    };

    /// <summary>A hop on the Firmament's aethernet is under way (its shard menu, not the city aethernet window).</summary>
    private bool firmamentHop;
    private Vector2 firmamentFrom;
    private uint firmamentTo;
    private const float ShardRange = 3.5f;
    /// <summary>The Firmament's aethernet shards (arriving at 4 yalms, using one failed: "You can't do that from there").</summary>
    private const float FirmamentShardRange = 3f;
    /// <summary>The aethernet window open this long without the destination in it: give up.</summary>
    private static readonly TimeSpan ListPatience = TimeSpan.FromSeconds(6);
    /// <summary>How long an open aethernet list may stay unable to take the pick: a list still filling gets longer than one that lacks the stop.</summary>
    private static TimeSpan ListPatienceFor(Teleporter.AethernetPick pick) => pick == Teleporter.AethernetPick.NotReady ? ListPatience * 3 : ListPatience;

    /// <summary>From the Security tab: escalating unstuck steps, and how long without progress counts as stuck.</summary>
    public static bool AdvancedUnstuck { get; set; } = true;

    /// <summary>The spots saved with /provenance landing (set by the plugin): a trip to one of those NPCs ends at its spot.</summary>
    public static Func<IReadOnlyList<Logic.Run.SavedLanding>>? Landings { get; set; }
    public static TimeSpan StuckAfter { get; set; } = TimeSpan.FromSeconds(6);

    /// <summary>
    /// A teleport's time from its cast to standing at the far aetheryte, within the zone or in another (set by the plugin: the
    /// measured movement values take it). Which teleports count is <see cref="TeleportClock"/>'s decision.
    /// </summary>
    public static Action<MeasureSample>? Measured { get; set; }

    /// <summary>
    /// What the run going now may still spend under the Security tab's gil limit (set by the plugin; null: no run, or no limit). Every
    /// teleport within the zone is held to it (<see cref="Spendable"/>); one to another zone isn't, as the trip can't get there otherwise,
    /// except for another plugin's trip (<see cref="HoldTeleportsToGil"/>).
    /// </summary>
    public static Func<long?>? GilLeft { get; set; }

    /// <summary>What a teleport within the zone may cost: held to the gil limit and to what the bags hold, so one the game would refuse for want of gil isn't chosen.</summary>
    private static long Spendable => RunGil.Spendable(GilLeft?.Invoke(), GameState.BagCount(1));

    /// <summary>The most gil a teleport the trip can't do without may take: nothing where only an Aetheryte Ticket can pay it (<see cref="TeleportPayment.NoGil"/>).</summary>
    private static long Fee(Teleporter.Destination d) => Teleporter.Payment.NoGil(d.GilCost, GameState.BagCount(1)) ? 0 : d.GilCost;

    private readonly TeleportClock teleportClock = new();
    private TeleportTicket? ticket;
    /// <summary>The ticket question of a teleport the trip went on without: its window may still be open.</summary>
    private TeleportTicket? leftTicket;
    /// <summary>The trip failed because the game still asks its ticket question: it refused a teleport, or the open window kept a transport from being taken.</summary>
    private bool heldByTicket;
    private static double Seconds => Environment.TickCount64 / 1000.0;
    private const uint Jump = 2;
    /// <summary>Beyond this a ride may follow a walk outside, or the mount may be needed to confirm flight.</summary>
    private const float RideFrom = TripPlanner.RideFrom;
    private const uint MountRoulette = 9;
    /// <summary>General action "Dismount" (from the air it lands first).</summary>
    private const uint Dismount = 23;
    /// <summary>How far above or below the target still counts as there (the game refuses to talk beyond a few yalms up or down).</summary>
    private const float MaxRise = 3f;
    private DateTime landingSince;
    private bool dismountTried;
    /// <summary>Arrived beside the target still in the air: landing first (talking from up there fails).</summary>
    private DateTime airArrivalSince;
    private DateTime airArrivalPress;
    private int airArrivalPresses;
    private bool airArrivalMoved;
    private static readonly TimeSpan AirArrivalPatience = TimeSpan.FromSeconds(5);

    private uint territory;
    private Vector2 approx;
    /// <summary>The target's height when the caller knows it (a Level row, a spawn point, the shipped vendor table); without one: from where the player stands.</summary>
    private SpotHeight approxHeight = new(null);
    /// <summary>Arriving at a spot whose height is known (and isn't in view yet): this far above or below it at most, or the trip's own reach when wider.</summary>
    public const float SpotRise = TravelLeg.SpotRise;
    private float range;
    /// <summary>The trip's end may vary inside its range (<see cref="GoTo"/>'s <c>variedEnd</c>).</summary>
    private bool variedEnd;
    /// <summary>
    /// The trip goes to a spot of its own to land on (a landing the player saved, the spot the caller lands at): a flight comes down on
    /// it as found, not on a varied spot near it.
    /// </summary>
    private bool exactLanding;
    /// <summary>A flight lands on the target itself (<see cref="GoTo"/>'s <c>landOnGoal</c>).</summary>
    private bool landOnGoal;
    /// <summary>A flight may land anywhere in this area (<see cref="GoTo"/>'s <c>landIn</c>); null for every other trip.</summary>
    private LandingArea? landIn;
    /// <summary>In the air within reach isn't there before the trip has a way (<see cref="GoTo"/>'s <c>downFirst</c>).</summary>
    private bool downFirst;
    private Func<Vector3?>? exact;
    private string what = "";
    private DateTime deadline;
    /// <summary>The lag factor taken when the current wait began.</summary>
    private double waitFactor = 1;
    private DateTime walkDeadline;
    private DateTime nextTry;
    private uint arrivalLoad;
    /// <summary>The server-load refusals of this trip's teleports and zone changes (<see cref="CongestionRetry"/>).</summary>
    private readonly CongestionRetry congestion = new();
    private long arrivingAt;
    private bool watchingCongestion;
    private int stuckCount;
    /// <summary>The ledges missed on this trip, over every walk it asks for.</summary>
    private TripMisses misses = new();
    /// <summary>Teleports or hops asked again this trip because no loading screen came (the player moved, the window closed).</summary>
    private int noLoadRetries;
    /// <summary>
    /// This trip ended because its teleport's cast kept being broken off (by moving, mostly), or the server stayed too busy for it, which
    /// refuses a zone line as well: nothing goes on from there by itself.
    /// </summary>
    private bool castBrokenOff;
    /// <summary>Since when an open aethernet list has waited for the game's scene tasks (default: not waiting).</summary>
    private DateTime pickBusySince;
    private static readonly TimeSpan PickBusyFor = TimeSpan.FromSeconds(30);
    private const int MostNoLoadRetries = 2;
    /// <summary>
    /// Steps of the unsticking ladder skipped, not counted as getting stuck: 1 once the trip had already stepped aside and found a new
    /// way itself (the ladder's "finding another way"). Fail-fast trips and the plain ladder go by <see cref="stuckCount"/> alone.
    /// </summary>
    private int ladderSkip;
    private Vector3? walkingTo;
    /// <remarks>Provenance's own navigation works a way out within <see cref="Logic.Nav.Move.Trip.PlanLimit"/> (38 s), inside this.</remarks>
    private static readonly TimeSpan PathfindPatience = TimeSpan.FromSeconds(40);
    /// <summary>Areas without an aetheryte: teleport to the city's crystal, then take the aethernet.</summary>
    private Travel? crystalTrip;
    private TravelLeg walkLeg = new();
    /// <summary>Walks asked for again that end where they started: decided after a couple, never asked for on end.</summary>
    private readonly StandstillWalks standstill = new();
    /// <summary>Aethernet hop under way: the crystal to use and the shard to go to.</summary>
    private uint hopFrom;
    private uint hopTo;
    /// <summary>Already hopped (or the area is only reached through the aethernet): walk the rest.</summary>
    private bool hopped;
    /// <summary>
    /// The hop under way is a shortcut the trip chose inside the zone (<see cref="AethernetAsk"/>), not its only way there: when it
    /// doesn't work (the crystal out of reach, the aethernet not opening, the stop not listed) the trip walks instead of failing.
    /// </summary>
    private bool hopOptional;
    /// <summary>The aethernet hop choice under way for this trip (asked once a trip, in the zone of the goal).</summary>
    private AethernetAsk? aethernetAsk;
    /// <summary>The aethernet hop was weighed for this trip already.</summary>
    private bool hopAsked;
    /// <summary>When the crystal was first talked to for the hop under way (<see cref="Seconds"/>; NaN: not yet): its time is measured from there.</summary>
    private double hopTalkAt = double.NaN;
    /// <summary>The zone the hop under way was started in: only a hop that stays in it is a shard link's time (not Lower to Upper Decks).</summary>
    private uint hopZone;
    /// <summary>The windows the hop under way opened (its crystal's menu, the aethernet's list): the only ones closed when it is given up.</summary>
    private readonly HashSet<string> hopWindows = new();
    /// <summary>The wait after a word with a crystal or a pick in its menu: over as soon as the window that comes next is up.</summary>
    private readonly ReadyWait menuWait = new();
    /// <summary>
    /// The trip goes to a main aetheryte's crystal (an aethernet hop, Foundation's aetheryte): its base is wide, so the walk is asked for
    /// the whole range, not a yalm less (the plaza can start further out than that: Foundation's at about 5.8), and the trip counts as there
    /// from as far below the crystal as Travel's own arrival rule takes it (<see cref="WalkRise"/>).
    /// </summary>
    private bool mainCrystal;
    /// <summary>The map has no ground near the NPC the trip goes to: the walk is asked for to within the reach of a talk (<see cref="TravelLeg.AskWider"/>).</summary>
    private bool walkWider;
    /// <summary>The range the walk is asked for: a yalm less than the trip's own reach (a margin for stopping), a main crystal's whole range.</summary>
    private float WalkWithin => walkWider ? TravelLeg.TalkReach : mainCrystal ? range : Math.Max(1, range - 1);
    /// <summary>
    /// How far above or below the target the walk counts as there (<see cref="Logic.Nav.Move.TripRequest.Rise"/>): for a main crystal Travel's
    /// own arrival rule on the ground (the larger of <see cref="MaxRise"/> and a yalm less than the range), else the caller's allowance for a
    /// spot (<see cref="spotWalkRise"/>), by default the navigator's usual (0).
    /// </summary>
    private float WalkRise => mainCrystal ? Math.Max(MaxRise, range - 1f) : spotWalkRise;
    /// <summary>The caller's allowance up or down for the walk to a spot (<see cref="GoTo"/>'s <c>walkRise</c>); 0: the navigator's usual.</summary>
    private float spotWalkRise;
    /// <summary>The area has no aetheryte of its own; a teleport can't restart the trip.</summary>
    private bool aethernetOnly;
    /// <summary>
    /// The zone is entered from outside, chosen as quicker than by its own aetherytes (<see cref="WaysIn"/>): should it fail, the trip goes
    /// on as it would have without (<see cref="GoTheUsualWay"/>).
    /// </summary>
    private bool fromOutside;
    /// <summary>The way in from outside let this trip down: none is weighed again on it.</summary>
    private bool outsideShut;
    /// <summary>
    /// The trip has paid for a way into the zone that didn't take it there: it pays for the next one, which it can't do without, but for no
    /// teleport within a zone on top.
    /// </summary>
    private bool PaidForNothing => outsideShut || border.Shut.Count > 0;
    private int tries;
    /// <summary>When the aethernet window was first seen open on this try.</summary>
    private DateTime listSince;
    /// <summary>What the aethernet step saw last (for the failure text).</summary>
    private string aethernetSaw = "";
    private DateTime mountUntil;
    private bool flying;
    /// <summary>An unstuck move (backing off, side-stepping) is playing out until then.</summary>
    private DateTime unstuckUntil;
    private bool checkedBelow;
    private bool triedLaunch;
    private (Vector3 Spot, DateTime Started)? otherLaunch;
    private static readonly Random Rng = new();

    /// <summary>The last walk or flight target written to the debug log (a new line only for a new target).</summary>
    private Vector3? lastPath;
    /// <summary>"No path yet" is written once per walk, not every frame the navigator says no.</summary>
    private bool pathFailNoted;
    /// <summary>Issuing paths without moving counts as stuck after <see cref="StuckAfter"/> and this much more.</summary>
    private static readonly TimeSpan IdleGrace = TimeSpan.FromSeconds(2);

    /// <summary>
    /// A teleport within the zone the character is already in (to get unstuck, or off an island): the teleport goes
    /// ahead instead of taking "already in the zone" as arrived. Cleared once the teleport's loading screen is over.
    /// </summary>
    private bool forceTeleport;
    /// <summary>Teleports within the zone this trip (one at most for getting unstuck: real headway after it restarts the count of times stuck).</summary>
    private int inZoneTeleports;
    /// <summary>This trip has paid for a teleport within the zone.</summary>
    public bool TeleportedInZone => inZoneTeleports > 0;
    /// <summary>The choice's teleport within the zone was given up after the game took it: the next loading screen of this walk is its own, come late.</summary>
    private bool choiceMayLand;
    /// <summary>The teleport choice under way for this trip (another zone: which aetheryte; this zone: whether to teleport at all).</summary>
    private TeleportAsk? teleportAsk;
    /// <summary>The aetheryte the teleport choice picked (null: none yet, or the rescue within the zone, which takes the nearest).</summary>
    private Teleporter.Destination? teleportTo;
    /// <summary>A teleport within the zone was weighed for this trip already (once a trip).</summary>
    private bool inZoneAsked;
    /// <summary>Since when the teleport within the zone waits for the game to stop being busy (<see cref="InZoneBusyWait"/>).</summary>
    private DateTime? inZoneBusySince;
    private static readonly TimeSpan InZoneBusyWait = TimeSpan.FromSeconds(5);
    /// <summary>The aetherytes of the zone the in-zone choice was asked about (to find the one it picked).</summary>
    private List<Teleporter.Destination> inZoneOptions = new();
    /// <summary>The teleport under way is the choice's within the zone, not the rescue: refused, the trip walks on instead of failing.</summary>
    private bool inZoneChoice;
    /// <summary>The last paths asked of the navigator came back without one (it may still be working it out).</summary>
    private bool noPath;
    /// <summary>The last reason Provenance's own navigation gave for ending this trip's walk (each is acted on once; it ends the final message).</summary>
    private Logic.Nav.Move.NavFailure? lastNavFailure;
    /// <summary>Where the character got stuck last: once it has made real headway from there, the count of times stuck starts over.</summary>
    private Vector3 stuckAt;
    private const float HeadwayAfterStuck = 20f;
    private DateTime lastIssue;
    private Vector3? lastIssuedTo;

    public State Current { get; private set; } = State.Idle;
    public string Status { get; private set; } = "";
    public string? Failure { get; private set; }
    /// <summary>The navigation refusal for the destination itself, excluding intermediate walks.</summary>
    internal NavFailure? RouteRefusal { get; private set; }

    /// <summary>Something other than the trip took the character to another zone: whatever works is to stop, for the reason given.</summary>
    public static Action<string>? TookElsewhere { get; set; }
    /// <summary>The reason this trip gave <see cref="TookElsewhere"/>; null while nothing took the character away.</summary>
    private string? takenElsewhere;

    /// <summary>The trip failed because the player stopped it (moved the character or stopped the walk themselves).</summary>
    public bool StoppedByPlayer { get; private set; }
    /// <summary>
    /// The trip failed because its spot can't be reached (no way there, stuck on the way, no ground near enough, no aetheryte to its
    /// zone), not for something that would stop any trip (the player, a teleport, a timeout): another place may still do.
    /// </summary>
    public bool SpotOutOfReach { get; private set; }
    /// <summary>
    /// <see cref="SpotOutOfReach"/> came from the navigator refusing the way for a passing reason (a map still being built, a
    /// zone change, a cutscene), or from a rescue the game holds back (<see cref="RescueHeld"/>): another place may do, but the spot
    /// itself may well be reachable on a later try.
    /// </summary>
    public bool PassingRefusal { get; private set; }
    /// <summary>
    /// <see cref="PassingRefusal"/> came from a rescue the game holds back (<see cref="RescueHeld"/>): the way from here was tried (the map
    /// has none, or the unsticking ran out), so a caller with another way to go needn't ask for this one again.
    /// </summary>
    public bool RescueWasHeld { get; private set; }

    /// <summary>The trip yielded its movement to another controller; do not retry until deliberately resumed.</summary>
    public bool SteeringConflict { get; private set; }
    // A worker trying another spot must not ask for another payment after the player saw a ticket choice, nor teleport while the game holds one back for it.
    public string? TicketFailure => Current == State.Failed && (ticket?.LeftToPlayer == true || heldByTicket || crystalTrip?.TicketFailure != null)
        ? Failure : null;
    /// <summary>The trip ended on the game's ticket question, or went on without the teleport that asked it: the same trip once more could ask again.</summary>
    public bool AskedForTicket => TicketFailure != null || leftTicket != null || crystalTrip?.AskedForTicket == true;
    /// <summary>A pending teleport has its own payment window. Only WaitForTicket may handle it.</summary>
    public bool HasTicketWindow => Current switch
    {
        State.Arriving => ticket != null && !GameState.AreaLoads.FinishedSince(arrivalLoad) && Teleporter.TicketWindowOpen(ticket),
        State.ToCrystal or State.ToFirmament or State.ToBorder => crystalTrip?.HasTicketWindow == true,
        _ => leftTicket != null && Teleporter.TicketWindowOpen(leftTicket),
    };
    public bool Done => Current is State.Arrived or State.Failed;

    /// <summary>A teleport this trip asked for is being cast, or its arrival is awaited.</summary>
    public bool TeleportUnderWay => Current == State.Arriving && !Hopping || crystalTrip?.TeleportUnderWay == true;
    /// <summary>An arrival awaited is a hop's or the Firmament's, which come without a cast of their own.</summary>
    private bool Hopping => hopTo != 0 || firmamentHop || viaFoundation;
    public bool Moving => Current is State.Walking or State.Crossing || (Current is State.ToCrystal or State.ToFirmament or State.ToBorder && crystalTrip?.Moving == true);

    /// <summary>Navigation is handling a transport event on this walk or on its approach to a crystal.</summary>
    public LinkEventState TransportEvent => Current switch
    {
        State.Walking => Navigator.LinkEventFor(walkLeg.Request),
        State.ToCrystal or State.ToFirmament or State.ToBorder => crystalTrip?.TransportEvent ?? LinkEventState.None,
        _ => LinkEventState.None,
    };

    /// <summary>
    /// Walk only: no mount, no flying, no teleport to get unstuck (carrying something for a quest, which a mount or a
    /// teleport would drop). Set before <see cref="GoTo"/>; it stays until changed.
    /// </summary>
    public bool OnFoot { get; set; }

    /// <summary>Don't fly (riding a quest mount that may not). Set before <see cref="GoTo"/>; it stays until changed.</summary>
    public bool NoFly { get; set; }

    /// <summary>
    /// The character stands where only a link leads away (a ship at sea, where the game refuses the take-off): the trip neither flies nor
    /// teleports to save time, so the link is taken. The rescue from the zone's aetheryte stays, and flies on from there. Set before
    /// <see cref="GoTo"/>; it stays until changed.
    /// </summary>
    public bool LeaveByLink { get; set; }

    /// <summary>The trip doesn't take off from where the character stands.</summary>
    private bool StayDown => NoFly || LeaveByLink && inZoneTeleports == 0;

    /// <summary>
    /// Walk straight there: the route never takes an aethernet shard, not even inside the zone (a merchant visit). Unlike
    /// <see cref="GoTo"/>'s <c>useAethernet</c>, which only skips the hop before the walk. Set before <see cref="GoTo"/>; it stays until changed.
    /// </summary>
    public bool NoShards { get; set; }

    /// <summary>
    /// Never take a link that costs gil (a ferry with a fare), in the zone or on the way to it (a trip another plugin asked for).
    /// Teleports are not links: they follow <see cref="AllowInZoneTeleport"/> and the teleport choice. Set before <see cref="GoTo"/>; it stays until changed.
    /// </summary>
    public bool NoPaidLinks { get; set; }

    /// <summary><see cref="NoShards"/> and <see cref="NoPaidLinks"/>, as the navigation takes them.</summary>
    private LinkRules Links => new(NoShards, NoPaidLinks);

    /// <summary>
    /// The trip is another plugin's: a teleport to another zone is held to the gil limit as well (<see cref="GilLeft"/>), and the trip fails
    /// rather than go over it.
    /// </summary>
    public bool HoldTeleportsToGil { get; init; }

    /// <summary>
    /// Riding a quest mount whose action reaches up and down: arrive by the distance on the ground alone, and never
    /// dismount to get down to the target (the quest mount can't be called back). Set before <see cref="GoTo"/>.
    /// </summary>
    public bool KeepMount { get; set; }

    /// <summary>
    /// How often a trip, the navigator or <see cref="GetOff"/> has pressed Dismount, for <see cref="NoteQuestMountDismount"/>.
    /// Quest steps and spearfishing press it on their own, uncounted.
    /// </summary>
    internal static int DismountsPressed;
    private int dismountsSeen;

    /// <summary>A quest mount gets lost by a press on Dismount: whether that ever happens, and at what, is only known from this line.</summary>
    private void NoteQuestMountDismount()
    {
        if (dismountsSeen == DismountsPressed) return;
        dismountsSeen = DismountsPressed;
        if (KeepMount) Note($"[!] {what}: Dismount pressed on a trip that keeps its quest mount ({Current})");
    }

    /// <summary>
    /// Stuck a second time, the trip fails instead of trying harder or starting over from the zone's aetheryte: for a
    /// trip to an enemy (the Tribes run's fights), which isn't worth a teleport and is better left for another. Off
    /// for every other trip, which goes exactly as it always did. Set before <see cref="GoTo"/>; it stays until changed.
    /// </summary>
    public bool FailFast { get; set; }

    /// <summary>
    /// When Provenance's own navigation finds no way to the goal on its map, the trip fails at once, without unsticking or
    /// starting over from the zone's aetheryte: for a caller with other places to try (a hunt's other spawn areas). Off for
    /// every other trip. Set before <see cref="GoTo"/>; it stays until changed.
    /// </summary>
    public bool GiveUpOnMapAnswer { get; set; }

    /// <summary>Allow a walk to restart from an aetheryte in this zone. Housing districts share a zone across wards.</summary>
    public bool AllowInZoneTeleport { get; set; } = true;

    /// <summary>
    /// The rescue a map answer can use: the usual one, but none when the trip just came from that aetheryte or the character stands at
    /// it, as the map would only be asked the same again.
    /// </summary>
    private Teleporter.Destination? MapAnswerRescue => MayRescue && Rescue() is { } to && !JustUsed(to.AetheryteId) ? to : null;

    /// <summary>The trip just came out at that aetheryte, or the character stands at it.</summary>
    private bool JustUsed(uint aetheryte)
        => !arrival.MayRescueTo(aetheryte) || Interact.Crystal(aetheryte) is { } crystal && Interact.InReach(crystal) == true;

    /// <summary>The map answered "no way" at the crystal just used: whether it knows one from another of the zone's (<see cref="NextCrystalAsk"/>), and the answer it gave.</summary>
    private (NextCrystalAsk Ask, NavFailure After)? nextCrystal;

    private bool AskNextCrystal(NavFailure ended, Vector3 goal)
    {
        // One stopped by the ground it would take off from or land on isn't a matter of where it starts.
        if (!MayRescue || GiveUpOnMapAnswer || ended.TakeOffRefused || ended.LandingRefused) return false;
        var options = Options(Aetherytes(territory), needed: true);
        if (NextCrystalAsk.Start(options, JustUsed, Spendable, MapTimes(goal, !NoFly && !OnFoot && MayFlyIn(territory)), Seconds) is not { } ask) return false;
        nextCrystal = (ask, ended);
        Navigator.Stop();
        Note($"{what}: {Navigator.Name}: {ended.Text} (the map's answer from the crystal just used; asking it for a way from another of the zone's)");
        return true;
    }

    /// <summary>On from the zone's other crystal once the map has found a way from it, else the trip ends with the answer it had.</summary>
    private void TickNextCrystal()
    {
        var (ask, ended) = nextCrystal!.Value;
        Status = L($"Working out the way to {what}");
        if (!ask.Tick(Seconds, out var next)) return;
        nextCrystal = null;
        var to = next == null ? null : Aetherytes(territory).FirstOrDefault(d => d.AetheryteId == next.Id);
        var held = to != null && Teleporter.Refuses(to);
        if (to != null && !held && MayRescue)
        {
            Note($"{what}: the map has a way from {to.Name}; starting over from there");
            TeleportInZone(to);
            return;
        }
        Note($"{what}: {(held ? "the game's ticket question holds back the start from the zone's other crystal" : "no other crystal of the zone has a way there on the map")}; giving up");
        RouteRefusal = walkLeg.DestinationRefusal(ended, exactLanding);
        FailToReach(ended.Text, rescueHeld: held);
    }

    /// <summary>The shipped table's times to the goal for <see cref="Rescue"/>, asked as the walk begins (null: none to go by).</summary>
    private System.Threading.Tasks.Task<Func<TeleportOption, TravelTime?>?>? rescueTimes;

    private void AskRescueTimes()
        => rescueTimes = MayRescue && MayMount && Nav.OwnNavigator.MayRideIn(territory)
            ? ShippedTimes(new Vector3(approx.X, approxHeight.Value ?? 0, approx.Y), !NoFly && MayFlyIn(territory)) : null;

    /// <summary>
    /// Where the rescue within the zone teleports to (<see cref="TeleportChoice.Rescue"/>): the aetheryte nearest the goal, but none the
    /// shipped table knows has no way to it, nor one that costs more than may be spent (<see cref="Spendable"/>). Null where none is left.
    /// </summary>
    private Teleporter.Destination? Rescue()
    {
        var goal = new Vector3(approx.X, 0, approx.Y);
        var unlocked = Aetherytes(territory);
        // A zone only an estate leads to (no public aetheryte unlocked).
        if (unlocked.Count == 0) return Teleporter.NearestTo(territory, goal) is { } home && Fee(home) <= Spendable ? home : null;
        var table = rescueTimes is { IsCompletedSuccessfully: true, Result: { } shipped } ? shipped : null;
        return TeleportChoice.Rescue(Options(unlocked, needed: true), goal, table, Spendable) is { } pick ? unlocked.First(d => d.AetheryteId == pick.Id) : null;
    }

    /// <summary>The aetheryte this trip last came out at after a teleport.</summary>
    private readonly TeleportArrival arrival = new();

    /// <summary>
    /// The character has come out in the goal's zone, its map is ready, and the trip hasn't decided how to go on from there (not on a way
    /// that leads over a town's aethernet): the moment a caller can still choose another goal without turning the character round.
    /// </summary>
    public bool BeforeFirstStep => Current == State.WaitingForMap && !aethernetOnly && !Hopping
        && Services.ClientState.TerritoryType == territory && Navigator.Ready;

    public bool AllowRecoveryTeleport { get; init; } = true;

    /// <summary>
    /// The goal is a bare spot another plugin named, with nothing standing there: when the way ends short of it, that is where the ground
    /// ends, and the trip fails there instead of unsticking and paying for the rescue teleport to get the same answer. So does a trip on
    /// foot to one with no ground near it (<see cref="NavEndRule.OutOfReach"/>).
    /// </summary>
    public bool BareSpot { get; init; }

    /// <summary>Hears the aetheryte and the gil it takes (0: a ticket pays) once before each teleport's cast, this trip's legs' too.</summary>
    public Action<string, long>? Teleports { get; init; }
    private bool teleportSaid;

    /// <summary>This trip may start over from the zone's aetheryte (once), whatever that costs.</summary>
    private bool MayRescue => AllowRecoveryTeleport && AllowInZoneTeleport && !PaidForNothing && !OnFoot && !KeepMount && !FailFast && !aethernetOnly && inZoneTeleports == 0;

    /// <summary>Not while the game asks its ticket question for another teleport: it would refuse this one, and the character stand there for it.</summary>
    private bool CanRecoverByTeleport => MayRescue && Rescue() is { } to && !Teleporter.Refuses(to);

    /// <summary>Only that question keeps the trip from the rescue: once it is answered, the spot may be reached after all.</summary>
    private bool RescueHeld => MayRescue && Rescue() is { } to && Teleporter.Refuses(to);

    /// <summary>
    /// The rules for buildings and raised floors (Travel.Indoors.cs): out of a building on foot first, a target under a
    /// roof reached on foot after landing, and never getting off in the air beside the target. For trips to NPCs
    /// (quest NPCs, vendors, appraisers, delivery clients turn it on); off, a trip goes exactly as it always did
    /// (gathering under tree canopies, cliff nodes).
    /// </summary>
    public bool RoofAware { get; set; }

    /// <summary>Provenance's own navigation may mount up on its own on a long walk: not while carrying something on foot or walking out of a building.</summary>
    private bool MayMount => !OnFoot && !StayOnFoot;

    /// <param name="exactPosition">The real target once it's in view (an NPC or a bell); null until then.</param>
    /// <param name="height">
    /// The target's height when it's known (a quest's Level row or spawn point): the walk goes for the walkable point at
    /// that height, not the one at the player's (a spot up on a cliff, not the foot of it), and arrives only within
    /// <see cref="SpotRise"/> of it. Null, as for every trip that doesn't give one: from the player's height, as before.
    /// </param>
    /// <param name="useAethernet">Allow shard menus along the way. A direct trip uses a regular teleport and ordinary movement.</param>
    /// <param name="useSavedLanding">Apply the player's landing, unless the caller routes via that spot itself.</param>
    /// <param name="exactLanding">
    /// The caller routes to a spot of its own to land on (a tribe's quest giver's saved landing, the Qitari table spot): a flight comes
    /// down on it as found, as on a landing the player saved.
    /// </param>
    /// <param name="variedEnd">
    /// The trip may end anywhere inside its range (an NPC, a vendor, an ordinary gathering node): Provenance's own navigation then
    /// ends at a varied spot on the side it arrives from. Never for a spot to stand on (a fishing stand, a recorded stand), and
    /// never on the way to a saved landing, a walk out of a building.
    /// </param>
    /// <param name="landOnGoal">
    /// A flight comes down on the exact target itself, strictly (a vista on a plank or an awning the flight map has no free air over,
    /// <see cref="TripRequest.LandOnGoal"/>). Needs <paramref name="exactPosition"/>.
    /// </param>
    /// <param name="landIn">
    /// The trip ends by a flight that comes down anywhere in this area, the target inside it, and by nothing else
    /// (<see cref="TripRequest.LandIn"/>). Needs <paramref name="exactPosition"/>.
    /// </param>
    /// <param name="downFirst">
    /// The trip may set out hovering near the target, over a landing the game refused: it isn't there yet, and is given a way down first.
    /// </param>
    /// <param name="walkRise">
    /// How far above or below the spot the walk counts as there (<see cref="Logic.Quests.StepPlan.WalkRise"/>: a quest's marked spot or area); 0, the
    /// navigator's usual. Not for a saved landing, which is walked to like any spot to stand on.
    /// </param>
    /// <param name="heightFromTable"><paramref name="height"/> is the shipped vendor table's, which a patch can make wrong (<see cref="SpotHeight"/>).</param>
    /// <param name="fromArrival">
    /// The goal is chosen again where the last trip came out (<see cref="BeforeFirstStep"/>): the trip keeps that aetheryte, so that no map
    /// answer pays for a teleport to it (<see cref="TeleportArrival"/>).
    /// </param>
    public void GoTo(string description, uint territoryId, Vector2 approximateXz, float withinYalms, Func<Vector3?>? exactPosition, float? height = null,
        bool useAethernet = true, bool useSavedLanding = true, bool variedEnd = false, bool exactLanding = false, bool landOnGoal = false, LandingArea? landIn = null, bool downFirst = false,
        float walkRise = 0f, bool heightFromTable = false, bool fromArrival = false)
    {
        // A spot the player saved for this NPC: the trip ends there, at its height (walked to like any known spot).
        var saved = SavedLandingFor(useSavedLanding, territoryId, approximateXz);
        if (saved != null)
        {
            var spot = saved.Spot;
            approximateXz = new Vector2(spot.X, spot.Z);
            height = spot.Y;
            exactPosition = () => spot;
            withinYalms = Math.Min(withinYalms, 1.5f);
        }
        what = description;
        teleportClock.CutShort();
        // A cast running as the trip starts (the clock only sees frames while a trip runs): a teleport waits for it to be over.
        teleportClock.Frame(Seconds, Services.Condition[ConditionFlag.Casting], GameState.AreaLoads.Loading);
        // The same trip again (resumed): on with the aetheryte chosen before while the game still holds that teleport back, as an answer
        // given while the aetherytes are weighed once more would be lost.
        var again = territory == territoryId && approx == approximateXz;
        teleportTo = again && teleportTo is { } before && Teleporter.HoldsBack(before) ? before : null;
        // Asked for while it is under way, it is the same trip: the ledges it missed stay counted.
        if (!again || Done || Current == State.Idle) misses = new();
        territory = territoryId;
        approx = approximateXz;
        approxHeight = new(height, heightFromTable && saved == null);
        range = withinYalms;
        // A saved landing is the player's own spot: the trip ends on it.
        this.variedEnd = variedEnd && saved == null;
        this.exactLanding = saved != null || exactLanding;
        this.landOnGoal = landOnGoal && saved == null && exactPosition != null;
        this.landIn = saved == null && exactPosition != null ? landIn : null;
        this.downFirst = downFirst;
        spotWalkRise = saved == null ? walkRise : 0f;
        exact = exactPosition;
        stuckCount = ladderSkip = noLoadRetries = 0;
        castBrokenOff = false;
        pickBusySince = default;
        // Server-load refusals are counted per trip, not per Travel object.
        congestion.Reset();
        Failure = null;
        RouteRefusal = null;
        ticket = leftTicket = null;
        heldByTicket = false;
        StoppedByPlayer = false;
        takenElsewhere = null;
        SpotOutOfReach = PassingRefusal = RescueWasHeld = SteeringConflict = false;
        walkingTo = null;
        mountUntil = default;
        checkedBelow = triedLaunch = false;
        otherLaunch = null;
        unstuckUntil = default;
        walkDeadline = DateTime.UtcNow.AddMinutes(5);
        hopFrom = hopTo = 0;
        hopped = !useAethernet;
        hopOptional = false;
        aethernetAsk?.Cancel();
        aethernetAsk = null;
        hopAsked = false;
        hopTalkAt = double.NaN;
        mainCrystal = false;
        aethernetOnly = false;
        fromOutside = outsideShut = teleportSaid = false;
        walkWider = false;
        crystalTrip?.Cancel();
        crystalTrip = null;
        walkLeg = new();
        standstill.Reset();
        viaFoundation = false;
        border.Reset(mayHop: useAethernet);
        firmamentHop = false;
        landingSince = default;
        dismountTried = false;
        airArrivalSince = default;
        airArrivalPress = default;
        airArrivalPresses = 0;
        airArrivalMoved = false;
        lastPath = null;
        pathFailNoted = false;
        forceTeleport = false;
        inZoneTeleports = 0;
        choiceMayLand = false;
        arrival.NewTrip(fromArrival);
        teleportAsk?.Cancel();
        teleportAsk = null;
        nextCrystal?.Ask.Cancel();
        nextCrystal = null;
        heldTeleport = null;
        heldTo = null;
        heldTimes = null;
        noWayFrom = null;
        inZoneAsked = false;
        inZoneBusySince = null;
        inZoneChoice = false;
        noPath = false;
        lastNavFailure = null;
        lastIssue = default;
        lastIssuedTo = null;
        closedIn = false;
        reachHeldNoted = false;
        reachAskedAt = default;
        redirectPending = false;
        ResetIndoors(trip: true);
        Current = State.Idle;
        dismountsSeen = DismountsPressed;
        Note($"trip to {what} in {Place(territory)} (zone {territory}), within {range:0.#} yalms, from {Place(Services.ClientState.TerritoryType)} (zone {Services.ClientState.TerritoryType})"
             + (saved != null ? $"; to the spot saved for {saved.Name}, {Where(saved.Spot)}" : ""));
        if (Services.ClientState.TerritoryType == territory) { Enter(State.WaitingForMap, 90); return; }
        if (OnFoot) { Fail(L($"{what} is in another zone, and what you carry doesn't go along on a teleport.")); return; }
        if (useAethernet && territory == Firmament) { StartFirmament(); return; }
        // The one reach rule (Teleporter.WayInto): a teleport, else the aethernet, else walked in across zone lines from where the trip can get to.
        var goal = new Vector3(approx.X, approxHeight.Value ?? 0, approx.Y);
        var shut = ShutBefore;
        var (way, borderRoute) = Teleporter.WayInto(territory, goal, useAethernet, fromHere: true, borders: !border.NoBorders, shut: shut);
        // Nothing but a line that was shut before: tried again, as the story may have opened it since.
        if (way == ReachWay.None && shut.Count > 0) (way, borderRoute) = Teleporter.WayInto(territory, goal, useAethernet, fromHere: true, borders: !border.NoBorders);
        switch (way)
        {
            case ReachWay.Here:
                Enter(State.WaitingForMap, 90);
                return;
            case ReachWay.Teleport:
                Enter(State.Teleporting);
                return;
            case ReachWay.Aethernet when StartNearestHop():
                return;
            case ReachWay.Border:
                StartBorders(borderRoute!, "no unlocked aetheryte or shard leads there");
                return;
        }
        FailToReach(ToUnlock(useAethernet) ?? (useAethernet ? L($"No unlocked aetheryte or aethernet shard leads to {Place(territory)}.") : L($"No unlocked aetheryte leads directly to {Place(territory)}.")));
    }

    /// <summary>By the town's aetheryte and the attuned stop nearest the goal; false where none leads into the zone.</summary>
    private bool StartNearestHop()
    {
        if (Teleporter.AethernetRoute(territory, approx) is not { } r) return false;
        aethernetOnly = true;
        hopped = true;
        StartHop(r.Main.TerritoryId, r.Main.AetheryteId, r.Shard);
        return true;
    }

    /// <summary>
    /// The trip may enter the zone from outside where that is quicker: not a direct trip, one of another plugin's (its gil limit was set
    /// for the usual way), one that keeps its quest mount, nor a leg of another trip.
    /// </summary>
    private bool MayComeFromOutside => !outsideShut && border.MayHop && !PlainLeg && !border.NoBorders && !NoShards && !HoldTeleportsToGil && !KeepMount && !OnFoot;

    /// <summary>
    /// The ways into the zone from outside it (<see cref="WaysIn"/>): by every attuned stop of a town's aethernet in it, but one that let a
    /// trip down since the plugin started, each at what its teleport costs.
    /// </summary>
    private List<TeleportOption> AskWaysIn()
    {
        var me = Services.Objects.LocalPlayer?.Position;
        var here = Services.ClientState.TerritoryType;
        var times = Navigator.TimesIn(territory);
        var found = new List<TeleportOption>();
        foreach (var (main, shard) in Teleporter.StopsFromOutside(territory))
        {
            if (shutStops.Contains((Nav.NavigationExperience.Character, shard)) || Teleporter.Position(shard) is not { } at) continue;
            var option = Options([main])[0];
            // In that town already: no teleport, but the way to its aetheryte.
            float? toCrystal = main.TerritoryId == here && me is { } stands && option.At is { } crystal
                ? Vector2.Distance(new(stands.X, stands.Z), new(crystal.X, crystal.Z)) : null;
            found.Add(option with
            {
                Name = $"{main.Name} > {Teleporter.AethernetName(shard)}", At = at, Gil = toCrystal == null ? option.Gil : 0,
                Then = WaysIn.ByHop(shard, times, toCrystal),
            });
        }
        return found;
    }

    /// <summary>Zone lines that didn't take the character across (by character): later trips go round them from the start where they can.</summary>
    private static readonly HashSet<(ulong Character, ZoneBorder Line)> shutLines = [];
    /// <summary>This character's <see cref="shutLines"/>, those of the trip under way among them.</summary>
    private static List<ZoneBorder> ShutBefore => [.. shutLines.Where(s => s.Character == Nav.NavigationExperience.Character).Select(s => s.Line)];

    /// <summary>Stops a trip took as the quicker way into their zone and didn't get through (by character): left out from then on, as each try costs a teleport.</summary>
    private static readonly HashSet<(ulong Character, uint Shard)> shutStops = [];

    /// <summary>Into the zone from outside it, by a town's aethernet.</summary>
    private void ComeFromOutside(TeleportOption way, WayOn then)
    {
        // The zone's own aetherytes were weighed with it: not again on arriving.
        inZoneAsked = true;
        fromOutside = true;
        hopped = true;
        StartHop(Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Aetheryte>().GetRow(way.Id).Territory.RowId, way.Id, then.Shard);
    }

    /// <summary>
    /// The way in from outside didn't work (the stop isn't open to the character, its crystal out of reach): on from where it stands to
    /// one of the zone's own aetherytes, and no further teleport after that one (<see cref="PaidForNothing"/>). False where that isn't
    /// what the trip was doing.
    /// </summary>
    private bool GoTheUsualWay(string why)
    {
        if (!fromOutside) return false;
        fromOutside = false;
        outsideShut = true;
        shutStops.Add((Nav.NavigationExperience.Character, hopTo));
        Note($"{what}: the way in from outside the zone didn't work ({why}); going the usual way");
        crystalTrip?.Cancel();
        crystalTrip = null;
        Navigator.Stop();
        walkingTo = null;
        hopFrom = hopTo = 0;
        hopTalkAt = double.NaN;
        teleportTo = null;
        hopped = false;
        Enter(State.Teleporting);
        return true;
    }

    /// <summary>
    /// The area didn't change at a zone line (closed to the character so far, or its box missed): left out, the way into the goal's zone is
    /// planned once more from where the character stands, by the same reach rule. False where nothing else leads there, at a second such line,
    /// or once the trip has paid for a teleport within a zone.
    /// </summary>
    private bool GoRoundShutLine()
    {
        if (border.Shut.Count > 1 || border.PaidInZone) return false;
        var goal = new Vector3(approx.X, approxHeight.Value ?? 0, approx.Y);
        var (way, route) = Teleporter.WayInto(territory, goal, border.MayHop, fromHere: true, shut: ShutBefore);
        // Nothing but a line that was shut on an earlier trip: tried again, as the trip's start does.
        if (way == ReachWay.None) (way, route) = Teleporter.WayInto(territory, goal, border.MayHop, fromHere: true, shut: border.Shut);
        Note($"{what}: the area didn't change at the zone line into zone {border.Shut[0].To}; without it: {way}");
        switch (way)
        {
            case ReachWay.Border:
                StartBorders(route!, "another zone line didn't open");
                return true;
            case ReachWay.Aethernet:
                border.Route = null;
                return StartNearestHop();
            case ReachWay.Teleport:
                border.Route = null;
                aethernetOnly = false;
                Enter(State.Teleporting);
                return true;
        }
        return false;
    }

    /// <summary>What the character has to attune to before a trip gets into the goal's zone; null when that isn't known.</summary>
    private string? ToUnlock(bool useAethernet) => Teleporter.MissingUnlock(territory, useAethernet) is { } unlock ? unlock + "." : null;

    private static Logic.Run.SavedLanding? SavedLandingFor(bool useSavedLanding, uint territoryId, Vector2 approximateXz)
        => useSavedLanding && Landings?.Invoke() is { Count: > 0 } all ? Logic.Run.SavedLandings.For(all, territoryId, approximateXz) : null;

    /// <summary>The next walk hands its new goal to the navigation trip under way (<see cref="Redirect"/>).</summary>
    private bool redirectPending;

    /// <summary>
    /// What the trip is doing, for whether a new goal can be handed to it while it keeps moving (<see cref="Logic.Run.TripRedirect"/>):
    /// walking or flying in the zone; busy with a move of its own (a walk out of a building, coming down, unsticking, a walk to take off,
    /// mounting up); a transporter's talk or ride; the navigation trip of this walk walking or flying along its way, not waiting for the
    /// map of a goal it was given meanwhile.
    /// </summary>
    public (bool Walking, bool OwnManoeuvre, bool TransportEvent, bool NavMoving) RedirectState => (
        Current == State.Walking && crystalTrip == null,
        walkingOut || onFootRest || descent != Descent.None || indoorPath != null || landingSince != default || airArrivalSince != default
            || unstuckUntil != default || otherLaunch != null || mountUntil != default,
        TransportEvent != LinkEventState.None,
        walkingTo != null && walkLeg.Owns(Navigator.ActiveRequest) && Navigator.CanRedirect(walkLeg.Request) && !Navigator.WaitingForRouteMap);

    /// <summary>
    /// A new goal in the same zone for the walk under way (a quest's target came into view on the way to its marker): the character
    /// keeps moving and the navigation works out the way there meanwhile (<see cref="Navigator.CanRedirect"/>), instead of the trip being
    /// stopped and started again. The arrival rules are the new goal's, as <see cref="GoTo"/> would set them; what the trip learned about the
    /// old target (its roof, its floor, a landing beside it) starts over. The caller checks <see cref="RedirectState"/> first. False, with
    /// nothing changed, when a saved landing applies to the new goal (that trip is started afresh).
    /// </summary>
    public bool Redirect(string description, Vector2 approximateXz, float withinYalms, Func<Vector3?>? exactPosition, float? height = null,
        bool useSavedLanding = true, float walkRise = 0f)
    {
        if (SavedLandingFor(useSavedLanding, territory, approximateXz) != null) return false;
        Note($"{what}: the goal is now {description}, within {withinYalms:0.#} yalms; re-aimed while moving");
        what = description;
        approx = approximateXz;
        approxHeight = new(height);
        range = withinYalms;
        exactLanding = false;
        spotWalkRise = walkRise;
        exact = exactPosition;
        stuckCount = ladderSkip = 0;
        walkDeadline = DateTime.UtcNow.AddMinutes(5);
        AskRescueTimes();
        standstill.Reset();
        landingSince = default;
        dismountTried = false;
        airArrivalSince = default;
        airArrivalPress = default;
        airArrivalPresses = 0;
        airArrivalMoved = false;
        checkedBelow = walkWider = false;
        lastIssuedTo = null;
        pathFailNoted = false;
        noPath = false;
        closedIn = false;
        reachHeldNoted = false;
        reachAskedAt = default;
        roofOverTarget = null;
        floorLooked = false;
        floorAtTarget = null;
        hoverChecked = false;
        dropRefusedNoted = false;
        landFirstLooked = false;
        indoorsOff = false;
        // The marker walk's floor and height aren't the new goal's; its request goes on (the next walk re-aims it).
        walkLeg.Redirected();
        redirectPending = true;
        return true;
    }

    /// <summary>Into the goal's zone across its zone lines: to each line's box in turn, the zone change after each awaited (bounded).</summary>
    private void StartBorders(BorderRoute route, string why)
    {
        // Standing in a zone the route passes through already: it starts here (nothing to cross before it).
        var here = (uint)Services.ClientState.TerritoryType;
        var from = route.Lines.ToList().FindLastIndex(l => l.Territory == here);
        if (from > 0) route = new BorderRoute(route.Lines.Skip(from).ToList());
        border.Route = route;
        border.At = 0;
        aethernetOnly = true; // no aetheryte in the goal's zone: a teleport can't restart the trip there
        Note($"{what}: walking into zone {territory} across {route.Lines.Count} zone line(s) ({why}): {Borders.Describe(route)}");
        StartBorderLeg();
    }

    /// <summary>The walk (with the teleport or hop it needs) to the current line's box, as a trip of its own that never plans borders itself.</summary>
    private void StartBorderLeg()
    {
        var line = border.Route!.Lines[border.At];
        border.NewLine(reached: Services.ClientState.TerritoryType == line.Territory);
        crystalTrip = new Travel
        {
            border = { NoBorders = true }, NoFly = NoFly, KeepMount = KeepMount, OnFoot = OnFoot, FailFast = FailFast, GiveUpOnMapAnswer = GiveUpOnMapAnswer,
            AllowInZoneTeleport = AllowInZoneTeleport && !PaidForNothing, AllowRecoveryTeleport = AllowRecoveryTeleport, NoShards = NoShards, NoPaidLinks = NoPaidLinks,
            HoldTeleportsToGil = HoldTeleportsToGil, Teleports = Teleports,
        };
        crystalTrip.GoTo(L($"the border of {Place(line.To)}"), line.Territory, new Vector2(line.At.X, line.At.Z), BorderRange, null, height: line.At.Y,
            useAethernet: border.MayHop, useSavedLanding: false);
        Enter(State.ToBorder, 600);
    }

    /// <summary>
    /// The border walk's zone changes, before anything ticks the walk to the line: the goal's zone (walk on in it), the next line's zone
    /// (on to that line), or, once the walk stood in the line's zone, any other zone (the trip fails). True when it took the tick.
    /// </summary>
    private bool BorderZoneChange()
    {
        if (Current is not (State.ToBorder or State.Crossing) || border.Route is not { } route) return false;
        var line = route.Lines[border.At];
        var here = (uint)Services.ClientState.TerritoryType;
        if (here == territory || here == line.To)
        {
            Note($"{what}: crossed the zone line from zone {line.Territory} into zone {here}");
            // Most walks cross before they arrive at the line: what they paid counts all the same, should a later line be shut.
            border.PaidInZone |= crystalTrip is { TeleportedInZone: true };
            DropBorderLeg();
            if (here == territory)
            {
                border.Route = null;
                Enter(State.WaitingForMap, 90);
            }
            else if (++border.At < route.Lines.Count) StartBorderLeg();
            else Fail(L($"Crossed into {Place(here)}, but the way on into {Place(territory)} wasn't found."));
            return true;
        }
        if (here == line.Territory) { border.Reached = true; return false; }
        if (!border.Reached) return false;
        if (Services.Objects.LocalPlayer is not { } player || TakenElsewhere(line.Territory, player.Position)) return true;
        DropBorderLeg();
        Fail(L($"Crossed into {Place(here)} instead of {Place(line.To)} on the way to {what}."));
        return true;
    }

    /// <summary>The walk to the line is over (crossed, or into the wrong zone): it and the navigator's move stop.</summary>
    private void DropBorderLeg()
    {
        crystalTrip?.Cancel();
        crystalTrip = null;
        Navigator.Stop();
    }

    /// <summary>To the Firmament: to Foundation's aetheryte (teleporting there if need be), then its "Travel to the Firmament".</summary>
    private void StartFirmament()
    {
        viaFoundation = true;
        hopTalkAt = double.NaN;
        hopWindows.Clear();
        var crystal = Teleporter.Position(FoundationAetheryte) ?? Vector3.Zero;
        Note($"{what}: to the Firmament through Foundation's aetheryte");
        crystalTrip = CrystalWalk();
        crystalTrip.GoTo(L("Foundation's aetheryte"), Foundation, new Vector2(crystal.X, crystal.Z), MainCrystalRange, () => Interact.Crystal(FoundationAetheryte)?.Position);
        crystalTrip.hopped = true;
        crystalTrip.mainCrystal = true;
        Enter(State.ToFirmament, 180);
    }

    /// <summary>The menu entry of Foundation's aetheryte that goes to the Firmament: it names the place, in the client's language.</summary>
    private static string FirmamentName
    {
        get
        {
            var place = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(Firmament)?.PlaceName.ValueNullable;
            var name = place?.NameNoArticle.ExtractText() is { Length: > 0 } bare ? bare : place?.Name.ExtractText() ?? "Firmament";
            return name.StartsWith("the ", StringComparison.OrdinalIgnoreCase) ? name[4..] : name;
        }
    }

    /// <summary>A walk to a crystal for another trip: it goes by the zone's own aetherytes, whatever is quicker.</summary>
    private bool PlainLeg { get; init; }

    /// <summary>The trip to a crystal, which never hops. It leaves this trip's other options (no flying, no shards …) out on purpose.</summary>
    private Travel CrystalWalk() => new()
    {
        hopped = true, PlainLeg = true, NoPaidLinks = NoPaidLinks, HoldTeleportsToGil = HoldTeleportsToGil, AllowRecoveryTeleport = AllowRecoveryTeleport, Teleports = Teleports,
        // To a hop that is only the quicker way in it pays for no second teleport: the zone's own aetheryte is there if it fails.
        AllowInZoneTeleport = !fromOutside && !PaidForNothing,
    };

    /// <summary>Walk (or teleport) to a crystal, then take the aethernet to a shard.</summary>
    /// <param name="optional">A shortcut inside the zone: when the hop doesn't work, the trip walks (<see cref="hopOptional"/>).</param>
    private void StartHop(uint crystalTerritory, uint from, uint to, bool optional = false)
    {
        hopFrom = from;
        hopTo = to;
        hopOptional = optional;
        hopTalkAt = double.NaN;
        hopWindows.Clear();
        Note($"{what}: taking the aethernet from {Teleporter.AethernetName(from)} to {Teleporter.AethernetName(to)}");
        // Already in the game's reach of the crystal (just teleported to a town's aetheryte, whose plaza can lie further out than the walk's
        // range): talked to from here, no walk.
        if (Services.ClientState.TerritoryType == crystalTerritory && Interact.Crystal(from) is { } near && Interact.InReach(near) == true)
        {
            Note($"{what}: the crystal is in reach from here ({Interact.Distance(near):0.0} yalms)");
            // Nothing of this trip's may still be moving the character while it talks.
            Navigator.Stop();
            crystalTrip = null;
            StartAethernet();
            return;
        }
        var crystal = Teleporter.Position(from) ?? Vector3.Zero;
        crystalTrip = CrystalWalk();
        crystalTrip.GoTo(L("the aethernet"), crystalTerritory, new Vector2(crystal.X, crystal.Z),
            Teleporter.IsMainAetheryte(from) ? MainCrystalRange : ShardRange,
            () => Interact.Crystal(from)?.Position);
        crystalTrip.hopped = true; // the walk to the crystal itself never hops
        crystalTrip.mainCrystal = Teleporter.IsMainAetheryte(from);
        Enter(State.ToCrystal, 120);
    }

    // Only for callers with their own hard deadline. An outstanding teleport still runs on real time.
    public void ResumeAfterScene(DateTime start, DateTime now)
    {
        if (Done || Current == State.Idle) return;
        (deadline, walkDeadline) = TravelLeg.ResumeDeadlines(deadline, walkDeadline, Current == State.Arriving, start, now);
        walkLeg.ResetIdle();
        standstill.Reset();
        heldTeleport?.Shift((now - start).TotalSeconds);
        crystalTrip?.ResumeAfterScene(start, now);
    }

    public void Cancel()
    {
        WatchCongestion(false);
        otherLaunch = null;
        teleportClock.CutShort();
        teleportAsk?.Cancel();
        nextCrystal?.Ask.Cancel();
        aethernetAsk?.Cancel();
        if (Current is not (State.Idle or State.Arrived or State.Failed)) Note($"{what}: cancelled while {Current}");
        if (Current is State.Walking or State.Crossing) Navigator.Stop();
        else LeaveCrystal();
        if (Current == State.Arriving && ticket != null) Teleporter.CancelHeld();
        crystalTrip?.Cancel();
        Current = State.Idle;
    }

    public void Tick()
    {
        if (Done || Current == State.Idle) return;
        NoteQuestMountDismount();
        // Before the loading screen's return: the clock needs to see the loading screen come.
        // Runs don't tick their trip while it is up: one that came and went since the teleport was asked for counts as seen.
        var loadCame = GameState.AreaLoads.Loading || Current == State.Arriving && GameState.AreaLoads.Sequence != arrivalLoad;
        if (teleportClock.Frame(Seconds, Services.Condition[ConditionFlag.Casting], loadCame) is { } notTimed)
            Note($"{what}: teleport not timed: {notTimed}");
        if (GameState.AreaLoads.Loading) return;
        if (choiceMayLand && GameState.AreaLoads.FinishedSince(arrivalLoad))
        {
            choiceMayLand = false;
            Note($"{what}: the teleport within the zone came after it was given up; it counts as this trip's one");
            inZoneTeleports++;
        }
        var player = Services.Objects.LocalPlayer;
        // A zone line can take us to the destination while approaching the source crystal (Limsa).
        // Never project the old crystal onto the new zone's floor or count the crossing as a timed hop.
        if (Current is State.ToCrystal or State.ToFirmament && crystalTrip is { } approach
            && TravelLeg.SkipCrystal(Services.ClientState.TerritoryType, approach.territory, territory))
        {
            approach.Cancel();
            crystalTrip = null;
            hopTo = 0;
            viaFoundation = false;
            Enter(State.WaitingForMap, 90);
            return;
        }
        if (BorderZoneChange()) return;
        switch (Current)
        {
            case State.ToBorder:
            {
                var line = border.Route!.Lines[border.At];
                crystalTrip!.Tick();
                Status = crystalTrip.Status;
                // The game moves the character into the next zone: Provenance's own move, not the player's (the Security check).
                if (!border.CrossingExpected && border.Reached && player != null && Vector3.Distance(player.Position, line.At) < CrossingApproach)
                {
                    border.CrossingExpected = true;
                    border.ApproachFrom = player.Position;
                    MoveIntent.Expect(CrossingMoveSeconds, "across a zone line");
                }
                if (crystalTrip.Current == State.Failed)
                {
                    StoppedByPlayer = crystalTrip.StoppedByPlayer;
                    if (crystalTrip.SteeringConflict) FailSteeringConflict(crystalTrip.Failure!);
                    else if (crystalTrip.SpotOutOfReach)
                        FailToReach(L($"Couldn't get to the border of {Place(line.To)}: {crystalTrip.Failure}"), crystalTrip.PassingRefusal, crystalTrip.RescueWasHeld);
                    else Fail(crystalTrip.Failure!);
                    return;
                }
                if (DateTime.UtcNow > deadline)
                {
                    crystalTrip.Cancel();
                    crystalTrip = null;
                    Fail(L($"Took too long to reach the border of {Place(line.To)}."));
                    return;
                }
                if (crystalTrip.Current == State.Arrived)
                {
                    Note($"{what}: at the zone line into zone {line.To} without a zone change yet; waiting up to {CrossingPatience:0} s");
                    border.PaidInZone |= crystalTrip.TeleportedInZone;
                    crystalTrip = null;
                    border.CrossingExpected = false;
                    border.CrossingFrom = player?.Position;
                    Enter(State.Crossing, CrossingPatience);
                }
                return;
            }

            case State.Crossing:
            {
                var line = border.Route!.Lines[border.At];
                Status = L($"Crossing into {Place(line.To)}");
                if (!border.CrossingExpected) { border.CrossingExpected = true; MoveIntent.Expect(CrossingMoveSeconds, "across a zone line"); }
                // The player took over the walk into the box: theirs, not a line out of reach.
                if (Navigator.Failure is { } steered && walkLeg.Owns(steered.SteeringRequest))
                {
                    StoppedByPlayer = steered.ByPlayer;
                    FailSteeringConflict(steered.Text);
                    return;
                }
                // Walked off from the line before any walk of this trip's: the player's doing.
                if (!border.CrossingPushed && player != null && border.CrossingFrom is { } stood
                    && Vector2.Distance(new Vector2(player.Position.X, player.Position.Z), new Vector2(stood.X, stood.Z)) > 4f)
                {
                    StoppedByPlayer = true;
                    Fail(L("Stopped by you: the character was moved away from the border."));
                    return;
                }
                // Halfway through the wait: once more into the box, a few yalms past its middle in the way the character came.
                if (!border.CrossingPushed && player != null && DateTime.UtcNow > deadline - TimeSpan.FromSeconds(CrossingPatience / 2))
                {
                    border.CrossingPushed = true;
                    var came = border.ApproachFrom ?? player.Position;
                    var across = new Vector3(line.At.X - came.X, 0, line.At.Z - came.Z);
                    var past = across.LengthSquared() > 0.01f ? line.At + Vector3.Normalize(across) * 3f : line.At;
                    Note($"{what}: no zone change at the line; walking on into its box, to {Where(past)}");
                    MoveTo(past, false, mayMount: false, within: 0.5f);
                }
                if (DateTime.UtcNow > deadline)
                {
                    Navigator.Stop();
                    border.Shut.Add(line);
                    shutLines.Add((Nav.NavigationExperience.Character, line));
                    if (GoRoundShutLine()) return;
                    FailToReach(L($"Reached the border of {Place(line.To)}, but the area didn't change (the way may not be open to you yet)."));
                }
                return;
            }

            case State.Teleporting:
                if (DateTime.UtcNow < nextTry) return;
                // Something else (GatherBuddy Reborn) may have brought us here already. Not for a teleport within the zone,
                // which is wanted for itself.
                if (!forceTeleport && Services.ClientState.TerritoryType == territory && !Services.Condition[ConditionFlag.Casting])
                {
                    // Or this trip's own teleport, come after it was given up and asked for again.
                    arrival.Arrived();
                    Enter(State.WaitingForMap, 90);
                    return;
                }
                if (ClearsHeldTeleport()) return;
                var dest = TeleportDestination(out var noMappedRoute);
                // Another way into the zone was chosen, and has begun.
                if (Current != State.Teleporting) return;
                if (dest == null)
                {
                    // The teleport choice is waiting for the table's and the map's times (a bounded wait each, TeleportAsk.MapWait).
                    if (teleportAsk != null) { Status = L($"Choosing the aetheryte in {Place(territory)}"); return; }
                    FailToReach(ToUnlock(border.MayHop) ?? L($"No unlocked aetheryte leads to {Place(territory)}."));
                    return;
                }
                // One within the zone was chosen within the limit.
                if (HoldTeleportsToGil && !forceTeleport && RunGil.OverLimit(GilLeft?.Invoke(), Fee(dest)))
                {
                    Fail(L($"The teleport to {dest.Name} costs {dest.GilCost:N0} gil, more than your gil limit still allows."));
                    return;
                }
                if (noMappedRoute)
                {
                    // The choice is cached. Hold once so the player can stop before spending gil, even if a cast needs a retry.
                    Status = L("Provenance's map shows no route from any unlocked aetheryte. Teleporting in 3 seconds to check the area.");
                    Note("No route on the saved map from any unlocked aetheryte; checking the live map after teleporting.");
                    nextTry = DateTime.UtcNow.AddSeconds(3);
                    return;
                }
                // Another cast running, or just ended (its loading screen may still come): asked for now, the teleport would be
                // refused, or someone else's would be timed as ours. Waited for within the step's deadline.
                if (!teleportClock.Quiet(Seconds))
                {
                    if (DateTime.UtcNow > deadline)
                    {
                        if (inZoneChoice) WalkInstead("another cast kept running");
                        else Fail(L($"Couldn't teleport to {dest.Name}: another cast kept running."));
                        return;
                    }
                    Status = L("Waiting for the cast to finish");
                    return;
                }
                Status = L($"Teleporting to {dest.Name}");
                if (!teleportSaid) Teleports?.Invoke(dest.Name, Fee(dest));
                teleportSaid = true;
                if (Teleporter.Teleport(dest, out ticket) is { } why)
                {
                    switch (TeleportRefusals.After(inZoneChoice, DateTime.UtcNow > deadline))
                    {
                        case TeleportRefusal.Walk:
                            WalkInstead(why);
                            return;
                        case TeleportRefusal.Fail:
                            castBrokenOff = noLoadRetries > 0;
                            heldByTicket = Teleporter.Asking;
                            Fail(L($"Couldn't teleport to {dest.Name}: {why}."));
                            return;
                    }
                    nextTry = DateTime.UtcNow.AddSeconds(1);
                    return;
                }
                teleportSaid = false;
                // Only now: one the game refused isn't where the character comes out.
                arrival.Asked(dest.AetheryteId);
                teleportClock.Cast(Seconds, inZone: Services.ClientState.TerritoryType == territory);
                Enter(State.Arriving, 45);
                return;

            case State.ToCrystal:
                crystalTrip!.Tick();
                Status = crystalTrip.Status;
                if (crystalTrip.Current == State.Failed)
                {
                    if (crystalTrip.SteeringConflict) FailSteeringConflict(crystalTrip.Failure!);
                    else HopFailed(crystalTrip.Failure!);
                    return;
                }
                if (crystalTrip.Current == State.Arrived) { StartAethernet(); }
                return;

            case State.ToFirmament:
                crystalTrip!.Tick();
                Status = crystalTrip.Status;
                if (crystalTrip.Current == State.Failed)
                {
                    if (crystalTrip.SteeringConflict) FailSteeringConflict(crystalTrip.Failure!);
                    else Fail(crystalTrip.Failure!);
                    return;
                }
                if (crystalTrip.Current == State.Arrived) { tries = 0; Enter(State.FirmamentMenu, CrystalTalkWithin); }
                return;

            case State.FirmamentMenu:
            {
                Status = L("Travelling to the Firmament");
                if (DateTime.UtcNow < nextTry || !menuWait.Over(DateTime.UtcNow)) return;
                if (Interact.Menu() is { Count: > 0 } options)
                {
                    NoteHopWindows();
                    // A menu entry is a callback: never while the game has scene tasks pending.
                    if (Scene.Busy)
                    {
                        if (DateTime.UtcNow > deadline) { Fail(L("Foundation's aetheryte stayed busy.")); return; }
                        nextTry = DateTime.UtcNow.AddSeconds(0.3);
                        return;
                    }
                    var name = FirmamentName;
                    var entry = options.FindIndex(e => e.Text.Contains(name, StringComparison.CurrentCultureIgnoreCase));
                    if (entry < 0 && hopWindows.Count == 0)
                    {
                        // Up before the first word with the aetheryte: the player's or another's, waited on and never closed.
                        if (DateTime.UtcNow > deadline) { Fail(L("Foundation's aetheryte didn't open its menu.")); return; }
                        nextTry = DateTime.UtcNow.AddSeconds(1);
                        return;
                    }
                    if (entry < 0)
                    {
                        Note($"{what}: Foundation's aetheryte menu has no Firmament entry: {string.Join(" / ", options.Select(e => e.Text.Trim()))}");
                        CloseHopWindows();
                        Fail(L("Foundation's aetheryte doesn't offer the Firmament (it opens once Ishgard's restoration has begun)."));
                        return;
                    }
                    MoveIntent.Expect(40, "to the Firmament");
                    Note($"{what}: \"{options[entry].Text.Trim()}\"");
                    options[entry].Select();
                    Enter(State.Arriving, 40);
                    return;
                }
                if (Interact.SkipTalk()) { nextTry = DateTime.UtcNow.AddSeconds(0.3); return; }
                var crystal = Interact.Crystal(FoundationAetheryte);
                if (crystal != null && Interact.Refusal(crystal) is { } unreachable)
                {
                    Fail(L($"Foundation's aetheryte couldn't be talked to ({unreachable.TrimEnd('.')})."));
                    return;
                }
                if (DateTime.UtcNow > deadline || tries >= CrystalClicks)
                {
                    Fail(L("Foundation's aetheryte didn't open its menu."));
                    return;
                }
                var started = false;
                if (crystal != null)
                {
                    NoteCrystalReach(crystal);
                    var sent = Interact.TryStart(crystal, travels: true, rules: new LinkRules(NoPaid: NoPaidLinks));
                    if (sent.HasValue) tries++;
                    started = Talked(sent);
                }
                AwaitWindow(1.5, started ? () => MenuOffers([FirmamentName]) : null);
                return;
            }

            case State.Aethernet when firmamentHop:
                TickFirmamentAethernet();
                return;

            case State.Aethernet:
                Status = L("Taking the aethernet");
                if (DateTime.UtcNow < nextTry || !menuWait.Over(DateTime.UtcNow)) return;
                if (Interact.Ready("TelepotTown") != null)
                {
                    NoteHopWindows();
                    // The pick is an agent event: never while the game has scene tasks pending. The list can't be closed
                    // while busy either, so past the wait's own limit the trip stops with the reason, the list left open.
                    if (Scene.Busy)
                    {
                        if (pickBusySince == default) pickBusySince = DateTime.UtcNow;
                        else if (DateTime.UtcNow - pickBusySince > PickBusyFor)
                        {
                            Fail(L($"The aethernet at {Teleporter.AethernetName(hopFrom)} stayed busy."));
                            return;
                        }
                        nextTry = DateTime.UtcNow.AddSeconds(0.3);
                        return;
                    }
                    pickBusySince = default;
                    if (listSince == default) listSince = DateTime.UtcNow;
                    hopWindows.Add("TelepotTown"); // picked from here on: the trip's to close, whoever opened it, as the walk can't go on under it
                    var pick = Teleporter.TakeAethernet(hopTo);
                    if (pick == Teleporter.AethernetPick.Taken) { Enter(State.Arriving, 40); return; }
                    if (DateTime.UtcNow - listSince > ListPatienceFor(pick))
                    {
                        // The window is open but can't take us there: HopFailed closes it, so the character isn't left in it.
                        var stop = Teleporter.AethernetName(hopTo);
                        HopFailed(pick switch
                        {
                            Teleporter.AethernetPick.Locked => L($"The aethernet stop {stop} isn't attuned."),
                            Teleporter.AethernetPick.NotReady => L("The aethernet list here stayed empty."),
                            _ => L($"The aethernet here doesn't list {stop}."),
                        });
                        return;
                    }
                    AwaitWindow(0.5, pick == Teleporter.AethernetPick.Locked ? null : () => ListOffers(hopTo, byPlace: false));
                    return;
                }
                listSince = default;
                pickBusySince = default;
                if (Interact.Menu() is { Count: > 0 } menu)
                {
                    NoteHopWindows();
                    // A menu entry is a callback: never while the game has scene tasks pending.
                    if (Scene.Busy)
                    {
                        if (DateTime.UtcNow > deadline) { HopFailed(L($"The aethernet at {Teleporter.AethernetName(hopFrom)} stayed busy.")); return; }
                        nextTry = DateTime.UtcNow.AddSeconds(0.3);
                        return;
                    }
                    aethernetSaw = L($"a menu came up ({string.Join(" / ", menu.Select(e => e.Text.Trim()))}), but not the aethernet");
                    if (AethernetGivenUp()) return;
                    tries++;
                    // Another menu than the crystal's (the player's, or one left up before the hop) is waited on, never picked from.
                    ChooseAethernet(menu);
                    // Only the list ends the wait: the menu just answered can still be up.
                    AwaitWindow(1, () => ListOffers(hopTo, byPlace: false));
                    return;
                }
                if (AethernetGivenUp()) return;
                var talked = false;
                if (Interact.Crystal(hopFrom) is { } crystalObj)
                {
                    var away = Interact.Distance(crystalObj);
                    if (Interact.Refusal(crystalObj) is { } refused)
                    {
                        Note($"{what}: the crystal ({away:0.0} yalms away) couldn't be talked to: {refused}");
                        aethernetSaw = L($"the crystal ({away:0.0} yalms away) couldn't be talked to ({refused.TrimEnd('.')})");
                        AethernetGivenUp(refused: true);
                        return;
                    }
                    NoteCrystalReach(crystalObj);
                    var sent = Interact.TryStart(crystalObj, travels: true, rules: new LinkRules(NoPaid: NoPaidLinks));
                    if (sent.HasValue) tries++;
                    talked = Talked(sent);
                    aethernetSaw = talked
                        ? L($"talking to the crystal ({away:0.0} yalms away) opened nothing")
                        : L($"the crystal ({away:0.0} yalms away) couldn't be talked to");
                }
                else aethernetSaw = L("no aetheryte or aethernet shard was found there");
                AwaitWindow(1.5, talked ? () => ListOffers(hopTo, byPlace: false) || MenuOffers(AethernetLabels()) : null);
                return;

            case State.Arriving:
                var loaded = GameState.AreaLoads.FinishedSince(arrivalLoad);
                var congested = !loaded && CongestionWatch.SeenSince(arrivingAt);
                if (!loaded && Teleporter.WaitForTicket(ticket, congested) is { } wait)
                {
                    teleportClock.CutShort(); // A player's decision is not time spent casting.
                    if (!wait.Failed) Status = wait.Status;
                    else if (TeleportRefusals.After(inZoneChoice, pastDeadline: true) == TeleportRefusal.Walk)
                    {
                        // The question stays the player's, but the teleport isn't wanted any more once the character is on its way, nor
                        // by a later trip that would stand and wait for the same answer.
                        leftTicket = ticket;
                        Teleporter.CancelHeld(forGood: true);
                        WalkInstead("its ticket question wasn't answered in time, or its cast was lost");
                    }
                    else
                    {
                        // Nobody is left to stop a late answer's teleport once the trip has failed.
                        Teleporter.CancelHeld();
                        Fail(wait.Status);
                    }
                    return;
                }
                if (loaded && Services.ClientState.TerritoryType == territory && player != null)
                {
                    forceTeleport = false;
                    congestion.Reset();
                    // The choice's teleport within the zone counts as the trip's one: stuck later, the rescue doesn't teleport again.
                    if (inZoneChoice) inZoneTeleports++;
                    inZoneChoice = false;
                    if (teleportClock.Arrived(Seconds) is { } took) Measured?.Invoke(took);
                    if (!Hopping) arrival.Arrived();
                    if (hopTo != 0 && !firmamentHop) HopArrived();
                    Enter(State.WaitingForMap, 90);
                    return;
                }
                // The choice's teleport within the zone, its cast cut short: the trip walks on now, not after the arrival's wait. Only once
                // the clock says no cast runs any more: a casting flag that flickered mid-cast drops the measurement, but the teleport may
                // still come.
                // The game refused to leave the area under heavy server load: asked again a few times, 5 seconds apart, then given up.
                if (congested)
                {
                    teleportClock.CutShort();
                    if (inZoneChoice) { WalkInstead("the server was too busy"); return; }
                    var answer = congestion.Seen(Seconds);
                    if (answer.Action == CongestionAction.GiveUp)
                    {
                        castBrokenOff = true;
                        Fail(L($"The server stayed too busy to leave the area after {CongestionRetry.Tries} tries."));
                        return;
                    }
                    Note($"{what}: the game refused to leave the area (server load); try {answer.Try} of {CongestionRetry.Tries} again in {CongestionRetry.Spacing:0} s");
                    AskAgain();
                    nextTry = DateTime.UtcNow.AddSeconds(CongestionRetry.Spacing);
                    Status = L($"The server is too busy to leave the area. Trying again in {CongestionRetry.Spacing:0} seconds ({answer.Try} of {CongestionRetry.Tries}).");
                    return;
                }
                var castStopped = !loaded && !Hopping && teleportClock.CastStopped(Seconds);
                if (castStopped && inZoneChoice)
                {
                    WalkInstead("its cast was cut short");
                    return;
                }
                if (castStopped || !loaded && !Services.Condition[ConditionFlag.Casting] && DateTime.UtcNow > deadline - TimeSpan.FromSeconds(30 * waitFactor))
                {
                    // Nothing happened (cast interrupted, window closed); try again.
                    teleportClock.CutShort();
                    if (inZoneChoice)
                    {
                        WalkInstead("no loading screen came");
                        return;
                    }
                    // Asked again a bounded number of times: a player who keeps moving to stop the cast stops the trip.
                    if (++noLoadRetries > MostNoLoadRetries)
                    {
                        var noLoad = L($"No loading screen came after {noLoadRetries} tries (the cast was interrupted or the window closed).");
                        Note($"{what}: no loading screen came {noLoadRetries} times; giving up");
                        if (hopTo != 0 && !firmamentHop) HopFailed(noLoad);
                        else if (firmamentHop)
                        {
                            // The Firmament's shard hop is a shortcut: past the tries the rest is walked.
                            firmamentHop = false;
                            hopTo = 0;
                            Enter(State.Walking);
                        }
                        else
                        {
                            castBrokenOff = true;
                            Fail(noLoad);
                        }
                        return;
                    }
                    Note($"{what}: no loading screen came (cast interrupted or window closed); trying again");
                    AskAgain();
                    return;
                }
                if (DateTime.UtcNow > deadline)
                {
                    if (hopTo != 0 && !firmamentHop) HopFailed(L($"Didn't arrive in {Place(territory)}."));
                    else Fail(L($"Didn't arrive in {Place(territory)}."));
                }
                return;

            case State.WaitingForMap:
                var mapProblem = Navigator.ReadinessProblem;
                Status = mapProblem ?? L($"Waiting for {Navigator.MapName} of this area ({Navigator.BuildProgress:P0})");
                if (Navigator.Ready)
                {
                    // The aethernet first where a hop is quicker than the walk. Not while carrying something on foot, or riding a
                    // quest mount: either is lost on the hop.
                    if (!hopped && !OnFoot && !KeepMount && player != null && WeighAethernet(player.Position)) return;
                    if (!hopped && !OnFoot && !KeepMount && player != null && territory == Firmament && FirmamentHop(player.Position) is { } fh)
                    {
                        hopped = true;
                        StartFirmamentHop(fh.From, fh.To);
                        return;
                    }
                    // A teleport within the zone where an aetheryte near the goal saves at least 20 seconds (once a trip).
                    if (player != null && WeighInZoneTeleport(player.Position)) return;
                    if (player != null)
                    {
                        var walk = Vector2.Distance(new Vector2(player.Position.X, player.Position.Z), approx);
                        if (walk > 80) Note($"{what}: walking {walk:0} yalms ({(!border.MayHop ? "direct trip" : hopped ? "after the aethernet" : "no aethernet hop is quicker here")})");
                    }
                    AskRescueTimes();
                    Enter(State.Walking);
                    return;
                }
                if (DateTime.UtcNow > deadline) Fail(mapProblem ?? L($"{Navigator.Name} didn't finish its map of this area."));
                return;

            case State.Walking:
                Walk(player?.Position);
                return;
        }
    }

    /// <summary>
    /// Provenance's own navigation is bringing the character down: its trip is in the air, or has a flight that lands
    /// ahead, or is working out the way on from where it came down (<see cref="Logic.Nav.Move.Trip.Landing"/>). It lands
    /// on ground joined on foot to the goal itself (<see cref="Logic.Nav.Move.TripPlanner"/>), and when it comes down
    /// elsewhere (a roof or a ledge beside the goal) it walks off a small drop or takes off again. Nothing else cuts in
    /// meanwhile: no arriving in the air, no coming down on the floor at the target, no stepping in to talk. Working out
    /// a way from the ground, or walking, isn't landing.
    /// </summary>
    public static bool OwnTripLanding => Navigator.Busy && (Navigator.Landing || Services.Condition[ConditionFlag.InFlight]);

    /// <summary>Keep the navigator's request ID so a transport event on this walk can run until its own deadline.</summary>
    /// <param name="openSpot">The walk heads for the open spot outside a building.</param>
    /// <param name="rideFollows">Travel mounts up straight after this walk (a walk out of a building): no Sprint on it.</param>
    /// <param name="rise">How far above or below the destination the walk counts as there (<see cref="WalkRise"/>); 0: the navigator's usual.</param>
    /// <param name="continuing">The walk's active request when following the same moving target.</param>
    /// <param name="targetMoved">The sighted target itself moved since the walk was sent (a pursuit).</param>
    /// <param name="redirect">The goal changed for another (<see cref="Redirect"/>): the navigation trip under way takes it.</param>
    private bool MoveTo(Vector3 destination, bool fly, bool mayMount = true, float? within = null,
        RouteFloor floor = RouteFloor.Exact, bool followTarget = false, bool variedEnd = false, bool openSpot = false, bool rideFollows = false,
        float rise = 0f, ulong? continuing = null, bool targetMoved = false, bool redirect = false)
    {
        // A varied end keeps inside the caller's own reach (this.range), not the yalm less the walk is asked for.
        var accepted = within is { } range ? Navigator.MoveCloseTo(destination, fly, range, mayMount, floor: floor, variedWithin: variedEnd ? this.range : 0,
                exactLanding: TravelLeg.LandsExactly(exactLanding, openSpot), rideFollows: rideFollows, rise: rise, landOnGoal: landOnGoal && fly && !openSpot,
                landIn: openSpot ? null : landIn,
                continuing: continuing, targetMoved: targetMoved, redirect: redirect, rules: Links, knownHeight: approxHeight.Value != null, misses: misses)
            : Navigator.MoveTo(destination, fly, mayMount, floor: floor, rules: Links, misses: misses);
        var planning = accepted && Navigator.Pathfinding;
        walkLeg.Issued(accepted ? Navigator.ActiveRequest : null, followTarget ? destination : null, floor, planning);
        if (planning) Status = Navigator.RouteMapStatus ?? L($"Working out the way to {what}");
        return accepted;
    }

    private void Walk(Vector3? position)
    {
        if (position is not { } me) return;
        // Outside input was on our request. Stop before any arrival check or moving-target replan,
        // which would otherwise start a fresh request while the other controller is still active.
        if (Navigator.Failure is { } interrupted && walkLeg.Owns(interrupted.SteeringRequest))
        {
            FailSteeringConflict(interrupted.Text);
            return;
        }
        // A new goal not yet handed over, and the navigation trip can no longer take it while moving (it ended, or is landing or taking a
        // link now): the walk goes on as for any new goal, its failures handled as usual.
        if (redirectPending && !Navigator.CanRedirect(walkLeg.Request))
        {
            redirectPending = false;
            Note($"{what}: the navigation can't take the new goal while moving any more; asking for it as usual");
        }
        if (otherLaunch is { } launch)
        {
            if (TravelLeg.WaitForLaunchWalk(Navigator.Busy, launch.Started, DateTime.UtcNow)) return;
            otherLaunch = null;
            var failure = Navigator.Failure;
            var reached = !Navigator.Busy && failure == null && Vector3.Distance(me, launch.Spot) <= 2f;
            Navigator.Stop();
            walkingTo = null;
            if (failure is { ByPlayer: true })
            {
                StoppedByPlayer = true;
                Fail(L($"Stopped by you: {failure.Text}"));
                return;
            }
            if (!reached)
            {
                FailToReach(failure?.Text ?? lastNavFailure!.Text);
                return;
            }
        }
        var transport = TransportEvent;
        if (transport == LinkEventState.LeftForPlayer)
        {
            // Every other trip over a transport would stand there for the same window, as long as the ticket question is open.
            heldByTicket = Teleporter.Asking;
            Fail(heldByTicket ? L("The game still has a pending teleport request. Check the game window before trying again.")
                : L("the transport left a window open for you to answer."));
            return;
        }
        // A link bounds its own waits, including a refused talk tried again.
        if (transport == LinkEventState.Taking)
        {
            choiceMayLand = false; // A loading screen from here on is the link's.
            walkLeg.ResetIdle();
            return;
        }
        // Flown across a zone line: the goal's place means nothing on this zone's map. Back once by teleport, else that's the answer.
        if (Services.ClientState.TerritoryType != territory && Navigator.Failure?.ByPlayer != true)
        {
            if (TakenElsewhere(territory, me)) return;
            Note($"{what}: the way led out of zone {territory} into zone {Services.ClientState.TerritoryType}");
            if (LeftZone.After(Borders.Table, territory, Services.ClientState.TerritoryType, me, CanRecoverByTeleport, HomeOrDuty) == LeftZoneStep.TeleportBack) { TeleportInZone(); return; }
            Navigator.Stop();
            FailToReach(L("The way there led out of the zone."));
            return;
        }
        if (nextCrystal != null) { TickNextCrystal(); return; }
        var seen = exact?.Invoke();
        if (seen is { } own) approxHeight.Seen(own.Y);
        var active = Navigator.ActiveRequest;
        // Check the first movement before deciding whether the old link or landing owns this frame.
        var moved = !walkingOut && seen is { } sight && walkingTo is { } sent && !walkLeg.FollowsMarker(active)
            && walkLeg.GoalMoved(sent, sight, RouteFloor.Exact, 3);
        if (Navigator.AtLinkFor(walkLeg.Request, moved))
        {
            walkLeg.ResetIdle();
            return;
        }
        var guess = walkLeg.MarkerHint(active, new Vector3(approx.X, approxHeight.Value ?? me.Y, approx.Y));
        if (AwaitRouteMap(me, seen ?? guess, seen.HasValue ? RouteFloor.Exact : RouteFloor.Nearby, active)) return;
        // A planner can repeat its search after a layout change. Pin only the floor of the accepted route.
        var ground = walkLeg.GroundFor(active, !Navigator.Pathfinding ? Navigator.ResolvedFloor : null);
        if (ground.HasValue && walkingTo.HasValue) walkingTo = ground;
        var marker = seen == null ? MarkerForArrival(me, guess, active, ground) : null;
        var target = seen ?? marker ?? guess;
        Status = L($"Walking to {what}");

        // Coming down onto a floor point (an open spot near a target under a roof, the floor at a raised target): that first.
        if (descent != Descent.None && TickDescent(me)) return;
        // A roof over the target, once its real position is in view (once per trip).
        if (seen is { } real) LookForRoof(real);

        var flat = Vector2.Distance(new Vector2(me.X, me.Z), new Vector2(target.X, target.Z));
        // Height matters once the real target (an NPC, a crystal) is in sight: above it on a roof or a mount is too far to talk.
        var rise = seen is { } at && !KeepMount ? Math.Abs(me.Y - at.Y) : 0f;
        // On the ground, a big target (an aetheryte on its plinth, range 6) is reached from lower down than an NPC.
        var maxRise = Services.Condition[ConditionFlag.InFlight] ? MaxRise : Math.Max(MaxRise, range - 1f);
        var arrivalRise = TravelLeg.ArrivalRise(KeepMount, seen.HasValue, maxRise, range);
        // Provenance's own navigation lands its flight itself: nothing below cuts in while it does (see OwnTripLanding).
        var transferring = walkLeg.Owns(active) && Navigator.HoldForTransfer(moved);
        var ownLanding = OwnTripLanding || transferring;
        // Down anywhere in the area the trip flies into: there, before the distance to the target is asked (it would walk on to it).
        if (landIn is { } area && TravelLeg.ArrivesIn(area, me, Services.Condition[ConditionFlag.InFlight], ownLanding))
        {
            Navigator.Stop();
            Note($"{what}: down inside the area at {Where(me)}, {flat:0.0} yalms from the target");
            Current = State.Arrived;
            Status = L($"Arrived at {what}");
            return;
        }
        // A trip that lands on the target itself or in an area (a plank, an awning) ended still in the air: none of the landings below
        // (getting off here, coming down on a floor nearby) would put the character on it, only on the ground beside it.
        if ((landOnGoal || landIn != null) && walkingTo != null && !Navigator.Busy && Services.Condition[ConditionFlag.InFlight])
        {
            // The player took over on the way: their stop, not a landing that failed (the caller would try another way there).
            if (Navigator.Failure is { ByPlayer: true } mine)
            {
                StoppedByPlayer = true;
                Fail(L($"Stopped by you: {mine.Text}"));
                return;
            }
            FailToReach(Navigator.Failure?.Text ?? L($"Couldn't land on the spot for {what}."));
            return;
        }
        // Provenance's own trip to a varied spot inside the range walks on to it; then the game is asked whether it can interact.
        if ((seen.HasValue || marker.HasValue) && TravelLeg.Arrives(me, target, range, arrivalRise, Navigator.ToEndSpot) && !ownLanding
            && TravelLeg.MayArrive(downFirst, Services.Condition[ConditionFlag.InFlight], hasAWay: walkingTo != null && Navigator.Failure == null))
        {
            if (ArriveHere(me, target, seen, flat, $"arrived, {flat:0.0} yalms from the target")) return;
            // Walking on: within the trip's reach, not yet the game's (an NPC behind a counter).
        }
        // Leave stairs and ramps to the ground route. Only recover a flight that ended in the air near the target.
        if (TravelLeg.NeedsDescent(Services.Condition[ConditionFlag.InFlight], Services.Condition[ConditionFlag.Diving],
            ownLanding, ApproachingCover, flat, range, rise, maxRise))
        {
            if (landingSince == default)
            {
                landingSince = DateTime.UtcNow;
                Note($"{what}: right above or below the target ({rise:0} yalms); getting down to it");
                Navigator.Stop();
                // In the air beside it, not right above: come down on the floor at it instead of getting off up here.
                if (RoofAware && InAirBeside(me, target) && !indoorsOff && FloorAt(target) is { } floor)
                {
                    StartDescent(floor, $"in the air {flat:0.0} yalms beside the target, not right above it; coming down on the floor at it, {Where(floor)}, then walking");
                    return;
                }
                MoveTo(target, true, MayMount);
                walkingTo = target;
                return;
            }
            // Flying and still above it after a while: land (dismounting brings the mount straight down), then walk the
            // rest. Only right above the target: beside it, getting off would drop the character beside it (off a
            // platform, into the water below); there the floor at it is come down on instead.
            if (DateTime.UtcNow - landingSince > TimeSpan.FromSeconds(6) && Services.Condition[ConditionFlag.Mounted] && !dismountTried)
            {
                if (!RoofAware || !InAirBeside(me, target))
                {
                    dismountTried = true;
                    Note($"{what}: still {rise:0} yalms above or below; dismounting");
                    Navigator.Stop();
                    var am = ActionManager.Instance();
                    if (am != null && am->UseAction(ActionType.GeneralAction, Dismount)) DismountsPressed++;
                    return;
                }
                if (!indoorsOff && FloorAt(target) is { } floor)
                {
                    StartDescent(floor, $"still {rise:0} yalms up, {flat:0.0} yalms beside the target; coming down on the floor at it, {Where(floor)}, then walking");
                    return;
                }
                if (!dropRefusedNoted)
                {
                    dropRefusedNoted = true;
                    Note($"{what}: still {rise:0} yalms up, {flat:0.0} yalms beside the target and no floor found at it; not getting off in the air here (it would drop beside it)");
                }
            }
            if (!Navigator.Busy && DateTime.UtcNow - landingSince > TimeSpan.FromSeconds(2))
            {
                MoveTo(target, true, MayMount);
                walkingTo = target;
            }
            if (DateTime.UtcNow - landingSince > TimeSpan.FromSeconds(30)) { Navigator.Stop(); FailToReach(L($"Couldn't get down (or up) to {what}.")); }
            return;
        }
        landingSince = default;
        if (DateTime.UtcNow > walkDeadline) { Navigator.Stop(); Fail(L($"Took too long to reach {what}.")); return; }

        // Backing off or side-stepping to get unstuck: let it play out, then path again.
        if (unstuckUntil != default)
        {
            if (DateTime.UtcNow < unstuckUntil && Navigator.Busy) return;
            unstuckUntil = default;
            Navigator.Stop();
            walkingTo = null;
        }

        // Real headway since the last time stuck: an occasional stall on a long trip doesn't count towards giving up.
        if (stuckCount > 0 && unstuckUntil == default && Vector3.Distance(me, stuckAt) > HeadwayAfterStuck)
        {
            Note($"{what}: {Vector3.Distance(me, stuckAt):0} yalms on since getting stuck; the count starts over");
            stuckCount = ladderSkip = 0;
        }

        // Indoors and under roofs: out of a building on foot first; walk in when close to the target.
        // A new roof can change the approach, but a dismount must wait for the landing.
        if (!transferring && Indoors(me, target)) return;

        // Let the planner choose when to mount. If flight is unconfirmed, check again mounted before
        // asking for a long route. Story zones can allow flight without an aether current set.
        if (mountUntil != default)
        {
            if (!Services.Condition[ConditionFlag.Mounted] && DateTime.UtcNow < mountUntil) return;
            mountUntil = default;
        }
        else if (MayMount && !StayDown && !KeepMount && !Navigator.Busy && walkingTo == null && !Services.Condition[ConditionFlag.Mounted]
            && !Services.Condition[ConditionFlag.Diving] && Vector3.Distance(me, target) > RideFrom
            && Nav.OwnNavigator.MayRideIn(territory) && !MayFlyHere()
            && TryMount())
        {
            mountUntil = DateTime.UtcNow.AddSeconds(4);
            Status = L("Mounting up");
            Note($"{what}: mounting up, {Vector3.Distance(me, target):0} yalms to go");
            return;
        }

        // Plan to the goal itself so the flight and final walk use the same connected ground.
        // Walking out of a building: the first open point on our walk, or a nearby opening.
        var outSpot = walkingOut ? walkOutTo : null;
        // A ready floor can settle arrival before a trip starts. A route still starts from the original marker.
        var follow = !walkingOut;
        var routeFloor = TravelLeg.FloorFor(seen.HasValue, outSpot.HasValue);
        var dest = outSpot ?? (routeFloor == RouteFloor.Nearby && ground == null ? guess : target);
        var foundTarget = follow && seen.HasValue && walkLeg.FollowsMarker(active);
        var retarget = walkingTo is { } w && (redirectPending || foundTarget || walkLeg.GoalMoved(w, dest, routeFloor, 3));
        // Only the sighted target itself moving makes a pursuit: not a marker's target found, not a new goal, not a walk-out spot.
        var targetMoved = retarget && !redirectPending && !foundTarget && !walkingOut && seen.HasValue;
        if (!Navigator.Busy || retarget)
        {
            if (!hoverChecked && !retarget && walkingTo != null && !walkingOut && seen.HasValue
                && Navigator.Failure == null && ApproachingCover && Services.Condition[ConditionFlag.InFlight]
                && flat <= StuckLandWithin && LandWhereStuck(me, target)) return;
            // Once the approach ends, ask the game once before abandoning an NPC on a dais.
            if (!checkedBelow && !retarget && walkingTo != null && !walkingOut && seen.HasValue && !KeepMount
                && !Services.Condition[ConditionFlag.Mounted] && !Services.Condition[ConditionFlag.Diving]
                && !Services.Condition[ConditionFlag.InFlight] && !Services.Condition[ConditionFlag.Swimming]
                && TravelLeg.CheckFromBelow(me, target, maxRise, Navigator.Failure))
            {
                checkedBelow = true;
                if (Interact.At(target) is { ObjectKind: ObjectKind.EventNpc or ObjectKind.EventObj or ObjectKind.Aetheryte } raised
                    && Interact.InReach(raised) == true)
                {
                    Navigator.Stop();
                    Note($"{what}: the game allows interaction from below");
                    Current = State.Arrived;
                    Status = L($"Arrived at {what}");
                    return;
                }
            }
            // A passing reason gets a bounded retry. A blocked start or movement stall can benefit from
            // stepping aside. Other terminal failures stop here, including a knock-out or an input fault.
            if (walkingTo != null && !retarget && Navigator.Failure is { } ended && !ReferenceEquals(ended, lastNavFailure))
            {
                lastNavFailure = ended;
                if (outSpot == null && TravelLeg.AskWider(ended, WalkWithin, talkTarget: !BareSpot && seen is { } stand
                    && Interact.At(stand) is { ObjectKind: ObjectKind.EventNpc or ObjectKind.EventObj }))
                {
                    walkWider = true;
                    walkingTo = null;
                    Note($"{what}: {Navigator.Name}: {ended.Text} Asking once more for ground within {TravelLeg.TalkReach:0.#} yalms of it");
                    return;
                }
                // Unsticking has begun while the trip is stuck at least once and hasn't made real headway since (the count starts over
                // after HeadwayAfterStuck yalms, above); until then a map answer goes on with the unsticking.
                var bareSpotOnFoot = BareSpot && !MayFlyTrip;
                var rescue = MapAnswerRescue;
                var held = rescue != null && Teleporter.Refuses(rescue);
                switch (NavEndRule.After(ended, GiveUpOnMapAnswer, rescue != null && !held, stuckCount > 0, triedLaunch, bareSpotOnFoot,
                    heightInDoubt: outSpot == null && approxHeight.InDoubt, teleportHeld: held, onlyByLink: LeaveByLink))
                {
                    case NavEndStep.OtherLaunch:
                        triedLaunch = true;
                        if (!FailFast && !KeepMount && !NoFly && MayMount && Services.Condition[ConditionFlag.Mounted]
                            && !Services.Condition[ConditionFlag.InFlight] && !Services.Condition[ConditionFlag.Diving]
                            && Navigator.OpenGroundNear(me) is { } alternate
                            && MoveTo(alternate, false, mayMount: false, within: 1f))
                        {
                            otherLaunch = (alternate, DateTime.UtcNow);
                            Note($"{what}: take-off refused, walking to open ground at {Where(alternate)} once");
                            return;
                        }
                        goto case NavEndStep.GiveUp;
                    case NavEndStep.StoppedByPlayer:
                        StoppedByPlayer = true;
                        Fail(L($"Stopped by you: {ended.Text}"));
                        return;
                    case NavEndStep.Unstick:
                        Note($"{what}: {Navigator.Name}: {ended.Text}");
                        GotStuck(me, target);
                        if (Current == State.Failed) RouteRefusal = walkLeg.DestinationRefusal(ended, exactLanding);
                        return;
                    // The trip already stepped aside and worked out a new way, or stopped at an edge: the unsticking ladder starts at its second step. Only the
                    // ladder's step moves on; the stuck count doesn't (a fail-fast trip still gets its one more path, the plain ladder its
                    // path again before the teleport).
                    case NavEndStep.UnstickPastNewWay:
                        Note($"{what}: {Navigator.Name}: {ended.Text} ({(ended.AtAnEdge ? "the same way again would lead back to that edge" : "it stepped aside and found a new way already")}; unsticking from the next step)");
                        ladderSkip = 1;
                        GotStuck(me, target);
                        return;
                    // The map's answer: jumping and side-stepping a few yalms would get the same one.
                    case NavEndStep.TeleportAndAskAgain:
                        Note($"{what}: {Navigator.Name}: {ended.Text} (the map's answer from here; starting over from the zone's aetheryte instead of unsticking)");
                        TeleportInZone(rescue);
                        return;
                    case NavEndStep.AskWithoutHeight:
                        Note($"{what}: {Navigator.Name}: {ended.Text} Asking once more without the vendor table's height ({approxHeight.Value:0})");
                        approxHeight.LeaveOut();
                        // Another goal: what the walk found out about the last one goes; its five minutes go on.
                        walkingTo = null;
                        walkLeg.ResetIdle();
                        ResetIndoors(trip: false);
                        return;
                    case NavEndStep.LandNearby:
                        if (Services.Condition[ConditionFlag.InFlight] && LandWhereStuck(me, target)) return;
                        goto case NavEndStep.GiveUp;
                    case NavEndStep.GiveUp:
                        if (NavEndRule.WouldStartOver(ended, bareSpotOnFoot, LeaveByLink) && AskNextCrystal(ended, target)) return;
                        Note($"{what}: {Navigator.Name}: {ended.Text} (giving up without unsticking)");
                        RouteRefusal = walkLeg.DestinationRefusal(ended, exactLanding);
                        FailToReach(ended.Text + (NavEndRule.WouldStartOver(ended, bareSpotOnFoot, LeaveByLink) ? RescueTooDear() : ""));
                        return;
                    case NavEndStep.GiveUpForNow:
                        Note($"{what}: {Navigator.Name}: {ended.Text} (giving up for now: the game's ticket question holds back the start from the zone's aetheryte)");
                        RouteRefusal = walkLeg.DestinationRefusal(ended, exactLanding);
                        FailToReach(ended.Text, rescueHeld: true);
                        return;
                }
                Note($"{what}: {ended.Text} Asking again.");
            }
            // Provenance's own navigation walked as close as its map gets to the target itself, which is out of reach
            // (an NPC behind a counter): asked again, the way would be the same. With the NPC or object in view, the game
            // decides: there when it lets the character interact from here, otherwise that is the answer, with the
            // reason. A bare spot (nothing standing there) goes on as before: asked again, then the usual recoveries.
            // The same where the wider walk (AskWider) ended: it stands on the ground round a target that has none itself.
            if (walkingTo is { } was && !retarget && outSpot == null && seen is { } spot
                && (Navigator.Short is { } near && Vector3.Distance(near.Goal, was) <= 1f && Vector3.Distance(near.End, me) <= 1.5f
                    || walkWider && Navigator.Failure == null && flat <= TravelLeg.TalkReach + StandstillWalks.StopMargin)
                && Interact.At(spot) is { } there)
            {
                Navigator.Stop();
                // The game's check not there (a patch moved it): unknown, so the talk itself is tried from here.
                var inReach = Interact.InReach(there);
                if (inReach is not false)
                {
                    Note($"{what}: arrived as close as {Navigator.MapName} gets, {flat:0.0} yalms from the target{(Navigator.Short is { } by ? $" ({by.By:0.0} yalms past the map's ground)" : "")}; "
                         + (inReach == true ? "the game lets the character interact from here" : "the game's reach check isn't there, trying from here"));
                    Current = State.Arrived;
                    Status = L($"Arrived at {what}");
                    return;
                }
                Note($"{what}: as close as {Navigator.MapName} gets is {flat:0.0} yalms from the target, at {Where(me)}; the game doesn't let the character interact from here");
                FailToReach(L($"Can't get closer to {what} than {flat:0.0} yalms: {Navigator.MapName} has no ground nearer to it, and the game doesn't let the character talk to it from there."));
                return;
            }
            // Paths issued again and again without the character getting anywhere (each way ends where it stands, or is
            // refused for a passing reason): bound the retries even if every individual trip is short.
            // While the navigator has no path to give yet, it gets as long as a path being worked out does.
            if (!Navigator.Pathfinding && walkLeg.Stalled(me, DateTime.UtcNow, noPath ? PathfindPatience : StuckAfter + IdleGrace, out var idle))
            {
                Note(noPath
                    ? $"{what}: {Navigator.Name} found no path for {idle.TotalSeconds:0} seconds"
                    : $"{what}: paths issued for {idle.TotalSeconds:0} seconds without getting anywhere");
                if (Navigator.Failure is { Retryable: true } waiting) FailToReach(waiting.Text, passing: true);
                else GotStuck(me, target);
                return;
            }
            // The same walk again from where the last one started, after Provenance's own navigation said it arrived while
            // Travel's rule says not yet (its way ends at the nearest ground, a step outside the range): after a couple of
            // them, there when the character stands within the range and the navigator's stopping margin (the game decides about
            // the interaction), otherwise stuck. Never asked for on end (0.36.1 report: 16 s of 0-yalm walks at Foundation's aetheryte).
            if (!retarget && walkingTo != null && outSpot == null)
            {
                switch (standstill.Next(me, dest, target, range, arrivalRise))
                {
                    // Through the same checks as any arrival: in the air it lands first, and the game's reach check has its say.
                    case StandstillStep.Arrive when ArriveHere(me, target, seen, flat,
                        $"arrived as near as {Navigator.MapName} gets, {flat:0.0} yalms from the target (the walk asked for again ends where it starts); trying it from here"):
                        return;
                    case StandstillStep.Stuck:
                        standstill.Reset();
                        Note($"{what}: the walk asked for again ends where it starts, {flat:0.0} yalms from the target, out of reach");
                        if (BareSpot) FailToReach(L($"Can't get closer to {what} than {Vector3.Distance(me, target):0.0} yalms: there is no ground to stand on nearer to it."));
                        else GotStuck(me, target);
                        return;
                }
            }
            // Never the same walk more than a few times a second, whatever the navigator says.
            if (!retarget && lastIssuedTo is { } before && Vector3.Distance(before, dest) <= 1f && DateTime.UtcNow - lastIssue < TravelLeg.ReissueEvery) return;
            // How the walk before this one ended, read before a new one starts (which forgets it).
            var endedArrived = Navigator.Failure == null;
            // Let the driver replace our own route without losing the pursuit's shortcut block.
            if (retarget && !walkLeg.Owns(active)) Navigator.Stop();
            flying = MayFlyTrip;
            var redirect = walkLeg.Owns(active) && (redirectPending || retarget && follow && seen.HasValue && Logic.Run.TripRedirect.AnotherGoal(walkingTo!.Value, dest));
            redirectPending = false;
            if (MoveTo(dest, flying, MayMount, outSpot != null ? 1f : WalkWithin,
                floor: routeFloor, followTarget: follow,
                variedEnd: variedEnd && outSpot == null, openSpot: outSpot != null,
                rise: outSpot == null ? WalkRise : 0f, continuing: retarget ? walkLeg.Request : null, targetMoved: targetMoved,
                rideFollows: walkingOut && !OnFoot && !onFootRest && Vector3.Distance(me, target) > RideFrom, redirect: redirect))
            {
                walkingTo = dest;
                lastIssue = DateTime.UtcNow;
                lastIssuedTo = dest;
                standstill.Issued(me, dest, endedArrived);
                pathFailNoted = false;
                noPath = false;
                // A line per new target, not per re-issue.
                if (lastPath is not { } lp || Vector3.Distance(lp, dest) > 3)
                    Note($"{what}: {(flying ? "flying" : StayOnFoot ? "walking on foot" : "walking")} to {(outSpot != null ? "an open spot outside the building, " : "")}{Where(dest)}, {Vector3.Distance(me, dest):0} yalms from {Where(me)}"
                         + (!flying && Services.Condition[ConditionFlag.Mounted] ? $" (mounted, flight: {FlightStatus()})" : ""));
                lastPath = dest;
            }
            else
            {
                // Refused outright (not a passing state such as a cast): that is the answer.
                if (Navigator.Failure is { Retryable: false } refused)
                {
                    FailToReach(L($"Can't get to {what}: {refused.Text}"));
                    return;
                }
                noPath = true;
                if (!pathFailNoted)
                {
                    pathFailNoted = true;
                    Note($"{what}: {Navigator.Name} found no path to {Where(dest)} from {Where(me)} yet");
                }
            }
            return;
        }
        if (flying) Status = L($"Flying to {what}");

        // The trip owns its progress checks and deliberate waits at a gate, on a mount cast or while landing.
        if (Navigator.Pathfinding && walkLeg.Owns(active)) Status = Navigator.RouteMapStatus ?? L($"Working out the way to {what}");
    }

    /// <summary>Whether this trip may fly: the walk and the floor its marker is looked for on agree.</summary>
    private bool MayFlyTrip => MayMount && (Services.Condition[ConditionFlag.InFlight] || !StayDown && MayFlyHere());

    private Vector3? MarkerForArrival(Vector3 me, Vector3 guess, ulong? active, Vector3? ground)
    {
        if (ground.HasValue) return ground;
        // The wider floor search reaches at most forty yalms to either side of the marker.
        var nearby = Math.Abs(me.X - guess.X) <= range + 40 && Math.Abs(me.Z - guess.Z) <= range + 40;
        var covered = nearby && !Navigator.Busy ? Navigator.CoveredFloor(guess, approxHeight.Value != null, MayFlyTrip, Links) : null;
        return walkLeg.MarkerArrival(active, Navigator.Pathfinding, !Navigator.Busy && Navigator.Failure == null, guess, covered);
    }

    /// <summary>A pending route can follow its target without cancelling its map deadline. Each expiry belongs to one request.</summary>
    private bool AwaitRouteMap(Vector3 me, Vector3 goal, RouteFloor floor, ulong? active)
    {
        var planning = Navigator.Pathfinding;
        var failure = Navigator.Failure;
        var waiting = Navigator.WaitingForRouteMap;
        var now = DateTime.UtcNow;
        var step = walkLeg.MapStep(active, waiting, planning, failure?.MapRequest, goal, floor, now - lastIssue);
        walkLeg.ObserveRoute(active, waiting, planning, me, now);
        if (step == TravelMapStep.Continue) return false;

        if (step is TravelMapStep.Retry or TravelMapStep.Fail)
        {
            lastNavFailure = failure;
            if (step == TravelMapStep.Fail) Fail(L($"Couldn't get to {what}: {failure!.Text}"));
            else
            {
                walkingTo = null;
                lastIssuedTo = null;
                Status = failure!.Text;
                Note($"{what}: {failure.Text} Asking again.");
            }
            return true;
        }
        if (DateTime.UtcNow > walkDeadline) { Navigator.Stop(); Fail(L($"Took too long to reach {what}.")); return true; }
        if (step == TravelMapStep.UpdateGoal && MoveTo(goal, flying, MayMount, WalkWithin, floor: floor,
            followTarget: true, variedEnd: variedEnd, rise: WalkRise, continuing: walkLeg.Request))
        {
            walkingTo = lastIssuedTo = goal;
            lastIssue = DateTime.UtcNow;
        }
        Status = Navigator.RouteMapStatus ?? L($"Working out the way to {what}");
        return true;
    }

    /// <summary>
    /// Within the trip's reach of an NPC or object in view (one talked to or used: not a gathering point, not an enemy):
    /// stop only once the game's own check says the character can interact from here, or the way brings it no nearer (an
    /// NPC behind a counter is within 3.5 yalms well before the way's end). Without the check, the trip's reach decides.
    /// </summary>
    /// <summary>
    /// The character stands where the trip counts as there: in the air with no floor right below it lands first, in the air beside an
    /// NPC it lands, and the game's own reach check decides between arriving and closing in as near as the ground reaches. True when
    /// that settled this tick (arrived, landing, closing in); false: walk on. <paramref name="arrived"/> is the debug line on arrival.
    /// </summary>
    private bool ArriveHere(Vector3 me, Vector3 target, Vector3? seen, float flat, string arrived)
    {
        // NAV-LEGACY W20/W9: air-arrival landing fallbacks (vnavmesh arrived hovering). See .scratch/nav-cut/leftovers.md.
        // In the air beside it with no floor right below at its height: getting off here would drop the character beside it.
        if (LandFirst(me, target, seen)) return true;
        // Still in the air beside an NPC: the game won't talk from up there ("Target is too far below you"); land first.
        if (seen != null && !KeepMount && LandOnArrival(me, target, flat)) return true;
        switch (ReachFromHere(seen, flat))
        {
            case Logic.Run.ReachStep.Stop:
                Navigator.Stop();
                Note($"{what}: {arrived}");
                Current = State.Arrived;
                Status = L($"Arrived at {what}");
                return true;
            case Logic.Run.ReachStep.CloseIn:
                // The walk ended within the trip's reach but out of the game's: as near as the ground reaches, once.
                closedIn = true;
                MoveTo(target, false, mayMount: false, within: CloseInWithin);
                walkingTo = target;
                lastIssue = DateTime.UtcNow;
                lastIssuedTo = target;
                Note($"{what}: the walk ended {flat:0.0} yalms from the target, where the game doesn't let the character interact; walking as near as {Navigator.MapName} reaches");
                return true;
        }
        return false;
    }

    private Logic.Run.ReachStep ReachFromHere(Vector3? seen, float flat)
    {
        if (walkingOut || seen is not { } spot
            || Interact.At(spot) is not { ObjectKind: ObjectKind.EventNpc or ObjectKind.EventObj or ObjectKind.Aetheryte } there)
            return Logic.Run.ReachStep.Stop;
        // The game's check, asked at most a few times a second (it reads the character and the object afresh).
        if (DateTime.UtcNow - reachAskedAt >= ReachAskEvery)
        {
            reachAskedAt = DateTime.UtcNow;
            reachSaid = Interact.InReach(there);
        }
        var step = Logic.Run.TalkArrival.Next(reachSaid, walkingTo != null, Navigator.Busy, closedIn);
        if (step == Logic.Run.ReachStep.WalkOn && !reachHeldNoted)
        {
            reachHeldNoted = true;
            Note($"{what}: {flat:0.0} yalms from the target, but the game doesn't let the character interact from here yet; walking on");
        }
        else if (step == Logic.Run.ReachStep.Stop && reachSaid == false)
            Note($"{what}: as near as {Navigator.MapName} reaches, and the game still says the character can't interact from here; trying all the same");
        return step;
    }

    /// <summary>The trip within its reach but out of the game's was walked on as near as the ground reaches (once a trip).</summary>
    private bool closedIn;
    private bool reachHeldNoted;
    private DateTime reachAskedAt;
    private bool? reachSaid;
    private static readonly TimeSpan ReachAskEvery = TimeSpan.FromSeconds(0.25);
    private const float CloseInWithin = 1f;

    /// <summary>No headway on the way: path again, unstick, teleport to the zone's aetheryte, or give up, by how often it happened.</summary>
    private void GotStuck(Vector3 me, Vector3 target)
    {
        walkLeg.ResetIdle();
        stuckAt = me;
        stuckCount++;
        Navigator.Stop();
        walkingTo = null;
        Services.Log.Information("Travel: stuck on the way to {What} ({Count})", what, stuckCount);
        Note($"{what}: stuck ({stuckCount}) at {Where(me)}, {Vector3.Distance(me, target):0} yalms to go");
        // A trip that's to fail fast (to an enemy): one more path, then it's over. No teleport, no long unsticking.
        if (FailFast && stuckCount >= 2)
        {
            FailToReach(L($"Got stuck on the way to {what}{Reason()}."));
            return;
        }
        // NAV-LEGACY W20: land where stuck beside a covered target (vnavmesh rubbed along walls). See .scratch/nav-cut/leftovers.md.
        // Stuck in the air near a target under a roof (rubbing along its wall): come down right here and walk in.
        if (LandWhereStuck(me, target)) return;
        if (!FailFast && AdvancedUnstuck && Unstuck(me, target)) return;
        if (stuckCount == 2 && CanRecoverByTeleport)
        {
            // Second time: start over from the zone's aetheryte.
            TeleportInZone();
            return;
        }
        if (stuckCount >= 3) FailToReach(L($"Got stuck on the way to {what}. {Navigator.Name} can't find a way there from here{Reason()}; move a bit and start again.") + RescueTooDear(), rescueHeld: RescueHeld);
    }

    // NAV-LEGACY W9: Dismount presses on an air arrival (vnavmesh arrived hovering); own Trip.Land does this. See .scratch/nav-cut/leftovers.md.
    /// <summary>
    /// Arrived in the air beside the target: Dismount lands (the first press brings the mount down, it doesn't get off),
    /// pressed again every 1.5 seconds, for at most <see cref="AirArrivalPatience"/>. True while it takes the tick.
    /// </summary>
    private bool LandOnArrival(Vector3 me, Vector3 target, float flat)
    {
        if (!Services.Condition[ConditionFlag.InFlight] || Services.Condition[ConditionFlag.Diving]) return false;
        var now = DateTime.UtcNow;
        if (airArrivalSince == default)
        {
            airArrivalSince = now;
            airArrivalPresses = 0;
            Navigator.Stop();
            Note($"{what}: {flat:0.0} yalms from the target but still in the air; landing first");
        }
        // The game doesn't land everywhere (over a chair, a table, a step): after two presses, come down on the walkable
        // floor near the target instead, and get off there.
        if (airArrivalPresses >= 2 && !airArrivalMoved && LandingNear(me, target) is { } floor)
        {
            airArrivalMoved = true;
            StartDescent(floor, $"Dismount didn't land {flat:0.0} yalms from the target; coming down on the floor nearby at {Where(floor)} instead");
            return true;
        }
        if (now - airArrivalSince > AirArrivalPatience)
        {
            if (airArrivalPress != DateTime.MaxValue) Note($"{what}: still in the air after {AirArrivalPatience.TotalSeconds:0} seconds; going on");
            airArrivalPress = DateTime.MaxValue;
            return false;
        }
        if (airArrivalPress == default || now - airArrivalPress > TimeSpan.FromSeconds(1.5))
        {
            airArrivalPress = now;
            airArrivalPresses++;
            GetOff();
        }
        Status = L($"Landing near {what}");
        return true;
    }

    /// <summary>
    /// Escalating steps before the teleport: 1 path again, 2 jump (not at an edge) and back off a few yalms, 3 side-step
    /// to a random walkable spot nearby. Later steps fall through to the teleport and then giving up.
    /// </summary>
    private bool Unstuck(Vector3 me, Vector3 target)
    {
        var step = stuckCount + ladderSkip;
        switch (step)
        {
            case 1:
                Status = L("Stuck; finding another way");
                Note($"{what}: unstuck, finding another way");
                return true; // the next tick paths again
            case 2:
            {
                // Not at an edge: a jump there could carry it over.
                var jump = lastNavFailure is not { AtAnEdge: true };
                Status = jump ? L("Stuck; jumping and backing off") : L("Stuck; backing off");
                Note($"{what}: unstuck, {(jump ? "jumping and " : "")}backing off");
                var am = ActionManager.Instance();
                if (jump && am != null && !Services.Condition[ConditionFlag.Mounted]) am->UseAction(ActionType.GeneralAction, Jump);
                var away = Vector3.Normalize(new Vector3(me.X - target.X, 0, me.Z - target.Z));
                if (float.IsNaN(away.X)) away = Vector3.UnitX;
                var back = Navigator.NearestPoint(me + away * 6f, 4, 10) ?? me + away * 6f;
                MoveTo(back, flying, mayMount: false);
                unstuckUntil = DateTime.UtcNow.AddSeconds(3);
                return true;
            }
            case 3:
            {
                Status = L("Stuck; side-stepping");
                Note($"{what}: unstuck, side-stepping");
                var angle = Rng.NextDouble() * Math.PI * 2;
                var side = me + new Vector3((float)Math.Cos(angle), 0, (float)Math.Sin(angle)) * 12f;
                if (Navigator.NearestPoint(side, 6, 10) is { } spot) MoveTo(spot, flying, mayMount: false);
                unstuckUntil = DateTime.UtcNow.AddSeconds(4);
                return true;
            }
            default:
                // 4: teleport to the zone's aetheryte (when there is one), 5 and later: give up.
                if (step == 4 && CanRecoverByTeleport)
                {
                    TeleportInZone();
                    return true;
                }
                if (step >= 4)
                {
                    FailToReach(inZoneTeleports > 0 ? L($"Got stuck on the way to {what}, even after backing off, side-stepping and teleporting{Reason()}. Move a bit and start again.") : L($"Got stuck on the way to {what}, even after backing off and side-stepping{Reason()}. Move a bit and start again.") + RescueTooDear(), rescueHeld: RescueHeld);
                    return true;
                }
                return false;
        }
    }

    /// <summary>
    /// Teleports to the zone's aetheryte nearest the target, also when the character is in that zone already (the
    /// Teleporting step would otherwise take that as arrived). Bounded as any teleport: refused past its time, the trip fails.
    /// </summary>
    /// <param name="to">Where to, when it is settled already.</param>
    private void TeleportInZone(Teleporter.Destination? to = null)
    {
        Navigator.Stop();
        walkingTo = null;
        forceTeleport = Services.ClientState.TerritoryType == territory;
        inZoneTeleports++;
        approxHeight.StartAfresh();
        // The rescue takes the aetheryte nearest the goal (not the choice's), settled here: the one the map answer was weighed with.
        teleportTo = forceTeleport ? to ?? Rescue() : null;
        inZoneChoice = false;
        Enter(State.Teleporting, 20);
    }

    /// <summary>A stopped trip's teleport into this trip's zone, still held back by the game's ticket question, and the shipped table's times for it.</summary>
    private HeldTeleport? heldTeleport;
    private Teleporter.Destination? heldTo;
    private System.Threading.Tasks.Task<Func<TeleportOption, TravelTime?>?>? heldTimes;
    /// <summary>The aetheryte whose teleport was cancelled for having no way to the goal: not chosen after all, whatever the saved map says.</summary>
    private uint? noWayFrom;

    /// <summary>
    /// True while a teleport left behind has to be got out of the way first, as the shipped table knows no way to the goal from there
    /// (<see cref="HeldTeleport"/>): the status asks for the answer, or the player's standing choice gives it, and its cast is cancelled.
    /// </summary>
    private bool ClearsHeldTeleport()
    {
        if (heldTeleport == null)
        {
            // Another plugin's trip chooses within its gil limit and never takes one over.
            if (forceTeleport || HoldTeleportsToGil || teleportTo != null || teleportAsk != null || !Teleporter.HeldIsUnwanted
                || Aetherytes(territory).FirstOrDefault(Teleporter.HoldsBack) is not { } held) return false;
            (heldTeleport, heldTo) = (new HeldTeleport(Seconds), held);
            heldTimes = MayMount && Nav.OwnNavigator.MayRideIn(territory)
                ? ShippedTimes(new Vector3(approx.X, approxHeight.Value ?? 0, approx.Y), !NoFly && !OnFoot && MayFlyIn(territory)) : null;
        }
        if (heldTo == null) return false;
        switch (heldTeleport.Step(Seconds, Teleporter.Asking, heldTimes is not { IsCompleted: false }, HeldLeadsNowhere))
        {
            case HeldTeleportStep.TakeOver:
                heldTo = null;
                return false;
            case HeldTeleportStep.LookUp:
                Status = L($"Choosing the aetheryte in {Place(territory)}");
                return true;
            case HeldTeleportStep.Answer:
                if (leftTicket == null)
                {
                    leftTicket = Teleporter.WatchHeld();
                    Note($"{what}: the game still asks about a teleport to {heldTo.Name}, but the shipped travel times know no way from there; its answer first, then another aetheryte");
                }
                if (Teleporter.WaitForTicket(leftTicket) is { Failed: true } over) { HeldNotAnswered(over.Status); return true; }
                Status = L($"The game still asks how to pay for a teleport to {heldTo.Name}, but Provenance knows no way from there to {what}. Choose either answer: Provenance then cancels it and teleports to another aetheryte.");
                return true;
            case HeldTeleportStep.Settle:
                Status = L("Waiting for the cast to finish");
                return true;
            case HeldTeleportStep.GiveUp:
                HeldNotAnswered(L("The ticket decision or the teleport took too long. Check the game window before trying again."));
                return true;
            default:
                if (HeldLeadsNowhere()) noWayFrom = heldTo.AetheryteId;
                (heldTo, leftTicket) = (null, null);
                Enter(State.Teleporting);
                return false;
        }
    }

    private bool HeldLeadsNowhere()
    {
        var options = Options(Aetherytes(territory));
        return heldTimes is { IsCompletedSuccessfully: true, Result: { } table } && options.FirstOrDefault(o => o.Id == heldTo!.AetheryteId) is { } held
            && TeleportChoice.NoWay(held, options, table);
    }

    private void HeldNotAnswered(string why)
    {
        heldByTicket = true;
        Fail(why);
    }

    /// <summary>
    /// Where the teleport goes: the aetheryte the teleport choice picked; for the rescue within the zone, its own (<see cref="Rescue"/>);
    /// for another zone, the one there the game still holds a teleport back to, else the choice (<see cref="TeleportAsk"/>) by the quickest
    /// way from each unlocked aetheryte to the goal (the zone's saved map, the shipped table, the straight line), asked here and waited for
    /// a bounded time. Null while it waits, or where no aetheryte leads there.
    /// </summary>
    private Teleporter.Destination? TeleportDestination(out bool noMappedRoute)
    {
        noMappedRoute = false;
        if (teleportTo != null) return teleportTo;
        // A zone only an estate leads to (no public aetheryte unlocked): the nearest to the goal.
        var before = new Vector3(approx.X, 0, approx.Y);
        if (forceTeleport) return Rescue();
        var unlocked = Aetherytes(territory);
        unlocked.RemoveAll(d => d.AetheryteId == noWayFrom);
        if (unlocked.Count == 0) return Teleporter.NearestTo(territory, before);
        var guess = new Vector3(approx.X, approxHeight.Value ?? 0, approx.Y);
        if (teleportAsk == null)
        {
            // Weighing takes seconds, and an answer given meanwhile to a teleport already held back would be cancelled: on with that one.
            // Not for another plugin's trip, whose gil limit may rule it out where a cheaper aetheryte would do.
            if (!HoldTeleportsToGil && unlocked.FirstOrDefault(Teleporter.HoldsBack) is { } held) return teleportTo = held;
            var outside = MayComeFromOutside ? AskWaysIn() : [];
            var mayFly = !NoFly && !OnFoot && MayFlyIn(territory);
            // The shipped table's times are ridden: left out where the trip won't ride (a town), its straight lines walked there.
            var mayRide = MayMount && Nav.OwnNavigator.MayRideIn(territory);
            teleportAsk = TeleportAsk.ToAnotherZone([.. Options(unlocked), .. outside], guess, Navigator.TimesIn(territory), mayFly, MapTimes(guess, mayFly),
                mayRide ? ShippedTimes(guess, mayFly) : null, Seconds, mayRide, HoldTeleportsToGil ? Spendable : GameState.BagCount(1), Spendable);
        }
        if (teleportAsk.Tick(Seconds) is not { } pick) return null;
        Note($"{what}: {teleportAsk.Line}{(HoldTeleportsToGil && GilLeft?.Invoke() is { } left ? $" (held to the {left} gil left under the limit)" : "")}");
        noMappedRoute = teleportAsk.NoMappedRoute;
        teleportAsk = null;
        if (pick.Chosen is { Then: { } then } way) { ComeFromOutside(way, then); return null; }
        teleportTo = pick.Chosen is { } chosen ? unlocked.FirstOrDefault(d => d.AetheryteId == chosen.Id) : null;
        return teleportTo ??= Teleporter.NearestTo(territory, before);
    }

    /// <summary>
    /// Whether to take the town's aethernet first (<see cref="AethernetAsk"/>, once a trip): true while the choice waits for the map's
    /// times, and when it chose a hop (started here). The choice's line, with any quicker hop over a stop not attuned, goes into the debug log.
    /// </summary>
    private bool WeighAethernet(Vector3 me)
    {
        if (!hopAsked)
        {
            hopAsked = true;
            if (Services.ClientState.TerritoryType != territory) return false;
            var stops = Teleporter.AethernetStops(territory);
            if (stops.Count < 2) return false;
            var goal = new Vector3(approx.X, approxHeight.Value ?? me.Y, approx.Y);
            // Priced as the trip will be planned (Sprint, Jog), on foot where the zone or the trip doesn't ride.
            var times = Navigator.TripTimesIn(territory);
            var mayRide = MayMount && Nav.OwnNavigator.MayRideIn(territory);
            var zone = territory;
            var within = Math.Max(range, 1f);
            var mayMount = MayMount;
            var noPaid = NoPaidLinks;
            aethernetAsk = AethernetAsk.Start(stops, me, goal, times, mayRide,
                (to, froms, model, cancel) => Navigator.TravelTimes(zone, to, within, froms, mayFly: false, cancel, new LinkRules(NoShards, noPaid), mayMount, model), Seconds);
        }
        if (aethernetAsk == null) return false;
        if (aethernetAsk.Tick(Seconds) is not { } pick)
        {
            Status = L($"Working out the way to {what}");
            return true;
        }
        Note($"{what}: {aethernetAsk.Line}");
        aethernetAsk = null;
        if (pick.Hop is not { } hop) return false;
        hopped = true;
        StartHop(territory, hop.From.Id, hop.To.Id, optional: true);
        return true;
    }

    /// <summary>
    /// The hop didn't work: a shortcut the trip chose inside the zone is given up and the rest walked (it never fails for it); a hop into
    /// another zone is given up for the walk across the zone lines, without the aethernet, and the trip fails only where none lead there.
    /// </summary>
    private void HopFailed(string why)
    {
        // A menu or the aethernet's list the hop opened and left up would hold the walk, or whatever comes after the trip (closed only while
        // the game has no scene step pending); a window the hop didn't open is the player's or another's, left alone.
        CloseHopWindows();
        // The player stopped the walk to the crystal, or kept breaking off the teleport there: the trip stops with it, never goes on.
        if (crystalTrip?.StoppedByPlayer == true) StoppedByPlayer = true;
        // Refused only because an earlier teleport's ticket question is still open, the walk across the zone line needs none.
        var over = StoppedByPlayer || crystalTrip is { TicketFailure: not null, heldByTicket: false } || crystalTrip?.castBrokenOff == true;
        if (!over && !hopOptional && GoTheUsualWay(why)) return;
        var here = Services.ClientState.TerritoryType;
        var atCrystal = crystalTrip == null || here == crystalTrip.territory;
        BorderRoute? OnFoot(List<ZoneBorder> shut)
        {
            var found = Teleporter.WayInto(territory, new Vector3(approx.X, approxHeight.Value ?? 0, approx.Y), useAethernet: false,
                starts: [new BorderStart(here, Services.Objects.LocalPlayer?.Position, 0f)], shut: shut).Border;
            // The teleport to the crystal was refused: from the zone next door the line leads straight in; further off the way there would
            // be a walk through whole zones.
            return !atCrystal && found is { Lines.Count: > 1 } ? null : found;
        }
        // A line that was shut on an earlier trip is tried again only where nothing else leads there, as at the trip's start.
        var route = over || hopOptional || border.NoBorders ? null : OnFoot(ShutBefore) ?? OnFoot(border.Shut);
        if (over || !hopOptional && route == null)
        {
            Fail(why);
            return;
        }
        Note($"{what}: the aethernet hop didn't work ({why}); walking instead");
        crystalTrip?.Cancel();
        crystalTrip = null;
        hopFrom = hopTo = 0;
        hopOptional = firmamentHop = false;
        hopTalkAt = double.NaN;
        if (route != null)
        {
            border.MayHop = false;
            StartBorders(route, "the aethernet didn't work");
            return;
        }
        Enter(State.WaitingForMap, 90);
    }

    private static readonly string[] CrystalWindows = ["TelepotTown", "SelectString", "SelectIconString"];

    /// <summary>The windows up now came after the hop's own word with its crystal: they are the hop's, to close if it is given up.</summary>
    private void NoteHopWindows()
    {
        if (double.IsNaN(hopTalkAt)) return;
        foreach (var name in CrystalWindows)
            if (Interact.VisibleWindow(name) != 0) hopWindows.Add(name);
    }

    private void CloseHopWindows()
    {
        foreach (var name in hopWindows) Interact.Close(name);
        hopWindows.Clear();
    }

    /// <summary>The first word with the crystal that the game took: the hop's time runs from there, and what comes up after it is the hop's.</summary>
    private bool Talked(bool? sent)
    {
        if (sent == true && double.IsNaN(hopTalkAt)) (hopTalkAt, hopZone) = (Seconds, Services.ClientState.TerritoryType);
        return sent == true;
    }

    /// <summary>
    /// The full time, or until the window that comes next is up and the game has no scene step pending. The full time each once a try
    /// brought no loading screen: that may have been too soon.
    /// </summary>
    private void AwaitWindow(double seconds, Func<bool>? up)
        => menuWait.Begin(DateTime.UtcNow, seconds, up == null || noLoadRetries > 0 ? null : () => !Scene.Busy && up());

    private static bool ListOffers(uint stop, bool byPlace) => Interact.Ready("TelepotTown") != null && Teleporter.AethernetLists(stop, byPlace);

    private static bool MenuOffers(IReadOnlyList<string> labels)
        => Interact.Menu() is { } menu && menu.Any(e => labels.Any(l => l.Length > 0 && e.Text.Contains(l, StringComparison.CurrentCultureIgnoreCase)));

    /// <summary>Clicks sent to a crystal before it counts as not answering. Looks while the talk guard steps nearer send none.</summary>
    private const int CrystalClicks = 6;
    /// <summary>Seconds for the talk to a crystal: up to two steps nearer (eight seconds each) and the clicks between them.</summary>
    private const double CrystalTalkWithin = 30;

    /// <summary>
    /// After <see cref="CrystalClicks"/> tries, the step's time, or once the talk guard gave the crystal up (<paramref name="refused"/>), the
    /// hop fails with what came up instead of the aethernet.
    /// </summary>
    private bool AethernetGivenUp(bool refused = false)
    {
        if (!refused && DateTime.UtcNow <= deadline && tries < CrystalClicks) return false;
        var failure = L($"The aethernet didn't open at {Teleporter.AethernetName(hopFrom)}: {aethernetSaw}.");
        Services.Log.Warning("Travel: {Failure}", failure);
        HopFailed(failure);
        return true;
    }

    /// <summary>
    /// The hop arrived: its time from the first word with the crystal (a success only) goes into the measured shard time the hop choice and
    /// the navigation's links use; the hop is over (a later teleport or failure isn't the hop's).
    /// </summary>
    private void HopArrived()
    {
        // A hop into another zone (Lower to Upper Decks) loads a whole zone: not a shard link's time.
        if (!double.IsNaN(hopTalkAt) && Services.ClientState.TerritoryType == hopZone && Seconds - hopTalkAt is var took and > 0)
            Measured?.Invoke(new MeasureSample(MoveMeasure.LinkShard, (float)took));
        hopTalkAt = double.NaN;
        hopWindows.Clear();
        hopOptional = false;
        hopTo = 0;
    }

    /// <summary>
    /// Before walking a long way within the zone: whether a teleport to one of its aetherytes saves at least 20 seconds over the trip without
    /// one, within the run's gil limit (<see cref="TeleportAsk.InThisZone"/>), weighed once a trip. Not for a walk carrying something, on a
    /// quest mount, to an enemy, off a place by its link, in an area only the aethernet reaches, or while the game wouldn't let a teleport start. True while it
    /// takes the tick (waiting for the map's times, a bounded wait), or once the teleport is chosen.
    /// </summary>
    private bool WeighInZoneTeleport(Vector3 me)
    {
        if (!inZoneAsked)
        {
            var mayTeleport = AllowInZoneTeleport && !PaidForNothing && !LeaveByLink && !OnFoot && !KeepMount && !FailFast && !aethernetOnly && Services.ClientState.TerritoryType == territory;
            // A shop or a talk still winding down blocks the teleport for a moment: wait for it (InZoneBusyWait at most) rather than walk the zone.
            if (mayTeleport && GameState.Occupied && Teleporter.Blocked() != null
                && DateTime.UtcNow - (inZoneBusySince ??= DateTime.UtcNow) < InZoneBusyWait)
            {
                Status = L($"Working out the way to {what}");
                return true;
            }
            inZoneBusySince = null;
            inZoneAsked = true;
            if (!mayTeleport || Teleporter.Blocked() != null || !teleportClock.Quiet(Seconds)) return false;
            inZoneOptions = Aetherytes(territory);
            // None unlocked, or the game holds another teleport back with its ticket question.
            if (inZoneOptions.All(Teleporter.Refuses)) return false;
            var goal = new Vector3(approx.X, approxHeight.Value ?? me.Y, approx.Y);
            var mayFly = !NoFly && MayFlyHere();
            var mayRide = MayMount && Nav.OwnNavigator.MayRideIn(territory);
            teleportAsk = TeleportAsk.InThisZone(Options(inZoneOptions), me, goal, Navigator.TimesIn(territory), mayFly, Spendable, MapTimes(goal, mayFly),
                mayRide ? ShippedTimes(goal, mayFly) : null, Seconds, mayRide);
        }
        if (teleportAsk == null) return false;
        if (teleportAsk.Tick(Seconds) is not { } pick)
        {
            Status = L($"Working out the way to {what}");
            return true;
        }
        Note($"{what}: {teleportAsk.Line}");
        teleportAsk = null;
        if (pick.Chosen is not { } chosen || inZoneOptions.FirstOrDefault(d => d.AetheryteId == chosen.Id) is not { } dest || Teleporter.Refuses(dest)) return false;
        Navigator.Stop();
        walkingTo = null;
        teleportTo = dest;
        inZoneChoice = true;
        forceTeleport = true;
        Enter(State.Teleporting, 20);
        return true;
    }

    /// <summary>The teleport the choice wanted within the zone didn't start: the trip walks on from here instead (it never fails for it).</summary>
    private void WalkInstead(string why)
    {
        Note($"{what}: the teleport within the zone didn't start ({why}); walking instead");
        choiceMayLand = Current == State.Arriving;
        teleportTo = null;
        inZoneChoice = false;
        forceTeleport = false;
        Enter(State.WaitingForMap, 90);
    }

    /// <summary>The zone's unlocked public aetherytes (estates aren't: a house's ward needn't be the goal's).</summary>
    private static List<Teleporter.Destination> Aetherytes(uint zone)
        => Teleporter.Unlocked().Where(d => d.TerritoryId == zone && d.Estate == null).ToList();

    /// <summary>The aetherytes as the teleport choice takes them: id, name, where it stands (from the game's data), the price now and whether a ticket pays it.</summary>
    /// <param name="needed">
    /// The trip can't do without the teleport: one the game would ask the player about counts as paid by ticket too where the bags don't hold
    /// its price (<see cref="Fee"/>). The choice's own teleports aren't worth a question that leaves only the ticket.
    /// </param>
    internal static List<TeleportOption> Options(IEnumerable<Teleporter.Destination> aetherytes, bool needed = false)
    {
        var payment = Teleporter.Payment;
        var bags = GameState.BagCount(1);
        return aetherytes.Select(d => new TeleportOption(d.AetheryteId, d.Name, Teleporter.Position(d.AetheryteId), d.GilCost,
            needed ? payment.NoGil(d.GilCost, bags) : payment.ByTicket(d.GilCost))).ToList();
    }

    /// <summary>The shipped table's times for the teleport choice (<see cref="Nav.ShippedTravelTimes"/>).</summary>
    private System.Threading.Tasks.Task<Func<TeleportOption, TravelTime?>?>? ShippedTimes(Vector3 goal, bool mayFly)
        => Nav.ShippedTravelTimes.To(territory, goal, mayFly);

    /// <summary>The map's times for the teleport choice: asked of the navigator, from each place to <paramref name="goal"/> in the trip's zone.</summary>
    private Func<IReadOnlyList<Vector3>, System.Threading.CancellationToken, System.Threading.Tasks.Task<IReadOnlyList<float?>?>?> MapTimes(Vector3 goal, bool mayFly)
    {
        var zone = territory;
        var within = Math.Max(range, 1f);
        var mayMount = MayMount;
        var rules = Links;
        return (froms, cancel) => Navigator.TravelTimes(zone, goal, within, froms, mayFly, cancel, rules, mayMount);
    }

    /// <summary>
    /// The walkable point a trip goes for near a spot (the nearest on the map's ground to it, or the spot itself when
    /// there's none): a spot whose height is known is arrived at against this point, by every check of it alike.
    /// </summary>
    public static Vector3 FloorNear(Vector3 guess) => Navigator.NearestPoint(guess, 5, 200) ?? Navigator.NearestPoint(guess, 40, 300) ?? guess;

    internal static bool CanMountNow => MountReady(ActionManager.Instance());

    /// <summary>The game's answer for Mount now: 0 when it would take it, else the row of the message it would refuse it with.</summary>
    internal static uint MountStatus => ActionManager.Instance() is var am && am != null ? am->GetActionStatus(ActionType.GeneralAction, MountRoulette) : 1;

    private static bool MountReady(ActionManager* am) => am != null && am->GetActionStatus(ActionType.GeneralAction, MountRoulette) == 0;

    /// <summary>Mount roulette, when the game allows it here. True when the cast started.</summary>
    private static bool TryMount()
    {
        if (Seat.StandFirst("mounting up")) return false;
        var am = ActionManager.Instance();
        if (!MountReady(am)) return false;
        AnswerWatch.Mounting();
        return am->UseAction(ActionType.GeneralAction, MountRoulette);
    }

    /// <summary>
    /// Mounted where the game lets you take off. The game's own answer comes first: it knows the zones whose flight
    /// comes with the story (A Realm Reborn's, which have no aether currents to attune) as well as those opened by
    /// aether currents, and mounts that can't fly. When it gives no clear answer, all the zone's aether currents attuned.
    /// </summary>
    private static bool CanFlyHere()
    {
        if (Services.Condition[ConditionFlag.InFlight] || Services.Condition[ConditionFlag.Diving]) return true;
        if (!Services.Condition[ConditionFlag.Mounted]) return false;
        try
        {
            var status = FFXIVClientStructs.FFXIV.Client.Game.Control.Control.GetFlightAllowedStatus();
            if (status == FFXIVClientStructs.FFXIV.Client.Game.Control.Control.FlightAllowedStatus.CanFly) return true;
            if (status is FFXIVClientStructs.FFXIV.Client.Game.Control.Control.FlightAllowedStatus.MountedButCannotFly
                or FFXIVClientStructs.FFXIV.Client.Game.Control.Control.FlightAllowedStatus.IncompleteMountFlyingConditionQuest
                or FFXIVClientStructs.FFXIV.Client.Game.Control.Control.FlightAllowedStatus.NotMounted)
                return false;
        }
        catch (Exception e)
        {
            if (!flightCheckFailed) Services.Log.Debug("The game's flight check failed, aether currents decide: {Message}", e.Message);
            flightCheckFailed = true;
        }
        var row = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(Services.ClientState.TerritoryType);
        var set = row?.AetherCurrentCompFlgSet.RowId ?? 0;
        var ps = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState.Instance();
        return set != 0 && ps != null && ps->IsAetherCurrentZoneComplete(set);
    }

    private static bool flightCheckFailed;

    /// <summary>
    /// The character may fly in this zone, mounted or not: in flight, or mounted where the game lets it take off, or
    /// (on foot) the zone's flight is unlocked (its aether currents, or the story quest the game counts as such).
    /// </summary>
    internal static bool MayFlyHere()
    {
        if (Services.Condition[ConditionFlag.InFlight] || Services.Condition[ConditionFlag.Diving]) return true;
        if (Services.Condition[ConditionFlag.Mounted]) return CanFlyHere();
        return MayFlyIn(Services.ClientState.TerritoryType);
    }

    /// <summary>The character may fly in a zone once there: its flight is unlocked (its aether currents, or the story quest the game counts as such), or the Diadem.</summary>
    internal static bool MayFlyIn(uint zone)
    {
        var row = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(zone);
        var set = row?.AetherCurrentCompFlgSet.RowId ?? 0;
        var ps = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState.Instance();
        return Logic.Nav.Maps.FlightRule.FliesOnFoot(row?.TerritoryIntendedUse.RowId ?? 0, set, set != 0 && ps != null && ps->IsAetherCurrentZoneComplete(set));
    }

    /// <summary>The game's flight answer, for the debug log ("NoFly" when the trip itself doesn't fly).</summary>
    private string FlightStatus()
    {
        if (StayDown) return "NoFly";
        try { return FFXIVClientStructs.FFXIV.Client.Game.Control.Control.GetFlightAllowedStatus().ToString(); }
        catch { return "unknown"; }
    }

    /// <summary>At the crystal: talk to it and pick the stop.</summary>
    /// <summary>
    /// In the Firmament: the shard nearest to the character and the one nearest to the target, when walking to the
    /// first and from the second saves a good part of the walk (same rule as the city aethernet).
    /// </summary>
    private (Vector2 From, uint To)? FirmamentHop(Vector3 me)
    {
        var here = new Vector2(me.X, me.Z);
        var walk = Vector2.Distance(here, approx);
        var entry = FirmamentShards.OrderBy(sh => Vector2.Distance(here, sh.At)).First();
        var exit = FirmamentShards.OrderBy(sh => Vector2.Distance(sh.At, approx)).First();
        if (entry.Place == exit.Place) return null;
        var cost = Vector2.Distance(here, entry.At) + Vector2.Distance(exit.At, approx) + 60f;
        return cost < walk * 0.7f ? (entry.At, exit.Place) : null;
    }

    private void StartFirmamentHop(Vector2 from, uint to)
    {
        firmamentHop = hopOptional = true; // a shortcut: when the shard can't be reached, the rest is walked
        hopTalkAt = double.NaN;
        hopWindows.Clear();
        firmamentFrom = from;
        firmamentTo = to;
        hopTo = to;
        Note($"{what}: taking the Firmament's aethernet to {PlaceText(to)}");
        crystalTrip = CrystalWalk();
        // From 4 yalms the game answered "You can't do that from there"; 3 is safely within reach.
        crystalTrip.GoTo(L("the aethernet shard"), Firmament, from, FirmamentShardRange, () => FirmamentShardObject(from)?.Position);
        crystalTrip.hopped = true;
        Enter(State.ToCrystal, 120);
    }

    /// <summary>The shard object standing at a Firmament aethernet spot, once it's in view.</summary>
    private static Dalamud.Game.ClientState.Objects.Types.IGameObject? FirmamentShardObject(Vector2 at)
        => Services.Objects
            .Where(o => o.IsTargetable && o.ObjectKind is ObjectKind.Aetheryte or ObjectKind.EventObj
                        && Vector2.Distance(new Vector2(o.Position.X, o.Position.Z), at) < 8f)
            .OrderBy(o => Vector2.Distance(new Vector2(o.Position.X, o.Position.Z), at))
            .FirstOrDefault();

    private static string PlaceText(uint place)
        => Services.Data.GetExcelSheet<Lumina.Excel.Sheets.PlaceName>().GetRowOrDefault(place)?.Name.ExtractText() ?? "";

    /// <summary>At a Firmament shard: talk to it and pick the destination; a destination not in its menu (not attuned yet) means walking.</summary>
    private void TickFirmamentAethernet()
    {
        Status = L("Taking the Firmament's aethernet");
        if (DateTime.UtcNow < nextTry || !menuWait.Over(DateTime.UtcNow)) return;
        // Only what came up after the hop's own word with the shard is closed below.
        NoteHopWindows();
        if (Interact.Ready("TelepotTown") != null)
        {
            // The pick is an agent event: never while the game has scene tasks pending. The list can't be closed while busy
            // either, so past the wait's own limit the trip stops with the reason, the list left open.
            if (Scene.Busy)
            {
                if (pickBusySince == default) pickBusySince = DateTime.UtcNow;
                else if (DateTime.UtcNow - pickBusySince > PickBusyFor) { Fail(L("The Firmament's aethernet stayed busy.")); return; }
                nextTry = DateTime.UtcNow.AddSeconds(0.3);
                return;
            }
            pickBusySince = default;
            if (listSince == default) listSince = DateTime.UtcNow;
            hopWindows.Add("TelepotTown"); // picked from here on: the trip's to close, whoever opened it, as the walk can't go on under it
            var pick = Teleporter.TakeAethernetPlace(firmamentTo);
            if (pick == Teleporter.AethernetPick.Taken) { Enter(State.Arriving, 40); return; }
            if (DateTime.UtcNow - listSince > ListPatienceFor(pick))
            {
                Note($"{what}: the aethernet list {pick switch { Teleporter.AethernetPick.Locked => "has " + PlaceText(firmamentTo) + " locked (not attuned yet)", Teleporter.AethernetPick.NotReady => "stayed empty", _ => "doesn't list " + PlaceText(firmamentTo) }}; walking");
                CloseHopWindows();
                firmamentHop = false;
                hopTo = 0;
                nextTry = DateTime.UtcNow.AddSeconds(1);
                Enter(State.Walking);
                return;
            }
            AwaitWindow(0.5, pick == Teleporter.AethernetPick.Locked ? null : () => ListOffers(firmamentTo, byPlace: true));
            return;
        }
        pickBusySince = default;
        if (Interact.IsOpen("TelepotTown"))
        {
            // Open but never ready to take a pick: timed from when it was first seen open, then closed and walked from (the
            // close waits for the scene, within its own limit).
            if (listSince == default) listSince = DateTime.UtcNow;
            var waited = DateTime.UtcNow - listSince;
            if (Scene.Busy && waited > ListPatience * 3 + PickBusyFor) { Fail(L("The Firmament's aethernet stayed busy.")); return; }
            if (waited > ListPatience * 3 && !Scene.Busy)
            {
                Note($"{what}: the aethernet list never got ready; walking");
                hopWindows.Add("TelepotTown");
                CloseHopWindows();
                firmamentHop = false;
                hopTo = 0;
                nextTry = DateTime.UtcNow.AddSeconds(1);
                Enter(State.Walking);
                return;
            }
            nextTry = DateTime.UtcNow.AddSeconds(0.3);
            return;
        }
        if (Interact.Menu() is { Count: > 0 } options)
        {
            // A menu entry is a callback: never while the game has scene tasks pending (past the time limit: walk).
            if (Scene.Busy)
            {
                if (DateTime.UtcNow <= deadline) { nextTry = DateTime.UtcNow.AddSeconds(0.3); return; }
                Note($"{what}: the Firmament shard stayed busy; walking");
                firmamentHop = false;
                hopTo = 0;
                Enter(State.Walking);
                return;
            }
            var name = PlaceText(firmamentTo);
            var entry = name.Length == 0 ? -1 : options.FindIndex(e => e.Text.Contains(name, StringComparison.CurrentCultureIgnoreCase));
            if (entry < 0 && hopWindows.Count == 0 && DateTime.UtcNow <= deadline)
            {
                // Up before the first word with the shard: the player's or another's, waited on and never closed.
                nextTry = DateTime.UtcNow.AddSeconds(1);
                return;
            }
            if (entry < 0)
            {
                Note($"{what}: the shard's menu has no {name} (not attuned yet?): {string.Join(" / ", options.Select(e => e.Text.Trim()))}; walking");
                CloseHopWindows();
                firmamentHop = false;
                hopTo = 0;
                Enter(State.Walking);
                return;
            }
            MoveIntent.Expect(30, "aethernet to " + name);
            Note($"{what}: \"{options[entry].Text.Trim()}\"");
            options[entry].Select();
            Enter(State.Arriving, 40);
            return;
        }
        if (Interact.SkipTalk()) { nextTry = DateTime.UtcNow.AddSeconds(0.3); return; }
        var shard = FirmamentShardObject(firmamentFrom);
        if (DateTime.UtcNow > deadline || tries >= CrystalClicks || shard != null && Interact.Refusal(shard) != null)
        {
            Note($"{what}: the Firmament shard didn't open its menu; walking");
            CloseHopWindows();
            firmamentHop = false;
            hopTo = 0;
            Enter(State.Walking);
            return;
        }
        var sent = shard == null ? null : Interact.TryStart(shard, travels: true, rules: new LinkRules(NoPaid: NoPaidLinks));
        if (sent.HasValue) tries++;
        listSince = default;
        AwaitWindow(2, Talked(sent) ? () => ListOffers(firmamentTo, byPlace: true) || MenuOffers([PlaceText(firmamentTo)]) : null);
    }

    /// <summary>
    /// The debug log's line on where a crystal is talked to from: how far away, how far across and how far above or below it (the walk may
    /// end on a plaza several yalms below a main crystal; whether the game takes it from there shows only in game).
    /// </summary>
    private void NoteCrystalReach(Dalamud.Game.ClientState.Objects.Types.IGameObject crystal)
    {
        if (Services.Objects.LocalPlayer is not { } me) return;
        var at = me.Position;
        var across = Vector2.Distance(new Vector2(at.X, at.Z), new Vector2(crystal.Position.X, crystal.Position.Z));
        Note($"{what}: talking to the crystal from {Vector3.Distance(at, crystal.Position):0.0} yalms ({across:0.0} across, {at.Y - crystal.Position.Y:+0.0;-0.0} up or down)");
    }

    private void StartAethernet()
    {
        tries = 0;
        listSince = default;
        aethernetSaw = L("nothing happened");
        Enter(State.Aethernet, CrystalTalkWithin);
    }

    /// <summary>
    /// Picks the city's aethernet in a main aetheryte's menu. "Residential District Aethernet." holds the same word,
    /// so of the entries that match, the shortest is the city's own.
    /// </summary>
    private static bool ChooseAethernet(List<(string Text, Action Select)> menu)
    {
        var labels = AethernetLabels();
        var hits = menu.Where(e => labels.Any(l => e.Text.Contains(l, StringComparison.OrdinalIgnoreCase))).OrderBy(e => e.Text.Trim().Length).ToList();
        if (hits.Count == 0) return false;
        hits[0].Select();
        return true;
    }

    private static List<string> AethernetLabels() => AethernetEntry.Prepend(Teleporter.AethernetMenuText).Where(l => l.Length > 0).ToList();

    /// <summary>Asks for the move again from its first step (a cast cut short, a refusal under server load).</summary>
    private void AskAgain()
    {
        if (viaFoundation && Services.ClientState.TerritoryType == Foundation) { tries = 0; Enter(State.FirmamentMenu, CrystalTalkWithin); }
        else if (hopTo != 0)
        {
            // Tried again from the first word: its time starts there again.
            hopTalkAt = double.NaN;
            StartAethernet();
        }
        else Enter(State.Teleporting, 20);
    }

    private void WatchCongestion(bool on)
    {
        if (on == watchingCongestion) return;
        watchingCongestion = on;
        if (on) CongestionWatch.Start(); else CongestionWatch.Stop();
    }

    private void Enter(State next, double seconds = 20)
    {
        if (next != Current) LeaveCrystal();
        if (next != Current) Note($"{what}: {Current} -> {next}");
        if (next != State.Walking) pathFailNoted = false;
        if (next != State.Arriving) ticket = null;
        if (next == State.Arriving) { arrivalLoad = GameState.AreaLoads.Sequence; arrivingAt = Environment.TickCount64; choiceMayLand = false; }
        WatchCongestion(next == State.Arriving);
        walkLeg.ResetIdle();
        standstill.Reset();
        // Each walk starts afresh where the character is now (after a teleport, at the aetheryte), and its own limit starts with it: a
        // border, a hop or a teleport before it had theirs.
        if (next == State.Walking)
        {
            ResetIndoors(trip: false);
            walkDeadline = DateTime.UtcNow.AddMinutes(5);
        }
        Current = next;
        // The waits for a loading screen and a teleport stretch while the game runs slowly (never more than three times).
        // One factor for the whole wait: the retry test below subtracts from this deadline with the same one, not today's.
        waitFactor = FrameLag.Bound(1);
        if (next is State.Arriving or State.WaitingForMap) seconds *= waitFactor;
        deadline = DateTime.UtcNow.AddSeconds(seconds);
        nextTry = default;
        menuWait.Clear();
    }

    /// <summary>A failure that belongs to the spot itself (<see cref="SpotOutOfReach"/>).</summary>
    /// <param name="passing">For a reason that passes (<see cref="PassingRefusal"/>).</param>
    /// <param name="rescueHeld">For a rescue the game holds back, which passes too (<see cref="RescueWasHeld"/>).</param>
    private void FailToReach(string message, bool passing = false, bool rescueHeld = false)
    {
        Fail(message);
        SpotOutOfReach = true;
        PassingRefusal = passing || rescueHeld;
        RescueWasHeld = rescueHeld;
    }

    /// <summary>The talk to a crystal is over: a step nearer that the talk guard is still walking ends with it.</summary>
    private void LeaveCrystal()
    {
        if (Current is State.Aethernet or State.FirmamentMenu) Interact.StopApproach();
    }

    private void FailSteeringConflict(string message)
    {
        SteeringConflict = true;
        Fail(message);
    }

    private void Fail(string message)
    {
        WatchCongestion(false);
        teleportClock.CutShort();
        LeaveCrystal();
        Note($"[!] {what}: {message}");
        Failure = message;
        Status = message;
        Current = State.Failed;
    }

    /// <summary>Provenance's own navigation's last reason, for the end of a failure message: " (the reason)", or nothing.</summary>
    private string Reason() => lastNavFailure is { } f ? $" ({f.Text.TrimEnd('.')})" : "";

    /// <summary>For the end of a failure message: the trip would have started over from the zone's aetheryte, but for the price; or nothing.</summary>
    private string RescueTooDear()
        => MayRescue && Teleporter.NearestTo(territory, null) != null && Rescue() == null
            ? " " + L("Starting over from the aetheryte would cost more gil than you have or than your gil limit still allows.") : "";

    /// <summary>A knock-out sent the character home, or it is in a duty: not for the player to have stopped what is under way (<see cref="LeftZone"/>).</summary>
    private static bool HomeOrDuty => GameState.AreaLoads.AfterKnockOut || GameState.InDuty;

    /// <summary>
    /// The character left a zone, and not over a zone line (<see cref="LeftZone"/>): what the trip serves is asked to stop
    /// (<see cref="TookElsewhere"/>), once this frame's work is over, as it is this trip's caller. A trip nobody stops then ends by itself.
    /// </summary>
    /// <returns>Whether that is so: the trip does nothing more.</returns>
    private bool TakenElsewhere(uint left, Vector3 me)
    {
        if (takenElsewhere is { } why)
        {
            StoppedByPlayer = true;
            Fail(why);
            return true;
        }
        var here = (uint)Services.ClientState.TerritoryType;
        if (LeftZone.After(Borders.Table, left, here, me, canTeleport: false, HomeOrDuty) != LeftZoneStep.Stop) return false;
        takenElsewhere = L($"Stopped: something other than this trip took the character to {Place(here)}.");
        Note($"[!] {what}: out of zone {left} into zone {here} at {Where(me)}, where no known zone line comes out; no teleport back, what is under way stops");
        Navigator.Stop();
        TookElsewhere?.Invoke(takenElsewhere);
        return true;
    }

    private static void Note(string text) => DebugLog.Write("travel", text);

    private static string Where(Vector3 p) => $"{p.X:0},{p.Y:0},{p.Z:0}";

    internal static string Place(uint territoryId)
        => Services.Data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(territoryId)?.PlaceName.ValueNullable?.Name.ExtractText() ?? L("that area");
}
