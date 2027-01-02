using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Game.ClientState.Conditions;
using Provenance.Core;
using Provenance.Core.Game;
using Provenance.Core.Game.Quests;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Sightseeing.Game;
using Provenance.Modules.Sightseeing.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Sightseeing.Run;

/// <summary>
/// One chosen approach. With <see cref="SightseeingSettings.FinishVistas"/> on, the trip then steps into the vista's volume,
/// waits for the time and weather and uses the emote (<see cref="VistaVisit"/>); the game alone credits the vista. A jump puzzle
/// with a known route (<see cref="JumpRoutes"/>) is climbed first, with <see cref="SightseeingSettings.ClimbJumpPuzzles"/> on: the
/// trip travels to the route's entrance and <see cref="JumpClimb"/> steers each step through the navigator's direct drive. Ledges
/// and the puzzles without a route are left to the player.
/// </summary>
internal sealed class VistaTrip(CoreContext core, VistaJournal journal) : IActivity
{
    private readonly Travel trip = new() { FailFast = true, AllowRecoveryTeleport = false };
    private DateTime deadline;
    private long checkedAt;
    private bool wasOpen;
    private ulong character;
    private Vista? target;
    private VistaVisit? visit;
    private Vector3 still;
    private DateTime movedAt;
    private Lumina.Excel.Sheets.Adventure? row;
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private readonly JumpGround ground = new();
    private JumpRoute? route;
    // The climb under way, or the one waiting while the trip takes the character back to the entrance.
    private JumpClimb? climb, paused;
    private bool climbed;
    /// <summary>The way this vista is tried now, and the ones left after it.</summary>
    private VistaTries tries = new(dives: false, lands: false, walksIn: false);
    /// <summary>The try under way was given a way there, where the character stood then, and whether it has taken off or gone some yalms since.</summary>
    private bool hadAWay, moved;
    private Vector3 wayFrom;
    private bool wayFromTheAir;
    /// <summary>The trip is waiting for the zone's map.</summary>
    private bool awaitingMap;
    /// <summary>The walk to a vista close by, worked out beside the game before the first try is chosen; null when there is none to wait for.</summary>
    private Task<List<Vector3>>? walkIn;
    private DateTime walkInUntil;
    private static readonly TimeSpan WalkInWait = TimeSpan.FromSeconds(3);
    /// <summary>Emote presses the visits before this try spent: the public allowance holds across all of them.</summary>
    private int pressedBefore;
    private LastSwim swim = new();
    // A tour through the log: the vistas already tried, and how the tour went so far. Null on a single trip.
    private HashSet<uint>? tour;
    private int tourRecorded, tourSkipped;
    // Where each vista's trip set out from: failures in a row from the same spot end the tour.
    private readonly TourStall stall = new();
    private Vector3 setOutFrom;
    private uint setOutZone;
    private bool setOutFailed;
    // Between two vistas of a tour: the next one sets out once the character can travel again, or the tour ends at this time.
    private DateTime? between;
    private static readonly TimeSpan BetweenWait = TimeSpan.FromSeconds(20);
    // An unlock quest under way (the trip's other kind of run): it travels, accepts and plays the quest itself.
    private readonly VistaQuest unlock = new(core);
    // The class an unlock quest started with, put back once it's safe if the class worn differs (ticked every frame, also after the run is over).
    private ClassReturn? returning;
    private ulong returnCharacter;
    // What the trip did, for the Run page: each vista set out for, recorded or skipped, and how the trip ended.
    private readonly RunLog log = new();

    public string Name => "sightseeing";
    public string BusyMessage => L("Stop the sightseeing trip first.");
    public bool Active => target != null || between != null || unlock.Active;
    public bool Working => Active;
    public bool Paused => false;
    public string Status { get; private set; } = "";
    public string? StatusLine => Active ? Status : null;
    /// <summary>What the trip did, oldest first (<see cref="RunLog"/>).</summary>
    public IReadOnlyList<CompactLine> Lines => log.Lines;
    public bool SkipCutscenesNow => unlock.SkipCutscenesNow;

    /// <summary>The unlock quest under way, or null.</summary>
    public UnlockQuest? Unlocking => unlock.Quest;

    /// <summary>The unlock quest's step under way (its own step text once it's accepted).</summary>
    public string UnlockStep => unlock.Step;

    /// <summary>
    /// Does a Sightseeing Log unlock quest the page offered (<see cref="VistaQuest"/>): read again now, it must still be one
    /// that can be accepted or is in the journal.
    /// </summary>
    public string? StartUnlock(uint questId)
    {
        if (Blocked() is { } blocked) return blocked;
        if (journal.ForUnlock(questId) is not { } offer || !offer.Verdict.CanStart) return L("That quest can't be done now. Check the log again.");
        if (QuestSteps.Script(questId) == null) return L($"Couldn't read the data of “{offer.Quest.Name}”.");
        tour = null;
        character = Services.PlayerState.ContentId;
        Failed = false;
        // Still settling on the class the last one started with: this run starts on that class and compares at its own end.
        returning = null;
        unlock.Start(offer.Quest, offer.Verdict);
        Status = L($"Starting “{offer.Quest.Name}”");
        log.Clear();
        log.Add(Status);
        Note($"unlock quest {questId - 0x10000}: started ({offer.Verdict.Can})");
        return null;
    }

