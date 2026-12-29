using System;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Maps;
using Provenance.Core.Logic.Nav.Move;
using Provenance.Core.Logic.SavedPlaces;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Workers;

/// <summary>
/// Trips the run makes for you: after a finished order, back to where it started or to the nearest place ticked for
/// it; and before crafting, to a place (an inn room through its innkeeper, a house or apartment through its door, a
/// spot out in the world, a spot by an aetheryte). Ticked on the framework thread.
/// </summary>
internal sealed unsafe class Homecoming
{
    private enum Step { Idle, Travel, Talk, Teleport, Arriving, Next, FindDoor, Door, Entering, YardFloor, YardWalk, Done, Failed }

    /// <summary>What a finished walk leads to.</summary>
    private enum Then { Done, Talk, Door, FindDoor, Yard }

    /// <summary>Legs of a trip to a place before it counts as going round in circles.</summary>
    private const int MaxLegs = 6;
    /// <summary>Teleports asked for whose cast never started, before the trip gives up.</summary>
    private const int MaxTeleportTries = 3;

    private readonly CoreContext core;
    private readonly Action<string, bool> log;
    private readonly Travel travel = new();
    private Step step = Step.Idle;
    private Step noted = Step.Idle;
    private Then then;
    private GameCatalog.Inn? inn;
    private Teleporter.Destination? home;
    private TeleportTicket? ticket;
    private SavedPlace? spot;
    private bool allowLocalTeleport = true;
    /// <summary>The trip may end anywhere inside a house, apartment or inn room when the walk to its saved point fails.</summary>
    private bool insideIsEnough = true;
    private bool teleported;
    /// <summary>The walk to the house or apartment without a teleport led to no door: teleport there instead.</summary>
    private bool walkFailed;
    /// <summary>How long the door may take to show at the plot's entrance, before the teleport.</summary>
    private static readonly TimeSpan DoorShowsWithin = TimeSpan.FromSeconds(3);
    /// <summary>How long the door may take to show once the area has loaded.</summary>
    private static readonly TimeSpan DoorAfterLoading = TimeSpan.FromSeconds(15);
    private int legs;
    /// <summary>Where the last walk ends: somewhere within the place's radius of its point, and how close to get to that.</summary>
    private Vector2 spotTarget;
    private Vector3? exactSpot;
    private float spotWithin = 1.5f;
    private Vector3 yardFloor;
    private long yardRevision;
    private int yardChanges;
    private DateTime? yardCheckBy;
    private DateTime loadingSince;
    private static readonly Random Chance = new();
    private uint arriveIn;
    private uint? arrivalLoad;
    private DateTime deadline;
    private readonly Logic.Run.ReadyWait wait = new();
    private int tries;
    private int teleportTries;
    /// <summary>When the trip last clicked a door, an innkeeper or a menu entry: a question soon after is the answer to that.</summary>
    private DateTime clickedAt;
    /// <summary>Since when a Yes/No the trip didn't open has stood in the way.</summary>
    private DateTime foreignSince;
    /// <summary>The door's own question was up with Yes greyed out when last looked at.</summary>
    private bool yesHeld;
    /// <summary>A question this soon after the trip's own click came from it.</summary>
    private static readonly TimeSpan OwnQuestionWithin = TimeSpan.FromSeconds(5);
    /// <summary>How long a window the trip didn't open may stand in the way before the trip stops.</summary>
    private static readonly TimeSpan ForeignWait = TimeSpan.FromSeconds(15);
    /// <summary>
    /// How long the innkeeper or the door may take: room for the talk guard's two steps to a better spot (up to
    /// <see cref="Logic.Run.TalkTries.StepPatience"/> each) and the clicks between them.
    /// </summary>
    private static readonly TimeSpan EntryWait = TimeSpan.FromSeconds(30);
    /// <summary>Whether the place still wants the trip (still in the list, still ticked for it); checked every tick.</summary>
    private Func<SavedPlace, bool>? stillWanted;

    public Homecoming(CoreContext core, Action<string, bool> log)
    {
        this.core = core;
        this.log = log;
    }

    public string Status { get; private set; } = "";
    public string? Failure { get; private set; }
    public bool Finished => step is Step.Done or Step.Failed;
    /// <summary>The trip ended because another plugin moved the character.</summary>
    public bool SteeredAway => step == Step.Failed && travel.SteeringConflict;

    /// <summary>The trip ended because its place was removed or unticked on the way: choose again.</summary>
    public bool Dropped { get; private set; }
    public bool MissedFloor { get; private set; }
    public bool FloorCheckTimedOut { get; private set; }
    /// <summary>The destination itself is inaccessible. General failures and player interruptions leave this false.</summary>
    public bool PlaceUnavailable { get; private set; }

    /// <summary>What stopping the trip couldn't undo ("The teleport was already under way."); empty when nothing.</summary>
    public string CancelNote { get; private set; } = "";