    private void TickUnlock()
    {
        if (!Services.ClientState.IsLoggedIn || Services.PlayerState.IsLoaded && Services.PlayerState.ContentId != character)
        {
            Stop(L("The character changed or logged out."), true);
            return;
        }
        unlock.Tick();
        TakeReturn();
        if (unlock.TakeEnd() is not { } end)
        {
            Status = unlock.Status;
            return;
        }
        Status = end.Text;
        Failed = end.Problem;
        log.Add(end.Text, end.Problem);
        if (end.Problem) Services.Chat.PrintError("[Provenance] " + end.Text);
        else Echo.Print(end.Text);
    }
    public bool Failed { get; private set; }

    private void TakeReturn()
    {
        if (unlock.TakeReturn() is not { } r) return;
        r.HandedOver(DateTime.UtcNow);
        returning = r;
        returnCharacter = character;
        Note($"class to compare at the end: {r.Job}, gearset {r.Gearset + 1}");
    }

    /// <summary>Puts back the class an unlock quest started with when it differs (<see cref="ClassReturn"/>): bounded, only when it's safe.</summary>
    private void TickReturn()
    {
        if (returning is not { } r) return;
        // Logged out: nothing is read (the limit waits for the login; the character is compared then).
        var view = default(ReturnView);
        if (Services.ClientState.IsLoggedIn && Services.PlayerState.IsLoaded)
        {
            var c = Services.Condition;
            var safe = Services.Objects.LocalPlayer is { IsDead: false } && !c[ConditionFlag.InCombat] && !GameState.InDuty
                       && !QuestSteps.Occupied && !QuestSteps.InCutscene && !QuestSteps.Loading && !Scene.Busy && !GameState.InCraftingStance;
            view = new ReturnView(true, GameState.CurrentJob, safe, Services.PlayerState.ContentId == returnCharacter, core.Activities.AnyActive,
                GameState.GearsetJob(r.Gearset) == r.Job);
        }
        var now = DateTime.UtcNow;
        switch (r.Next(view, now))
        {
            case ReturnDo.Equip:
                var pressed = GameState.EquipGearset(r.Gearset);
                r.Pressed(now);
                Note($"class back: gearset {r.Gearset + 1}, press {r.Presses} ({(pressed ? "sent" : "refused")})");
                return;
            case ReturnDo.Done:
                returning = null;
                Note($"class back on {r.Job} after {r.Presses} presses");
                if (r.Presses > 0) Echo.Print(L($"Changed back to {ClassJobs.Abbreviation(r.Job)}."));
                return;
            case ReturnDo.Drop:
                returning = null;
                Note("class changed by the player meanwhile: left alone");
                return;
            case ReturnDo.Tell:
                returning = null;
                TellReturn(r);
                return;
        }
    }

    private void TellReturn(ClassReturn r)
    {
        Note($"[!] class not put back on {r.Job}: {(r.Why.Length > 0 ? r.Why : "the plugin stopped")}");
        Services.Chat.PrintError("[Provenance] " + (r.NoGearset
            ? L($"There's no saved gearset for {ClassJobs.Abbreviation(r.Job)} to change back with. Change back yourself.")
            : L($"Provenance couldn't change you back to {ClassJobs.Abbreviation(r.Job)}. Change back yourself.")));
    }

    public string? Start(Vista spot)
    {
        if (Blocked() is { } blocked) return blocked;
        if (journal.ForTravel(spot) is not { } entry) return L("The vista is no longer available. Check the log again.");
        tour = null;
        log.Clear();
        Begin(entry);
        return null;
    }

    public bool Touring => tour != null;

    /// <summary>
    /// Every vista a single trip could set out for, one after another (<see cref="VistaTour"/>): a vista that fails is skipped, and
    /// the tour ends when none is left within the trip limit. Moving the character, danger, or leaving an area stops the whole tour.
    /// </summary>
    public string? StartTour()
    {
        if (!core.Config.Sightseeing.FinishVistas) return L("Turn on using the emote at the vista first.");
        if (Blocked() is { } blocked) return blocked;
        tour = [];
        tourRecorded = tourSkipped = 0;
        stall.Reset();
        if (NextOfTour() is not { } entry)
        {
            tour = null;
            return NothingForTour(journal.Fresh());
        }
        log.Clear();
        Begin(entry);
        Note($"tour: started with vista {entry.Spot.Id}");
        return null;
    }

    private VistaEntry? NextOfTour()
    {
        if (tour == null || journal.Fresh() is not { } book) return null;
        return VistaTour.Next(book.Entries, book.Now, core.Config.Security.MaxRunMinutes, Services.ClientState.TerritoryType, tour, LeftToPlayer);
    }

    private bool Climbs => JumpRoutes.ClimbReady && core.Config.Sightseeing.ClimbJumpPuzzles;

    private bool LeftToPlayer(uint id) => JumpRoutes.NeedsPuzzle(id) && (!Climbs || JumpRoutes.For(id) == null);

    /// <summary>How many vistas a tour started now would go to, from the given read of the log.</summary>
    public int ForTour(VistaSnapshot book) => Ordered(book, new HashSet<uint>()).Count();

    /// <summary>Why a tour has nothing to set out for (<see cref="VistaTour.Nothing"/>).</summary>
    public string NothingForTour(VistaSnapshot? book) => VistaTour.Nothing(book?.Entries ?? [], LeftToPlayer);

    /// <summary>The vista under way, or null.</summary>
    public Vista? Target => target;

    /// <summary>A tour's tally so far, or null on a single trip.</summary>
    public (int Recorded, int Skipped)? Tally => tour == null ? null : (tourRecorded, tourSkipped);

    /// <summary>The vistas a tour would go to next, after the one under way, from the given read of the log.</summary>
    public IEnumerable<VistaEntry> TourAhead(VistaSnapshot book)
        => tour == null ? [] : Ordered(book, tour);

    private IEnumerable<VistaEntry> Ordered(VistaSnapshot book, IReadOnlySet<uint> tried)
        => VistaTour.Order(book.Entries, book.Now, core.Config.Security.MaxRunMinutes, Services.ClientState.TerritoryType, tried, LeftToPlayer);

    // A class still to put back (the worn one differs from the last unlock quest's start, or it's being put back) blocks every
    // start here (an unlock quest, a vista, a tour): the restore finishes first.
    private string? Blocked() => Active ? BusyMessage
        : returning is { } r && (r.Presses > 0 || GameState.CurrentJob != r.Job) ? L("Changing your class back first.") : NotFree();

    private string? NotFree()
    {
        if (core.Activities.Blocker(this) is { } busy) return busy;
        if (core.PlaceTest.Running) return L("Finish the trip on the Places page first.");
        if (OtherPlugins.StartBlocker(RunWork.None, lookFirst: true) is { } conflict) return conflict;
        if (!Services.ClientState.IsLoggedIn || !Services.PlayerState.IsLoaded || Services.Objects.LocalPlayer == null)
            return L("Log in first.");
        if (Unsafe || GameState.ItemUseBlocker() != ItemBusy.None || Navigator.Busy) return L("Wait until you can travel freely.");
        if (Navigator.CantMove is { } reason) return reason;
        return null;
    }

    private void Begin(VistaEntry entry)
    {
        var spot = entry.Spot;
        tour?.Add(spot.Id);
        character = Services.PlayerState.ContentId;
        setOutFrom = Services.Objects.LocalPlayer?.Position ?? default;
        setOutZone = Services.ClientState.TerritoryType;
        var security = core.Config.Security;
        Travel.AdvancedUnstuck = security.AdvancedUnstuck;
        Travel.StuckAfter = TimeSpan.FromSeconds(Math.Clamp(security.StuckSeconds, 3, 30));
        deadline = DateTime.UtcNow + VistaEntry.TripLimit(security.MaxRunMinutes);
        checkedAt = 0;
        wasOpen = entry.ReadyNow;
        target = entry.Spot;
        visit = null;
        var sightseeing = core.Config.Sightseeing;
        route = sightseeing.FinishVistas && Climbs ? JumpRoutes.For(spot.Id) : null;
        climb = paused = null;
        climbed = false;
        pressedBefore = 0;
        var mayFly = Travel.MayFlyIn(spot.Territory);
        // No landing at a jump puzzle (climbed, or left to the player).
        var lands = mayFly && !VistaDive.UnderWater(spot.Id) && route == null && JumpRoutes.For(spot.Id) == null && !JumpRoutes.NeedsPuzzle(spot.Id);
        tries = new(dives: mayFly && VistaDive.UnderWater(spot.Id), lands, walksIn: false);
        walkIn = lands && setOutZone == spot.Territory && Vector3.Distance(setOutFrom, spot.Position) < Core.Logic.Nav.Move.TripPlanner.FlyFrom
            ? Navigator.GroundPath(setOutFrom, spot.Volume.Stand(spot.Position)) : null;
        walkInUntil = DateTime.UtcNow + WalkInWait;
        Failed = false;
        Status = tour != null ? L($"Tour: on the way to {spot.Name}") : L($"On the way to {spot.Name}");
        log.Add(Status);
        Note(Status);
    }

    private static bool Unsafe => GameState.InDuty || Services.Condition[ConditionFlag.InCombat] || Services.Objects.LocalPlayer is { IsDead: true };

    public void Tick()
    {
        TickReturn();
        if (unlock.Active)
        {
            TickUnlock();
            return;
        }
        if (between is { } until)
        {
            BetweenVistas(until);
            return;
        }
        if (target is not { } spot) return;
        if (!Services.ClientState.IsLoggedIn || Services.PlayerState.IsLoaded && Services.PlayerState.ContentId != character)
        {
            Stop(L("The character changed or logged out."), true);
            return;
        }
        if (DateTime.UtcNow >= deadline)
        {
            Done(L("The sightseeing trip took too long."), true);
            return;
        }
        if (!Services.PlayerState.IsLoaded || Services.Objects.LocalPlayer == null || GameState.AreaLoads.Loading) return;
        if (Unsafe)
        {
            Stop(L("You can no longer travel safely."), true);
            return;
        }
        var now = GameState.ServerTime();
        if (now != checkedAt)
        {
            if (core.Plans.Catalog is not { } catalog)
            {
                Stop(L("The vista is no longer available. Check the log again."), true);
                return;
            }
            var open = spot.Window.IsOpen(catalog.Gather.WeatherTable(spot.Territory), DateTimeOffset.FromUnixTimeSeconds(now));
            if (wasOpen && !open) Echo.Print(L("The vista window closed."));
            wasOpen = open;
            checkedAt = now;
        }
        if (climb != null)
        {
            Climb(spot);
            return;
        }
        if (trip.Current == Travel.State.Idle)
        {
            if (route is { } r && !climbed && OnTheWayUp(spot, r)) return;
            if (route != null && climbed)
            {
                // At the top (or already in the spot) without travelling: never ask for a trip from a roof.
                Visit(spot);
                return;
            }
            if (route is { } climbing && !climbed)
            {
                // A climb starts at its entrance, on foot: the first step walks straight onto it.
                var e = climbing.Entrance;
                trip.GoTo(spot.Name, spot.Territory, new Vector2(e.X, e.Z), 2, null, e.Y, useSavedLanding: false);
            }
            else
            {
                if (AskingForTheWalkIn(spot)) return;
                SetOut(spot);
            }
        }
        trip.Tick();
        var there = Services.ClientState.TerritoryType == spot.Territory;
        if (there) FollowTheTry();
        if (!trip.Done)
        {
            Status = trip.Status;
            return;
        }
        // A landing that came down just outside the area: the visit gets off the mount and steps in, before anything else is tried.
        if (trip.Current == Travel.State.Failed && visit == null && !(there && CameDownBeside(spot)))
        {
            var ours = !trip.StoppedByPlayer && !trip.SteeringConflict;
            if (ours && there && TryNext(spot, HowItEnded(), trip.Failure ?? "no reason given")) return;
            // A trip within the vista's own zone that failed: the stall rule counts these (a take-off that can't start here), the last try of
            // a vista only. The landing on the spot set out (it is a try from where the ordinary trip ended).
            var fromTheTrip = tries.Now == VistaTry.OnPointAfter;
            setOutFailed = !fromTheTrip && there && setOutZone == spot.Territory;
            if (fromTheTrip) Note($"vista {spot.Id}: the landing on the spot failed: {trip.Failure}");
            Done(fromTheTrip && ours ? CantLandOn(spot)
                : route == null && JumpRoutes.NeedsPuzzle(spot.Id) ? PuzzleLeftToYou(spot)
                : trip.Failure ?? L("Could not reach the vista. Use the map to finish on foot."), true);
            return;
        }
        if (!core.Config.Sightseeing.FinishVistas)
        {
            Stop(L($"Near {spot.Name}. Find the vista and use {spot.Emote} when the conditions match."));
            Echo.Print(Status);
            return;
        }
        if (route is { } up && !climbed)
        {
            BeginClimb(spot, up, 0);
            return;
        }
        if (tries.Now == VistaTry.Dive && visit == null && SwimIn(spot)) return;
        Visit(spot);
    }