    private void Reset()
    {
        StopYardWalk();
        travel.Cancel();
        Failure = null;
        inn = null;
        home = null;
        spot = null;
        allowLocalTeleport = true;
        teleported = walkFailed = false;
        legs = 0;
        tries = 0;
        teleportTries = 0;
        yardChanges = 0;
        yardCheckBy = null;
        loadingSince = default;
        clickedAt = default;
        foreignSince = default;
        yesHeld = false;
        stillWanted = null;
        FloorCheckTimedOut = MissedFloor = Dropped = PlaceUnavailable = false;
        CancelNote = "";
        wait.Clear();
    }

    /// <summary>
    /// Starts the trip after an order. False when there is nowhere to go (Stay, no place ticked "Go here when a run
    /// ends" that can be reached, or already there).
    /// </summary>
    public bool Begin(AfterOrderSettings settings, (uint Territory, Vector3 Position)? start)
    {
        Reset();
        noted = Step.Idle;
        DebugLog.Write("travel", $"trip back after the order: {settings.Place}");
        var catalog = core.Plans.Catalog!;
        var territories = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>();
        switch (settings.Place)
        {
            case AfterOrderPlace.WhereStarted when start is { } s:
                // Started in an inn room: go back into that inn.
                if (territories.GetRowOrDefault(s.Territory)?.TerritoryIntendedUse.RowId == 2)
                {
                    inn = catalog.Inns.FirstOrDefault(i => i.RoomTerritory == s.Territory);
                    if (inn == null) return false;
                    StartInn();
                    return true;
                }
                if (!Teleporter.CanReach(s.Territory))
                {
                    log(L("The run started somewhere it can't travel back to (a house or a duty); staying here."), true);
                    return false;
                }
                // Every ward of a district shares its zone, and the only way in may be your own estate's ward: walking to the
                // start's spot there would end in the wrong ward.
                if (territories.GetRowOrDefault(s.Territory)?.TerritoryIntendedUse.RowId == SafeZones.HousingDistrict
                    && Services.ClientState.TerritoryType != s.Territory)
                {
                    log(L("The run started in a housing ward it can't find its way back to; staying here."), true);
                    return false;
                }
                Walk(L("where the run started"), s.Territory, new Vector2(s.Position.X, s.Position.Z), 4f, Then.Done, height: s.Position.Y);
                return true;

            case AfterOrderPlace.SavedPlace:
                var (place, there) = PlaceChooser.ForAfterRun(core);
                if (there) { log(L("Already at a place ticked \"Go here when a run ends\"; staying here."), false); return false; }
                if (place == null)
                {
                    log(core.Config.Places.List.Any(p => p.AfterRun)
                        ? L("None of the places ticked \"Go here when a run ends\" can be reached from here; staying here.")
                        : L("No place is ticked \"Go here when a run ends\" on the Places page; staying here."), true);
                    return false;
                }
                return BeginSpot(place, p => p.AfterRun);

            // Inn, Home and CraftingSpot are from before the Places page: they behave as Stay until "A saved place" is picked.
            default:
                return false;
        }
    }

    /// <summary>
    /// Starts the trip to a place. False when already there. A failure shows in <see cref="Failure"/> once
    /// <see cref="Finished"/>. The walk ends somewhere within the place's radius of its point, not on the same spot every time.
    /// </summary>
    /// <param name="ticked">What the place has to stay ticked for ("Craft here", "Go here when a run ends"): removed or
    /// unticked on the way, the trip ends with <see cref="Dropped"/>. Null: only that it stays in the list.</param>
    /// <param name="insideIsEnough">
    /// Inside the right house, apartment or inn room, a failed walk to the saved point ends the trip there (<see cref="SavedPlace.InsideIsEnough"/>);
    /// false for a trip that checks the spot itself (the Places page's "Go").
    /// </param>
    /// <param name="requireFloor">For a pinned crafting place, walk to its recorded floor, even if another floor overlaps.</param>
    public bool BeginSpot(SavedPlace s, Func<SavedPlace, bool>? ticked = null, bool allowLocalTeleport = true,
        bool insideIsEnough = true, bool requireFloor = false)
    {
        Reset();
        noted = Step.Idle;
        DebugLog.Write("travel", "trip to a place: " + PlaceWords.Trace(s));
        var world = s.IsHome || s.InHousingWard ? PlaceReach.EstateWorld(s) : 0;
        if (world != 0 && Services.Objects.LocalPlayer?.CurrentWorld.RowId != world)
        {
            Unavailable(L("That ward's world isn't your current world."));
            return true;
        }
        var atPlace = PlaceReach.AtPlace(core, s, requireFloor, out var searchDeadline);
        if (atPlace == true) return false;
        if (requireFloor && atPlace == null)
            yardCheckBy = YardSpot.CheckDeadline(DateTime.UtcNow, null, searchDeadline);
        spot = s;
        this.allowLocalTeleport = allowLocalTeleport;
        this.insideIsEnough = insideIsEnough;
        stillWanted = p => PlaceChooser.StillWanted(core, p, ticked ?? (_ => true));
        exactSpot = requireFloor && s.HasPoint ? new Vector3(s.X, s.Y, s.Z) : null;
        if (s.Id == 0 || exactSpot != null)
        {
            // Come close to the crystal, or aim directly at a pinned point on the correct floor.
            spotTarget = new Vector2(s.X, s.Z);
            spotWithin = exactSpot == null ? s.Radius : Math.Min(1f, s.Radius);
        }
        else
        {
            // A saved place: somewhere within its radius, half of it off the point and half of it as the stopping distance.
            var half = Math.Max(0.75f, s.Radius / 2);
            var angle = Chance.NextDouble() * Math.PI * 2;
            var off = (float)(Chance.NextDouble() * half);
            spotTarget = new Vector2(s.X + off * (float)Math.Cos(angle), s.Z + off * (float)Math.Sin(angle));
            spotWithin = half;
        }
        NextLeg();
        return true;
    }

    /// <summary>
    /// The next leg toward the place, from wherever the character is now: a walk when it's already in the right zone
    /// (and house); else the inn, the estate's door, or a teleport to the estate first. Inside an inn room or house
    /// without a point, that's it.
    /// </summary>
    private void NextLeg()
    {
        var s = spot!;
        var outInWard = s.InHousingWard;
        var inside = exactSpot != null && outInWard ? PlaceReach.CheckWard(s) : PlaceReach.InPlace(s);
        if (inside is not { } inPlace)
        {
            step = Step.Next;
            Status = L("Checking the ground around the saved spot");
            WaitForFloor(null);
            return;
        }
        if (++legs > MaxLegs) { Fail(L("Couldn't get there: every way in led somewhere else.")); return; }
        if (!inPlace) yardCheckBy = null;
        if (inPlace && !s.HasPoint) { Done(L($"At {PlaceWords.Describe(s)}.")); return; }
        if (inPlace && PlaceReach.Furnished(s))
        {
            if (PlaceReach.WardHere() is { } visit && core.Mover.OtherWardDivision(visit.Territory, visit.Division, new(s.X, s.Y, s.Z)) is { } shard)
                Walk(L("the other half of the ward"), visit.Territory, new(shard.X, shard.Z), 3, Then.Yard, () => shard);
            else WaitForYard();
            return;
        }
        if (inPlace || (s.Kind == PlaceKind.Spot && !outInWard))
        {
            if (!inPlace && !Teleporter.CanReach(s.Territory)) { Fail(L("No unlocked aetheryte leads there any more.")); return; }
            Walk(PlaceWords.Describe(s), outInWard ? s.District : inPlace && s.IsHome ? Services.ClientState.TerritoryType : s.Territory,
                spotTarget, spotWithin, Then.Done, exactSpot != null ? () => exactSpot : null);
            return;
        }
        switch (s.Kind)
        {
            case PlaceKind.InnRoom:
                inn = PlaceReach.InnOf(s, core.Plans.Catalog);
                if (inn == null) { Fail(L("The inn of the saved room isn't known.")); return; }
                StartInn();
                return;

            default:
                // A house or an apartment: through its door, from outside in its ward; else teleport there first. Out in
                // a housing ward: the estate's teleport lands in the ward, and the walk follows.
                if (outInWard && teleported) { Fail(L("The teleport didn't land in the spot's ward.")); return; }
                home = PlaceCapture.EstateOf(s, Teleporter.Homes());
                if (home == null) { Unavailable(PlaceCapture.MissingEstate(s)); return; }
                var (way, at) = outInWard ? (WayIn.Teleport, null) : PlaceDoors.NextWayIn(s, teleported, walkFailed, home);
                if (at is { } entrance)
                {
                    var inSight = way == WayIn.Door;
                    Walk(L("the entrance"), s.District, new Vector2(entrance.X, entrance.Z), 2.5f, inSight ? Then.Door : Then.FindDoor,
                        () => PlaceDoors.EntranceFromHere(s, teleported, home)?.Position, inSight ? null : entrance.Y);
                    return;
                }
                if (way == WayIn.WaitForDoor)
                {
                    // Landed at the estate, but no door in sight yet: they appear once the area has loaded.
                    step = Step.FindDoor;
                    deadline = DateTime.UtcNow + DoorAfterLoading;
                    return;
                }
                if (!outInWard && Services.ClientState.TerritoryType == s.District)
                    DebugLog.Write("travel", $"trip back: in the home's district already, teleporting all the same: in its ward {PlaceReach.OutsideInWard(s, home)}, "
                        + $"plot entrance at {PlaceDoors.PlotEntrance(s, home)?.ToString() ?? "unknown"}, character at {Services.Objects.LocalPlayer?.Position}, walk failed {walkFailed}");
                teleported = true;
                arriveIn = home.TerritoryId;
                step = Step.Teleport;
                deadline = DateTime.UtcNow.AddSeconds(30);
                return;
        }
    }