    /// <summary>
    /// The try under way sets out. The ordinary trip goes to the game's Level point with a little room to stop, never a guessed landing or a
    /// jump; the landings come down strictly inside the area or on the point itself, or not at all.
    /// </summary>
    private void SetOut(Vista spot, bool next = false)
    {
        hadAWay = moved = awaitingMap = false;
        var p = spot.Position;
        var at = new Vector2(p.X, p.Z);
        switch (tries.Now)
        {
            case VistaTry.Dive:
                trip.GoTo(spot.Name, spot.Territory, at, VistaDive.Within(spot.Volume, p), () => p, p.Y, useSavedLanding: false, variedEnd: true);
                break;
            case VistaTry.Inside:
                Note(FormattableString.Invariant($"vista {spot.Id}: landing inside its area at ({spot.Volume.Centre.X:0.0}, {spot.Volume.Centre.Y:0.0}, {spot.Volume.Centre.Z:0.0})"));
                trip.GoTo(spot.Name, spot.Territory, at, LandOnSpotWithin, () => p, p.Y, useSavedLanding: false, landIn: spot.Volume.Area);
                break;
            case VistaTry.OnPoint or VistaTry.OnPointAfter:
                Note($"vista {spot.Id}: landing on the spot itself");
                trip.GoTo(spot.Name, spot.Territory, at, LandOnSpotWithin, () => p, p.Y, useSavedLanding: false, landOnGoal: true);
                break;
            default:
                // After a landing the game refused the mount still hovers over it, often within reach of the point: not there yet.
                trip.GoTo(spot.Name, spot.Territory, at, 5, null, p.Y, useSavedLanding: false, downFirst: next);
                break;
        }
    }

    /// <summary>What the try under way has come to so far, read each frame it runs in the vista's zone.</summary>
    private void FollowTheTry()
    {
        if (!trip.Done) awaitingMap = trip.Current == Travel.State.WaitingForMap;
        if (moved || Services.Objects.LocalPlayer is not { } me) return;
        var inFlight = Services.Condition[ConditionFlag.InFlight];
        if (!hadAWay && trip.Current == Travel.State.Walking && Navigator.Busy && !Navigator.Pathfinding)
            (hadAWay, wayFrom, wayFromTheAir) = (true, me.Position, inFlight);
        moved = hadAWay && (inFlight && !wayFromTheAir || Vector3.Distance(me.Position, wayFrom) > MovedFrom);
    }

    /// <summary>The next way to the vista after this one ended, if there is one left (<see cref="VistaTries"/>); it sets out at once.</summary>
    private bool TryNext(Vista spot, TryEnd end, string why)
    {
        var tried = tries.Now;
        if (!tries.Next(end)) return false;
        Note($"vista {spot.Id}: {tried} ended ({end}): {why}; next: {tries.Now}");
        pressedBefore = visit?.Presses ?? pressedBefore;
        visit = null;
        SetOut(spot, next: true);
        return true;
    }

    /// <summary>A failed trip in the vista's zone: refused by the map before anything moved, for a reason that passes, or on its way.</summary>
    private TryEnd HowItEnded() => VistaTries.Ended(awaitingMap, hadAWay, moved, trip.PassingRefusal, Navigator.Failure is { Retryable: false }, Travel.MayFlyHere());

    /// <summary>A flight of this try ended on the ground in or beside the area, near enough to step in.</summary>
    private bool CameDownBeside(Vista spot) => tries.Now is VistaTry.Inside or VistaTry.OnPoint or VistaTry.OnPointAfter && moved
        && !trip.StoppedByPlayer && !trip.SteeringConflict && !Services.Condition[ConditionFlag.InFlight]
        && Services.Objects.LocalPlayer is { } me && VistaTries.StepsIn(spot.Volume, me.Position);

    /// <summary>
    /// The character is near the vista: with a walk that ends inside it, it walks in rather than mounting for a hop. True while that walk is
    /// still looked for, for a few seconds at most.
    /// </summary>
    private bool AskingForTheWalkIn(Vista spot)
    {
        if (walkIn is not { } walk) return false;
        if (!walk.IsCompleted && DateTime.UtcNow < walkInUntil)
        {
            Status = L($"Working out the way to {spot.Name}");
            return true;
        }
        walkIn = null;
        var ends = walk.IsCompletedSuccessfully && walk.Result.Count > 0 && spot.Volume.Contains(walk.Result[^1]);
        Note($"vista {spot.Id}: near it already, {(ends ? "and a walk ends inside: walking in" : "but no walk was found that ends inside")}");
        if (ends) tries = new(dives: false, lands: true, walksIn: true);
        return false;
    }

    /// <summary>
    /// The last yalms of a dive, while the mount can still swim them: Travel counts a point in view as reached up to three yalms under the
    /// character, which is outside the smallest spots. True while it swims; false once inside, or when it can't get nearer.
    /// </summary>
    private bool SwimIn(Vista spot)
    {
        if (Services.Objects.LocalPlayer is not { } me) return false;
        var c = Services.Condition;
        switch (swim.Next(Navigator.Busy, Navigator.Failure is { ByPlayer: true }, Services.ClientState.TerritoryType == spot.Territory
                    && c[ConditionFlag.Diving] && c[ConditionFlag.Mounted] && !spot.Volume.Contains(me.Position)))
        {
            case SwimDo.Go:
                var started = Navigator.MoveCloseTo(spot.Position, fly: true, VistaVolume.NearestStop, variedWithin: VistaDive.Within(spot.Volume, spot.Position));
                Note($"vista {spot.Id}: swimming the last {Vector3.Distance(me.Position, spot.Position):0.0} yalms into the spot (started {started})");
                return true;
            case SwimDo.Wait:
                return true;
            case SwimDo.Stopped:
                Stop(L($"Stopped by you: {Navigator.Failure?.Text}"), true);
                return true;
            default:
                return false;
        }
    }

    private static double Seconds => Clock.Elapsed.TotalSeconds;

    /// <summary>
    /// Before travelling: already in the vista's spot (the visit does the rest), or already standing on the route (a trip started
    /// part of the way up) climbs on from there. Never from a ledge it merely stands near.
    /// </summary>
    private bool OnTheWayUp(Vista spot, JumpRoute r)
    {
        if (Services.ClientState.TerritoryType != spot.Territory || Services.Objects.LocalPlayer is not { } me) return false;
        if (spot.Volume.Contains(me.Position))
        {
            climbed = true;
            return false;
        }
        var leg = JumpClimb.StandingLeg(r, ground, me.Position, JumpBody.Airborne());
        if (leg > 0)
        {
            BeginClimb(spot, r, leg);
            return true;
        }
        // Up on a roof by the route but on none of its legs: never ground travel from there, the climb finds its own way back.
        var c = Services.Condition;
        var onFoot = !c[ConditionFlag.Mounted] && !c[ConditionFlag.InFlight] && !JumpBody.Airborne();
        if (leg < 0 && paused == null && onFoot && JumpClimb.OnRoof(r, me.Position))
        {
            climb = new JumpClimb(r, ground, spot.Volume.Stand(spot.Position));
            climb.StartFromRoof(Seconds);
            ExtendForClimb();
            Note($"vista {spot.Id}: starting on a roof by the jump route; walking back onto it");
            return true;
        }
        return false;
    }

    private void ExtendForClimb()
    {
        // The climb has its own bound; the trip's limit must not run out on a roof.
        var until = DateTime.UtcNow + JumpClimb.Limit + TimeSpan.FromMinutes(3);
        if (until > deadline) deadline = until;
    }

    private void BeginClimb(Vista spot, JumpRoute r, int leg)
    {
        if (paused is { } waiting)
        {
            climb = waiting;
            paused = null;
            climb.ResumeAfterTravel(leg, Seconds);
        }
        else
        {
            climb = new JumpClimb(r, ground, spot.Volume.Stand(spot.Position));
            climb.Start(leg, Seconds);
        }
        ExtendForClimb();
        Note($"vista {spot.Id}: climbing the jump route from leg {climb.Leg + 1}/{r.Length}");
    }

    /// <summary>
    /// The game has the character in something else: a cutscene, a talk with an NPC or an event, a loading screen, or a busy
    /// state (<see cref="GameState.ItemUseBlocker"/>; a cast or the lock after one are not, Jump causes those).
    /// </summary>
    private static bool ClimbBusy
    {
        get
        {
            var c = Services.Condition;
            return c[ConditionFlag.WatchingCutscene] || c[ConditionFlag.WatchingCutscene78]
                || GameState.ItemUseBlocker() is ItemBusy.Scene or ItemBusy.Loading or ItemBusy.Event or ItemBusy.Occupied or ItemBusy.Crafting or ItemBusy.Gathering;
        }
    }