    /// <param name="height">The spot's height, when it's known: the walk then ends on that floor (<see cref="Travel.GoTo"/>).</param>
    private void Walk(string what, uint territory, Vector2 xz, float within, Then next, Func<Vector3?>? exact = null, float? height = null)
    {
        var estateWalk = next is Then.Door or Then.FindDoor || (next == Then.Done && spot?.IsHome == true);
        var wardWalk = spot?.InHousingWard == true;
        travel.OnFoot = estateWalk;
        travel.AllowInZoneTeleport = allowLocalTeleport && !estateWalk && !wardWalk;
        travel.GoTo(what, territory, xz, within, exact, height, useAethernet: allowLocalTeleport && !estateWalk, useSavedLanding: !estateWalk && !wardWalk,
            // The innkeeper's, and the plot entrance's (it can be off the ground there); a saved spot's height is the player's own.
            heightFromTable: next is Then.Talk or Then.FindDoor);
        arrivalLoad = null;
        then = next;
        step = Step.Travel;
    }

    /// <summary>The character is certainly out of the home's ward; a ward the game hasn't answered yet doesn't count.</summary>
    private bool LeftWard => Services.Objects.LocalPlayer != null && PlaceReach.CheckWard(spot!, home) == false;

    /// <summary>The walk to the home from nearby led to no door: the next leg teleports there, as from anywhere else.</summary>
    private void WalkFailed(string why)
    {
        DebugLog.Write("travel", $"trip back: walking home without a teleport failed ({why}); teleporting instead");
        travel.Cancel();
        walkFailed = true;
        legs = 0; // happens once a trip: the way by teleport gets its full count
        step = Step.Next;
    }

    private void StartInn()
    {
        var i = inn!;
        arriveIn = i.RoomTerritory;
        Walk(L($"{i.NpcName} in {i.City}"), i.TerritoryId, i.Position, 3.5f, Then.Talk,
            () => Interact.Nearest(ObjectKind.EventNpc, i.Is)?.Position, i.Height);
    }

    /// <summary>
    /// Stops the trip: the walk, and a teleport cast the trip started (as the game's own cancel does). Past the cast, in
    /// the loading screen, the teleport can't be undone: <see cref="CancelNote"/> says so.
    /// </summary>
    public void Cancel()
    {
        var busy = !Finished && step != Step.Idle;
        StopYardWalk();
        if (step is Step.Talk or Step.Door) Interact.StopApproach();
        var loading = Services.Condition[ConditionFlag.BetweenAreas] || Services.Condition[ConditionFlag.BetweenAreas51];
        var teleporting = step == Step.Arriving || travel.TeleportUnderWay;
        travel.Cancel();
        // While it only walks, no cast of the trip's is left to come: one under way, or begun after the stop, is the player's own.
        if (busy && !loading && teleporting) Teleporter.CancelCast();
        CancelNote = busy && loading ? L("The teleport was already under way.") : "";
        if (!Finished) step = Step.Idle;
    }

    public void Tick()
    {
        NoteStep();
        TickStep();
        NoteStep();
    }

    /// <summary>Each step change goes into the debug log, with the status it shows.</summary>
    private void NoteStep()
    {
        if (step == noted) return;
        DebugLog.Write("travel", $"trip back: {noted} -> {step}{(Status.Length > 0 ? " (" + Status + ")" : "")}");
        noted = step;
    }