    /// <summary>A frame of the climb: everything read fresh; the drive is asked for every frame until the climb ends.</summary>
    private void Climb(Vista spot)
    {
        if (Services.Objects.LocalPlayer is not { } me || climb == null) return;
        if (Services.ClientState.TerritoryType != spot.Territory)
        {
            Stop(L($"You left {spot.Name}. Start the trip again when you want to record it."), true);
            return;
        }
        if (ClimbBusy)
        {
            Stop(L($"The game got busy (a cutscene, a talk or a loading screen), so the climb to {spot.Name} stopped."), true);
            return;
        }
        var c = Services.Condition;
        // The climb itself never casts (Jump and getting off the mount have no cast): a cast is the player's (a mount, Return, Teleport).
        if (c[ConditionFlag.Casting] || c[ConditionFlag.Casting87] || me.IsCasting)
        {
            Stop(L($"You started casting, so the climb to {spot.Name} stopped."), true);
            return;
        }
        var order = climb.Next(new JumpSeen(me.Position, JumpBody.Airborne(), Seconds, c[ConditionFlag.Mounted] || c[ConditionFlag.InFlight],
            JumpBody.SpeedBuff(), spot.Volume.Contains(me.Position), me.Rotation));
        // Asked every frame, also between steps (held still), so the player's own movement is noticed until the climb ends.
        if (!climb.Finished && !Navigator.Drive(order.Heading, order.Move == JumpMove.Walk, move: order.Move != JumpMove.None))
        {
            var (why, vistaOnly) = DriveRefused(spot);
            // A missed moment ends only this vista (a tour goes on); the player's input, a stop or a broken override end the trip.
            if (vistaOnly) Done(why, true);
            else Stop(why, true);
            return;
        }
        if (order.Dismount) Travel.GetOff();
        // Facing and Jump only once this frame's drive is held: the navigator refuses them otherwise.
        if (order.Face) Navigator.Face(order.Heading);
        if (order.PressJump) climb.Pressed(Navigator.Jump());
        while (climb.TakeLine() is { } line) Note($"vista {spot.Id}: {line}");
        if (climb.TakeSlowWarning())
            Echo.Print(L("Jumps are timed to whole frames: below about 40 frames a second they miss more often. A higher frame rate, or no frame limit while climbing, helps."));
        Status = L($"Climbing to {spot.Name}: step {Math.Min(climb.Leg + 1, climb.Route.Length)} of {climb.Route.Length}");
        if (!climb.Finished) return;
        Navigator.Release();
        switch (climb.End)
        {
            case JumpEnd.Top:
                climbed = true;
                climb = null;
                break;
            case JumpEnd.NeedsEntrance:
                // Back at street level with no way onto the route: the trip takes the character to the entrance, once.
                paused = climb;
                climb = null;
                trip.Cancel();
                Status = L($"Going back to the start of the climb to {spot.Name}");
                break;
            case JumpEnd.LegFailed or JumpEnd.TooManyMisses:
                Done(L($"Missed a jump on the climb to {spot.Name} too often. Finish the climb yourself and use {spot.Emote} at the top."), true);
                break;
            case JumpEnd.CantDismount:
                Done(L($"Couldn't get off the mount at {spot.Name}. Land, then start the trip again."), true);
                break;
            case JumpEnd.TookTooLong:
                Done(L($"The climb to {spot.Name} took too long. Finish it yourself and use {spot.Emote} at the top."), true);
                break;
            case JumpEnd.IntoFailed:
                // Never a walk from the street after a fall: the visit would take the character anywhere.
                Done(L($"Couldn't step from the top of the climb into the spot for {spot.Name}. Stand right at the vista and use {spot.Emote} yourself."), true);
                break;
            case JumpEnd.Mounted:
                Stop(L($"You got on a mount, so the climb to {spot.Name} stopped."), true);
                break;
            default:
                Done(L($"Couldn't get back onto the climb to {spot.Name}. Get down to the street or back onto the way up, then start the trip again."), true);
                break;
        }
    }

    /// <summary>Why the navigator refused this frame's drive, in the player's words: their own input is told apart from everything else.</summary>
    private static (string Why, bool VistaOnly) DriveRefused(Vista spot) => Navigator.DriveStopped switch
    {
        DriveStop.Player => (L($"You moved, turned or jumped, so the climb to {spot.Name} stopped."), false),
        DriveStop.Other => (L($"Something else moved the character (another plugin?), so the climb to {spot.Name} stopped."), false),
        DriveStop.Trip => (L($"Another trip took over the movement, so the climb to {spot.Name} stopped."), false),
        DriveStop.Stopped => (L($"The climb to {spot.Name} was stopped."), false),
        DriveStop.Lapsed => (L($"The climb to {spot.Name} lost a moment (the game was busy or loading), so it stopped."), true),
        // Refused with no drive of its own yet: a trip of the navigator's was still running.
        DriveStop.None when Navigator.Busy => (L($"Another trip took over the movement, so the climb to {spot.Name} stopped."), false),
        _ => (Navigator.CantMove ?? L($"Provenance couldn't move the character, so the climb to {spot.Name} stopped."), false),
    };

    private string PuzzleLeftToYou(Vista spot) => !JumpRoutes.ClimbReady
        ? L($"{spot.Name} sits at the top of a jump puzzle. Climb up yourself, then use {spot.Emote} in the spot.")
        : JumpRoutes.For(spot.Id) == null
            ? L($"{spot.Name} needs a jump puzzle Provenance has no route for. Climb up yourself and use {spot.Emote} in the spot.")
            : L($"{spot.Name} sits at the top of a jump puzzle. Climb up yourself (or turn on climbing jump puzzles), then use {spot.Emote}.");

    /// <summary>The last steps, once the trip has arrived: everything is read fresh each frame.</summary>
    private void Visit(Vista spot)
    {
        if (Services.Objects.LocalPlayer is not { } me) return;
        if (visit == null)
        {
            visit = new VistaVisit(Seat.IsSeatEmote(spot.EmoteId), pressedBefore);
            row = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Adventure>().GetRow(spot.Id);
            still = me.Position;
            movedAt = DateTime.UtcNow;
            Note($"vista {spot.Id}: arrived {Vector3.Distance(me.Position, spot.Position):0.0} yalms from the Level point; emote {spot.EmoteId}");
            // The trip ended on the nearest floor the ground map has, far from the spot: it stands on a ledge or beam the map lacks
            // (Loth ast Gnath, high over the ground). Getting off in the air beside such a narrow ledge would drop the character.
            if (Services.ClientState.TerritoryType == spot.Territory && (route is null || !climbed)
                && Vector3.Distance(me.Position, spot.Position) > OffMapAfter && MathF.Abs(me.Position.Y - spot.Position.Y) > Landing.MaxHeightOff)
            {
                if (TryNext(spot, TryEnd.CantStand, "ended on other ground")) return;
                Done(VistaDive.UnderWater(spot.Id)
                    ? L($"{spot.Name} is under water, and Provenance didn't get down to it. Dive down yourself and use {spot.Emote}.")
                    : L($"{spot.Name} stands on a ledge Provenance's ground map doesn't have. Get onto it yourself and use {spot.Emote}."), true);
                return;
            }
            WaitForWindow(spot);
        }
        // A teleport or a door while waiting: the vista's coordinates mean nothing in another zone.
        if (Services.ClientState.TerritoryType != spot.Territory || Vector3.Distance(me.Position, spot.Position) > 30 && !spot.Volume.Contains(me.Position)
            && (route is not { } r || !climbed || Vector3.Distance(me.Position, r.Top) > 30))
        {
            Stop(L($"You left {spot.Name}. Start the trip again when you want to record it."), true);
            return;
        }
        var c = Services.Condition;
        var block = GameState.ItemUseBlocker();
        // Still over a quarter second, not per frame: at a high frame rate a slow drift moves very little each frame.
        if (Vector3.Distance(me.Position, still) > 0.05f)
        {
            still = me.Position;
            movedAt = DateTime.UtcNow;
        }
        var moved = DateTime.UtcNow - movedAt < TimeSpan.FromMilliseconds(250);
        var seen = new VisitSeen(
            Recorded: Services.Unlocks.IsAdventureComplete(row!.Value),
            Inside: spot.Volume.Contains(me.Position),
            Mounted: c[ConditionFlag.Mounted] || c[ConditionFlag.InFlight],
            Still: !moved && !c[ConditionFlag.Jumping] && block is not (ItemBusy.Casting or ItemBusy.ActionLock),
            Busy: Scene.Busy || block is ItemBusy.Scene or ItemBusy.Loading or ItemBusy.Event or ItemBusy.Occupied,
            WindowOpen: wasOpen,
            EmoteUsable: VistaEmote.Usable(spot.EmoteId),
            Walking: Navigator.Busy,
            Seated: Seat.Current() != null);
        switch (visit.Next(seen, DateTime.UtcNow))
        {
            case VisitDo.Walk:
                WalkInto(spot, spot.Volume.Stand(spot.Position), me.Position);
                break;
            case VisitDo.StepCloser:
                // The second try stands in the middle, as far from every edge as the spot allows.
                WalkInto(spot, spot.Volume.Middle(spot.Position.Y), me.Position);
                break;
            case VisitDo.Dismount:
                Travel.GetOff();
                break;
            case VisitDo.Emote:
                if (Seat.IsSeatEmote(spot.EmoteId)) Seat.KeepOwnPose(VistaVisit.RecordWait + TimeSpan.FromSeconds(4));
                var taken = VistaEmote.Use(spot.EmoteId);
                if (!taken) Note($"vista {spot.Id}: the game didn't take emote {spot.EmoteId} (locked for this character?)");
                Note($"vista {spot.Id}: emote {spot.EmoteId} press {visit.Presses} (taken {taken}); margins {spot.Volume.HorizontalMargin(me.Position):0.00} across, "
                    + $"{spot.Volume.VerticalMargin(me.Position):0.00} up; {Vector3.Distance(me.Position, spot.Position):0.00} yalms from the Level point");
                Status = L($"Using {spot.Emote} at {spot.Name}");
                break;
            case VisitDo.StandUp:
                if (Seat.Current() is { } pose) Seat.StandUp(pose, 1);
                break;
            default:
                if (!visit.Finished) Status = !seen.Inside ? L($"Stepping into the spot for {spot.Name}")
                    : !seen.WindowOpen ? L($"At {spot.Name}: waiting for the time and weather to match")
                    : L($"At {spot.Name}: getting ready for {spot.Emote}");
                break;
        }
        if (!visit.Finished) return;
        var end = visit.End;
        Note($"vista {spot.Id}: visit ended {end} after {visit.Presses} presses"
            + (end is VisitEnd.CantStand && Navigator.Failure is { } failure ? $"; the last walk: {failure.Text}" : ""));
        if (tries.AfterVisit(end, visit.Presses) is { } tried && TryNext(spot, tried, $"the visit ended {end}")) return;
        switch (end)
        {
            case VisitEnd.Recorded:
                Done(L($"{spot.Name} is recorded in the Sightseeing Log."), false);
                break;
            case VisitEnd.CantStand when route == null && JumpRoutes.NeedsPuzzle(spot.Id):
                Done(PuzzleLeftToYou(spot), true);
                break;
            case VisitEnd.CantStand:
                Done(L($"Couldn't step into the spot for {spot.Name}. Finish it yourself: stand right at the vista and use {spot.Emote}."), true);
                break;
            case VisitEnd.CantDismount:
                Done(L($"Couldn't get off the mount at {spot.Name}. Land, then use {spot.Emote} yourself."), true);
                break;
            case VisitEnd.EmoteRefused:
                Done(L($"The game didn't let you use {spot.Emote} here. Finish {spot.Name} yourself."), true);
                break;
            default:
                Done(L($"{spot.Emote} wasn't recorded at {spot.Name}. Try it yourself a step closer to the vista."), true);
                break;
        }
    }