    private void TickStep()
    {
        if (Finished || step == Step.Idle) return;
        if (GameState.AreaLoads.Loading || (step == Step.YardWalk &&
            (Services.Condition[ConditionFlag.BetweenAreas] || Services.Condition[ConditionFlag.BetweenAreas51])))
        {
            if (loadingSince == default) loadingSince = DateTime.UtcNow;
            if (DateTime.UtcNow - loadingSince >= TimeSpan.FromSeconds(45)) Fail(L("The area did not finish loading."));
            return;
        }
        // The door shows only once the area has loaded: its time starts here, as after the trip's own landing.
        if (loadingSince != default && step == Step.FindDoor) deadline = DateTime.UtcNow + DoorAfterLoading;
        loadingSince = default;
        // Removed or unticked on the way: not past a loading screen already under way, which can't be undone.
        if (spot != null && stillWanted?.Invoke(spot) == false && !Services.Condition[ConditionFlag.Casting])
        {
            Dropped = true;
            Fail(L("The place was removed or unticked on the way."));
            return;
        }
        if (!wait.Over(DateTime.UtcNow)) return;
        switch (step)
        {
            case Step.YardFloor:
            case Step.YardWalk:
                TickYard();
                return;
            case Step.Travel:
                // Another ward of the district has the same zone and coordinates: the walk would go on to someone else's plot.
                if (then is Then.Door or Then.FindDoor && LeftWard)
                {
                    Fail(L("The character left the saved spot's ward."));
                    return;
                }
                travel.Tick();
                Status = travel.Status;
                if (travel.Current == Travel.State.Failed)
                {
                    // Inside the house, apartment or inn room already: the walk to its saved point failed, but anywhere in it is
                    // safe to craft, so the trip ends here and the place stays usable (0.35.3 report: the house was left out).
                    if (then == Then.Done && spot is { } inside
                        && inside.StaysInsideAfterFailedWalk(PlaceReach.InPlace(inside), travel.StoppedByPlayer, insideIsEnough))
                    {
                        DebugLog.Write("travel", $"trip back: inside, but the walk to the saved point failed ({travel.Failure}); staying where the character stands");
                        travel.Cancel();
                        Done(L($"At {PlaceWords.Describe(inside)}; the saved spot couldn't be reached, so the run stays where it stands inside."));
                        return;
                    }
                    if (then is Then.Door or Then.FindDoor
                        && EstateApproach.TeleportAfterWalk(teleported, PlaceReach.OutsideInWard(spot!, home), travel.StoppedByPlayer, travel.SteeringConflict))
                    {
                        WalkFailed(travel.Failure ?? "no reason given");
                        return;
                    }
                    if (travel.SpotOutOfReach && !travel.StoppedByPlayer) Unavailable(travel.Failure!);
                    else Fail(travel.Failure!);
                    return;
                }
                if (travel.Current != Travel.State.Arrived) return;
                switch (then)
                {
                    case Then.Yard:
                        step = Step.Next;
                        return;
                    case Then.FindDoor:
                        step = Step.FindDoor;
                        deadline = DateTime.UtcNow + DoorShowsWithin;
                        return;
                    case Then.Talk:
                        step = Step.Talk;
                        deadline = DateTime.UtcNow + EntryWait;
                        return;
                    case Then.Door:
                        step = Step.Door;
                        tries = 0;
                        deadline = DateTime.UtcNow + EntryWait;
                        return;
                    default:
                        if (spot != null && (spot.IsHome || spot.InHousingWard) && !PlaceReach.InPlace(spot))
                        {
                            Fail(L("The walk ended outside the saved place."));
                            return;
                        }
                        Done(spot != null ? L($"At {PlaceWords.Describe(spot)}.") : L("Back where the run started."));
                        return;
                }

            case Step.Talk:
                Talk();
                return;

            case Step.Door:
                Door();
                return;

            case Step.Entering:
                // The interior can load several frames before its address. Never teleport back out while it settles.
                if (PlaceReach.InPlace(spot!)) { Arrived(); return; }
                if (DateTime.UtcNow >= deadline) Unavailable(L("Couldn't confirm arrival inside the saved home."));
                return;

            case Step.Next:
                NextLeg();
                return;

            case Step.FindDoor:
                Status = L("Looking for the entrance");
                // Before the trip's own teleport a cast is the player's: wait for where it leads, with time for the loading screen to start.
                if (!teleported && Services.Condition[ConditionFlag.Casting])
                {
                    deadline = DateTime.UtcNow + DoorShowsWithin;
                    Wait(0.5);
                    return;
                }
                if (PlaceReach.InPlace(spot!) || PlaceDoors.EntranceFromHere(spot!, teleported, home) != null) { NextLeg(); return; }
                if (!teleported && LeftWard) { Fail(L("The character left the saved spot's ward.")); return; }
                if (!teleported && DateTime.UtcNow > deadline) { WalkFailed("no door in sight at the plot's entrance"); return; }
                if (DateTime.UtcNow > deadline) { Unavailable(spot!.Kind == PlaceKind.Apartment ? L("Couldn't find the apartment building's entrance.") : L("Couldn't find that plot's own entrance.")); return; }
                Wait(0.5);
                return;

            case Step.Teleport:
                if (spot != null)
                {
                    home = PlaceCapture.EstateOf(spot, Teleporter.Homes());
                    if (home == null) { Unavailable(PlaceCapture.MissingEstate(spot)); return; }
                    // The teleport only stands in for a walk inside the ward: a player who went elsewhere meanwhile stays there.
                    if (walkFailed && !PlaceReach.OutsideInWard(spot, home)) { Fail(L("The character left the saved spot's ward.")); return; }
                    var targetWorld = PlaceReach.EstateWorld(spot, home);
                    if (targetWorld == 0 || targetWorld != Services.Objects.LocalPlayer?.CurrentWorld.RowId) { Unavailable(L("Couldn't confirm the estate is on your current world.")); return; }
                }
                Status = spot != null ? L($"Teleporting to {home!.Estate ?? home.Name}") : L("Teleporting home");
                // Already in the zone: done for a trip home; a house or apartment still needs its ward and plot.
                if (spot == null && Services.ClientState.TerritoryType == arriveIn) { Arrived(); return; }
                if (Teleporter.Teleport(home!, out ticket) is { } why)
                {
                    if (DateTime.UtcNow > deadline) { Fail(spot != null ? L($"Couldn't teleport there: {why}.") : L($"Couldn't teleport home: {why}.")); return; }
                    Wait(1);
                    return;
                }
                arrivalLoad = GameState.AreaLoads.Sequence;
                step = Step.Arriving;
                deadline = DateTime.UtcNow.AddSeconds(45);
                return;

            case Step.Arriving:
                // The zone may not change on a teleport within a housing district. Require a completed loading screen.
                var loaded = EntryLoaded;
                if (!loaded && Teleporter.WaitForTicket(ticket) is { } wait)
                {
                    if (wait.Failed)
                    {
                        // As a trip's (Travel): a late answer would still teleport.
                        Teleporter.CancelHeld();
                        Fail(wait.Status);
                    }
                    else Status = wait.Status;
                    return;
                }
                var landed = Services.ClientState.TerritoryType == arriveIn;
                if (landed && Services.Objects.LocalPlayer != null && (loaded || spot == null))
                {
                    Arrived();
                    return;
                }
                if (!loaded && home != null && !Services.Condition[ConditionFlag.Casting] && DateTime.UtcNow > deadline - TimeSpan.FromSeconds(35))
                {
                    // The cast didn't happen: try again, a few times at most.
                    if (++teleportTries >= MaxTeleportTries) { Fail(L($"The teleport didn't start ({MaxTeleportTries} tries).")); return; }
                    step = Step.Teleport;
                    deadline = DateTime.UtcNow.AddSeconds(20);
                    return;
                }
                if (DateTime.UtcNow > deadline) Fail(L("Didn't arrive."));
                return;
        }
    }