    private static string CantLandOn(Vista spot)
        => L($"Provenance couldn't land on the ledge {spot.Name} stands on. Get onto it yourself and use {spot.Emote}.");

    /// <summary>The landing on the spot ends this near its Level point (inside a plank about two yalms wide).</summary>
    private const float LandOnSpotWithin = Core.Logic.Nav.Move.Trip.LandOnGoalNear;

    /// <summary>A try has moved the character once it is this far from where its way began, in yalms.</summary>
    private const float MovedFrom = 3f;

    /// <summary>Arriving farther than this from the Level point, and well above or below it, the trip ended on other ground than the spot's.</summary>
    private const float OffMapAfter = 30f;

    /// <summary>On foot from where the trip ended: the volume is often under a yalm across, so the end is precise.</summary>
    private void WalkInto(Vista spot, Vector3 stand, Vector3 from)
    {
        var range = spot.Volume.WalkRange(stand);
        var started = Navigator.MoveCloseTo(stand, fly: false, range, mayMount: false, preciseEnd: true);
        Note($"vista {spot.Id}: walk to the stand ({Vector3.Distance(from, stand):0.00} yalms, within {range:0.00}; started {started}"
            + (!started && Navigator.Failure is { } failure ? $": {failure.Text})" : ")"));
    }

    /// <summary>
    /// The trip now waits on the spot: a start allowed for a window that opens within the trip limit gets until that window
    /// has opened, plus time for the emote, instead of running out just before it.
    /// </summary>
    private void WaitForWindow(Vista spot)
    {
        if (wasOpen || core.Plans.Catalog is not { } catalog) return;
        var now = DateTimeOffset.FromUnixTimeSeconds(GameState.ServerTime());
        if (spot.Window.Next(catalog.Gather.WeatherTable(spot.Territory), now) is not { } opens
            || opens - now > VistaEntry.TripLimit(core.Config.Security.MaxRunMinutes)) return;
        var until = DateTime.UtcNow + (opens - now) + TimeSpan.FromMinutes(2);
        if (until > deadline) deadline = until;
    }

    /// <summary>
    /// One vista's end. On a single trip it ends the trip; on a tour it is told in chat and the tour sets out for the next vista,
    /// or ends with a summary when none is left.
    /// </summary>
    private void Done(string reason, bool problem)
    {
        if (tour == null)
        {
            Stop(reason, problem);
            if (!problem) Echo.Print(Status);
            return;
        }
        if (problem) tourSkipped++;
        else tourRecorded++;
        log.Add(reason, problem);
        Note($"tour: {(problem ? "skipped" : "recorded")} vista {target?.Id}");
        if (problem) Services.Chat.PrintError("[Provenance] " + reason);
        else Echo.Print(reason);
        EndVista();
        var failedToSetOut = setOutFailed;
        setOutFailed = false;
        if (Services.Objects.LocalPlayer is not { } me) stall.Reset();
        else if (stall.Ended(setOutFrom, setOutZone, me.Position, Services.ClientState.TerritoryType, failedToSetOut))
        {
            Note("tour: stopped, vistas failed one after another without the character moving");
            Stop(L($"The sightseeing tour stopped: {tourRecorded} recorded, {tourSkipped} skipped. The character couldn't set out from here; move to open ground and start the tour again."), true);
            return;
        }
        // An emote, a dismount or the last walk can still hold the character for a moment: the next vista waits for it, bounded.
        between = DateTime.UtcNow + BetweenWait;
        Status = L("Tour: choosing the next vista");
    }

    private void BetweenVistas(DateTime until)
    {
        var blocked = !Services.ClientState.IsLoggedIn || Services.PlayerState.ContentId != character ? L("The character changed or logged out.") : NotFree();
        if (blocked != null && DateTime.UtcNow < until) return;
        between = null;
        if (blocked == null && NextOfTour() is { } next)
        {
            Begin(next);
            return;
        }
        var summary = L($"The sightseeing tour is over: {tourRecorded} recorded, {tourSkipped} skipped.");
        Stop(blocked == null ? VistaTour.WithPuzzles(summary, journal.Fresh()?.Entries ?? [], LeftToPlayer) : summary + " " + blocked, blocked != null);
        if (blocked == null) Echo.Print(Status);
    }

    /// <summary>Lets go of everything one vista held: its travel, the climb's drive and the visit's own walk.</summary>
    private void EndVista()
    {
        trip.Cancel();
        // The climb's drive is let go on every way out.
        if (climb != null || paused != null) Navigator.Release();
        climb = paused = null;
        // The visit's own walk and a dive's last swim belong to this trip, also when it ended while they still ran.
        if ((visit != null || swim.UnderWay) && Navigator.Busy) Navigator.Stop();
        swim = new();
        visit = null;
        walkIn = null;
        target = null;
    }

    public void Stop(string? reason = null, bool problem = false, bool now = false)
    {
        core.HandInSkipper.End();
        // A tour's end comes between two vistas, when none is under way.
        if (!Active && tour == null) return;
        unlock.Stop();
        TakeReturn();
        EndVista();
        tour = null;
        between = null;
        Status = reason ?? L("Stopped.");
        Failed = problem;
        log.Add(Status, problem);
        Note(Status);
        if (problem) Services.Chat.PrintError("[Provenance] " + Status);
    }

    public void Note(string text) => DebugLog.Write(Name, text);
    public void Unload()
    {
        Stop();
        // Nothing ticks after an unload: a class that still differs from the run's start is the player's to put back.
        if (returning is { } r)
        {
            returning = null;
            if (Services.ClientState.IsLoggedIn && Services.PlayerState.IsLoaded && GameState.CurrentJob != r.Job) TellReturn(r);
        }
    }
}