    /// <summary>In the zone the last teleport or door led to: done, or on to the next leg once the area has settled.</summary>
    private void Arrived()
    {
        if (spot != null)
        {
            step = Step.Next;
            Wait(1.5, Settled);
            return;
        }
        Done(inn != null ? L($"Resting at the inn in {inn.City}.") : L($"Home: {home!.Estate}."));
    }

    /// <summary>
    /// The next leg's way is there to be walked: inside, the saved point, with the house's map read (it waits for the furniture); outside
    /// the home, its entrance. A place without a point is where the trip ends, and an answer still missing says nothing: both take the full time.
    /// </summary>
    private bool Settled()
    {
        var s = spot!;
        if (!s.HasPoint || s.InHousingWard || !Navigator.Ready || core.Maps.Territory != Services.ClientState.TerritoryType) return false;
        return PlaceReach.InPlace(s) || teleported && s.IsHome && PlaceDoors.EntranceFromHere(s, teleported, home) != null;
    }

    /// <summary>
    /// Talk to the innkeeper and pick the room: the menu entry is the innkeeper's own text for it. A menu without it, after the
    /// trip's own click, means the room isn't open to the character yet (remembered for the session); any other menu is waited
    /// out, and so is any question, as no inn asks one.
    /// </summary>
    private void Talk()
    {
        var i = inn!;
        Status = L($"Asking {i.NpcName} for a room");
        if (AwaitEntry()) return;
        // Before the menu and the talk, whose clicks would go on for as long as either comes back.
        if (DateTime.UtcNow > deadline) { Fail(L($"{i.NpcName} didn't let you in.")); return; }
        // The room is a menu entry, a callback: never while the game has scene tasks pending.
        if (Scene.Busy) { Wait(0.3); return; }
        // An innkeeper asks nothing before the room: a question that's up is the player's.
        if (Interact.Ready("SelectYesno") != null) { WaitOutForeign(); return; }
        if (Interact.Menu() is { Count: > 0 })
        {
            if (PlaceDoors.InnRoomEntry(i) is not { } entry) { Fail(L($"Couldn't read what {i.NpcName} offers, so the room wasn't asked for.")); return; }
            if (PlaceDoors.ChooseExactly(new[] { entry })) { MarkEntryClick(); Wait(1, Answered); return; }
            // A menu the trip didn't open says nothing about the room.
            if (!FromOurClick) { WaitOutForeign(); return; }
            core.PlaceWatch.MarkInnClosed(i.NpcId);
            Interact.Close("SelectString");
            Fail(L($"{i.NpcName} didn't offer a room: this inn room isn't open to you yet."));
            return;
        }
        foreignSince = default;
        if (Interact.SkipTalk()) { Wait(0.3); return; }
        var npc = Interact.Nearest(ObjectKind.EventNpc, i.Is);
        if (npc != null && Interact.RefusalOnFoot(npc) is { } why) { Fail(L($"Couldn't talk to {i.NpcName}: {why}.")); return; }
        if (tries >= 8) { Fail(L($"{i.NpcName} didn't let you in.")); return; }
        Click(npc);
    }

    /// <summary>
    /// Through the door: Yes to "Enter the estate hall?" for a house, "Go to your apartment" (and "Enter your room?") for
    /// an apartment building, each known by the game's own text; any other question is left to the player, and the trip stops when it stays.
    /// </summary>
    private void Door()
    {
        var s = spot!;
        Status = L("Going inside");
        if (AwaitEntry()) return;
        // A home that can't be entered: a trip to its summoning bell goes on to the city's.
        if (DateTime.UtcNow >= deadline)
        {
            Unavailable(yesHeld ? L("The door's question stayed open with Yes greyed out, so your character couldn't go in.") : L("The door didn't open in time."));
            return;
        }
        // The entrance's menu entry is a callback: never while the game has scene tasks pending.
        if (Scene.Busy) { Wait(0.3); return; }
        var answer = PlaceDoors.AnswerQuestion(OwnQuestion, FromOurClick);
        if (answer == DoorAnswer.Held && !yesHeld) DebugLog.Write("travel", "trip back: the door's question is up with Yes greyed out; waiting until it can be pressed");
        yesHeld = answer == DoorAnswer.Held;
        if (answer == DoorAnswer.NotOurs) { WaitOutForeign(); return; }
        if (answer == DoorAnswer.Unclickable) { Fail(PlaceDoors.UnclickableReason); return; }
        if (answer == DoorAnswer.Yes) { Wait(1); return; }
        // The door's own question, still the click's answer once its Yes is let go of.
        if (answer == DoorAnswer.Held) { clickedAt = DateTime.UtcNow; Wait(0.3); return; }
        if (Interact.Menu() is { Count: > 0 })
        {
            if (!FromOurClick) { WaitOutForeign(); return; }
            if (s.Kind == PlaceKind.Apartment && PlaceDoors.ChooseExactly(PlaceDoors.ApartmentEntry())) { MarkEntryClick(); Wait(1, Answered); return; }
            Interact.Close("SelectString");
            Unavailable(s.Kind == PlaceKind.Apartment ? L("The entrance didn't offer \"Go to your apartment\".") : L("The door showed a menu instead of asking to enter."));
            return;
        }
        if (FromOurClick && Interact.SkipTalk()) { Wait(0.3); return; }
        foreignSince = default;
        var door = PlaceDoors.EntranceFromHere(s, teleported, home);
        if (door != null && Interact.RefusalOnFoot(door) is { } why) { Unavailable(L($"Couldn't use the door: {why}.")); return; }
        if (tries >= 8) { Unavailable(L("The door didn't open (no access to this house any more?).")); return; }
        Click(door);
    }

    /// <summary>
    /// Clicks the innkeeper or the door. Only a click sent counts as a try: while the character steps to a better spot, none
    /// goes out, and the step's deadline bounds the wait (as it does with nothing there to click).
    /// </summary>
    private void Click(IGameObject? target)
    {
        var sent = target == null ? null : Interact.TryStart(target, travels: true);
        if (sent.HasValue) tries++;
        if (sent == true) MarkEntryClick();
        Wait(sent.HasValue ? 1.5 : 0.3, sent == true ? () => Answered() || !Scene.Busy && Interact.Ready("SelectYesno") == null && PlaceDoors.Offers(EntryTexts()) : null);
    }

    /// <summary>
    /// The trip's own click brought up what it goes on with: the door's question with its Yes free, or the talk to click through. The menu
    /// isn't in here: right after an entry was picked it can still be the old one. A window that isn't the trip's is judged after the full time.
    /// </summary>
    private bool Answered()
    {
        if (!FromOurClick || Scene.Busy) return false;
        if (Interact.Ready("SelectYesno") == null) return Interact.Ready("Talk") != null && Interact.Menu() == null;
        return step == Step.Door && PlaceDoors.LookAtQuestion(OwnQuestion, fromOurClick: true) == DoorAnswer.Yes;
    }

    /// <summary>The door's question, by the game's own text.</summary>
    private bool OwnQuestion(string text) => spot!.Kind == PlaceKind.Apartment ? PlaceDoors.IsApartmentQuestion(text) : PlaceDoors.IsHouseQuestion(text);

    /// <summary>The menu entry that leads in from here; none at a house's door.</summary>
    private string[] EntryTexts()
        => step == Step.Talk ? PlaceDoors.InnRoomEntry(inn!) is { } entry ? [entry] : []
            : spot!.Kind == PlaceKind.Apartment ? PlaceDoors.ApartmentEntry() : [];

    /// <summary>A question this soon after the trip's own click (a door, an innkeeper, a menu entry) is the answer to it.</summary>
    private bool FromOurClick => clickedAt != default && DateTime.UtcNow - clickedAt < OwnQuestionWithin;

    /// <summary>A Yes/No the trip can't answer is up: left to the player; still there after a while, the trip stops.</summary>
    private void WaitOutForeign()
    {
        if (foreignSince == default) foreignSince = DateTime.UtcNow;
        Status = L("Waiting for a window the run didn't open");
        if (DateTime.UtcNow - foreignSince > ForeignWait) { Fail(L("A window the run didn't open stayed in the way, so the trip stopped.")); return; }
        Wait(0.5);
    }

    private void MarkEntryClick()
    {
        clickedAt = DateTime.UtcNow;
        arrivalLoad = GameState.AreaLoads.Sequence;
    }

    private bool EntryLoaded => arrivalLoad is uint sequence && GameState.AreaLoads.FinishedSince(sequence);

    /// <summary>The game loaded an area after our interaction with the innkeeper or entrance.</summary>
    private bool AwaitEntry()
    {
        if (!EntryLoaded) return false;
        ticket = null;
        step = spot?.IsHome == true ? Step.Entering : Step.Arriving;
        deadline = DateTime.UtcNow.AddSeconds(45);
        return true;
    }

    private void Done(string message)
    {
        Status = message;
        step = Step.Done;
        log(message, false);
    }

    private void Unavailable(string message)
    {
        PlaceUnavailable = true;
        Fail(message);
    }

    private void Fail(string message)
    {
        StopYardWalk();
        // The deadline can run out in the middle of a step nearer: a trip to the city's bell would cast its teleport while walking.
        if (step is Step.Talk or Step.Door) Interact.StopApproach();
        DebugLog.Write("travel", "[!] trip back: " + message);
        Failure = message;
        Status = message;
        step = Step.Failed;
        travel.Cancel();
    }

    /// <param name="ready">What the wait is for shows: it ends at once then.</param>
    private void Wait(double seconds, Func<bool>? ready = null) => wait.Begin(DateTime.UtcNow, seconds, ready);

    private void WaitForYard()
    {
        step = Step.YardFloor;
        Status = L("Checking the ground around the saved spot");
        deadline = DateTime.UtcNow.AddSeconds(30);
    }

    private void WaitForFloor(DateTime? searchDeadline)
    {
        var now = DateTime.UtcNow;
        yardCheckBy = YardSpot.CheckDeadline(now, yardCheckBy, searchDeadline);
        if (now < yardCheckBy) { Wait(0.25); return; }
        FloorCheckTimedOut = true;
        Fail(YardSpot.CouldNotCheck);
    }

    private void StopYardWalk()
    {
        if (step == Step.YardWalk) core.Mover.Stop();
    }

    private void TickYard()
    {
        var place = spot!;
        if (step == Step.YardWalk && core.Mover.FinishingCrossing) return;
        var inWard = exactSpot != null ? PlaceReach.CheckWard(place) : PlaceReach.InPlace(place);
        if (inWard == false)
        {
            Fail(L("The character left the saved spot's ward."));
            return;
        }
        if (step == Step.YardWalk && (inWard == null || yardRevision != core.Maps.YardRevision))
        {
            StopYardWalk();
            if (++yardChanges > 3) { Fail(L("The yard kept changing before the spot could be reached.")); return; }
            WaitForYard();
        }
        if (inWard == null) { WaitForFloor(null); return; }
        var me = Services.Objects.LocalPlayer;
        if (step == Step.YardFloor)
        {
            DateTime? searchDeadline = null;
            var answer = me == null ? new NavAnswer<Vector3?>(NavStatus.NotReady, null)
                : core.PlaceWatch.Yards.Resolve(place, me.Position, out searchDeadline);
            if (!answer.IsReady && exactSpot != null) { WaitForFloor(searchDeadline); return; }
            if (answer.Status == NavStatus.NotReady)
            {
                if (DateTime.UtcNow >= deadline) Fail(YardSpot.NotBuilt);
                else Wait(0.25);
                return;
            }
            if (!answer.IsReady) { Fail(L("The map of that spot is unavailable.")); return; }
            yardCheckBy = null;
            if (answer.Value is not { } floor) { MissedFloor = true; Fail(YardSpot.Blocked); return; }
            if (me != null && YardSpot.At(floor, me.Position)) { Done(L($"At {PlaceWords.Describe(place)}.")); return; }
            yardFloor = floor;
            yardRevision = core.Maps.YardRevision;
            if (!core.Mover.Go(floor, mayFly: false, range: YardSpot.Step, mayMount: true, announce: false, rules: default))
            {
                Fail(core.Mover.Failure?.Text ?? L("Couldn't set off for that spot."));
                return;
            }
            Status = L($"Walking to {PlaceWords.Describe(place)}");
            step = Step.YardWalk;
            return;
        }
        if (core.Mover.Busy) return;
        if (me != null && YardSpot.At(yardFloor, me.Position)) Done(L($"At {PlaceWords.Describe(place)}."));
        else
        {
            var failure = YardSpot.WalkFailure(me != null, core.Mover.Failure?.Text);
            MissedFloor = failure.MissedFloor;
            Fail(failure.Reason);
        }
    }
}
