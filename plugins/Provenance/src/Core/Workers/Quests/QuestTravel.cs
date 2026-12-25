using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Provenance.Core.Data.Quests;
using Provenance.Core.Game;
using Provenance.Core.Game.Quests;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Nav.Move;
using Provenance.Core.Logic.Quests;
using Provenance.Core.Logic.Run;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Workers.Quests;

/// <summary>
/// Gets the character to a spot of an allied-society quest, through the portals the trip needs: into a sub-zone
/// (Zirgorteh the Open-armed, Elysion) and back out, and across a zone to the parts only a portal reaches (A-4 Research
/// for the Omicrons, Hoper's Hold for the Loporrits). Each leg is an ordinary <see cref="Travel"/> (teleport, aethernet,
/// walk or fly with Provenance's own navigation); at a portal it talks to the holder and answers the warp's own question. Ticked on the
/// framework thread.
/// </summary>
/// <remarks>
/// Which portal and where it stands come from the shipped portals.json (tools/QuestPortals, the game's layout files);
/// the question is the warp's <c>Warp.Question</c> in the client's language, the only one answered Yes here.
/// </remarks>
internal sealed class QuestTravel
{
    public enum State { Idle, Travelling, ToPortal, AtPortal, Dismounting, Looking, Arrived, Failed }

    /// <summary>Legs in one trip at most (a portal, the walk on, another portal ...).</summary>
    private const int MaxLegs = 6;
    /// <summary>Clicks sent to a portal before it counts as not working.</summary>
    private const int PortalTries = 3;

    /// <summary>Quest NPCs stand indoors and on raised floors: the buildings rules are on for every Tribes trip.</summary>
    private readonly Travel travel = new() { RoofAware = true };
    private readonly HashSet<(uint, uint)> broken = new();
    private string what = "";
    private uint territory;
    private Vector3 target;
    private float within;
    /// <summary>The target's height is known (a Level row, a spawn point, an object): the trip goes for that height.</summary>
    private bool heightKnown;
    private Func<Vector3?>? exact;
    private StepPlan? step;
    private uint giver;
    private Vector3? giverLanding;
    private Vector3 giverAt;
    private DateTime nextGiverCheck;
    private readonly ArrivalLook arrival = new();
    /// <summary>A giver not in view on arrival was waited for on this trip.</summary>
    private bool looked;
    private bool triedCloser;
    private PortalLeg? leg;
    private int legs;
    /// <summary>The zones an earlier leg already paid for a teleport within: the legs after it pay for none there.</summary>
    private readonly HashSet<uint> paidIn = new();
    /// <summary>Portals the way to was refused for a passing reason: the same way is asked for once more.</summary>
    private readonly SecondTries again = new();
    private int tries;
    private DateTime nextTry;
    private DateTime deadline;
    private bool sawLoading;

    public State Current { get; private set; } = State.Idle;
    public string Status { get; private set; } = "";
    public string? Failure { get; private set; }
    public NavFailure? RouteRefusal { get; private set; }
    public bool SteeringConflict => Current == State.Failed && travel.SteeringConflict;
    public bool Done => Current is State.Arrived or State.Failed;
    /// <summary>A giver trip controls its landing and final walk until it arrives.</summary>
    public bool VisitingGiver => giver != 0;

    /// <summary>Walk only (carrying something): no mount, no flying, no teleport.</summary>
    public bool OnFoot { get => travel.OnFoot; set => travel.OnFoot = value; }
    /// <summary>Riding a quest mount that may not fly.</summary>
    public bool NoFly { get => travel.NoFly; set => travel.NoFly = value; }
    /// <summary>Riding a quest mount: arrive by the distance on the ground, never dismount on the way.</summary>
    public bool KeepMount { get => travel.KeepMount; set => travel.KeepMount = value; }
    /// <summary>An enemy can be left for another without restarting from the aetheryte.</summary>
    public bool FailFast { get => travel.FailFast; set => travel.FailFast = value; }
    /// <summary>The goal is only reached from where the character is (<see cref="SahaginFerry"/>): no teleport to the zone's aetheryte on the way.</summary>
    public bool StayHere { get; set; }

    /// <summary>The question the portal being taken asks (answered Yes), while at it; null otherwise.</summary>
    public string? ExpectedQuestion => Current == State.AtPortal && leg != null ? Portals.Question(leg.Portal.Warp) : null;

    /// <summary>
    /// The trip is at a teleport or an aethernet hop (to get there, or to get unstuck): the game takes neither in
    /// combat, so the run defends (or waits) first rather than let the trip fail.
    /// </summary>
    public bool Hopping => Current is State.Travelling or State.ToPortal
                           && travel.Current is Travel.State.Teleporting or Travel.State.Aethernet or Travel.State.FirmamentMenu;

    /// <summary>The navigator has interacted with a transporter on this leg and owns its dialogue and ride.</summary>
    public LinkEventState TransportEvent => Current is State.Travelling or State.ToPortal ? travel.TransportEvent : LinkEventState.None;

    /// <summary>On the way through either a planned society portal or a transporter on a walking leg.</summary>
    public bool AtPortal => Current == State.AtPortal || TransportEvent != LinkEventState.None;

    /// <param name="exactPosition">The real target once it's in view; null until then.</param>
    /// <param name="knownHeight">
    /// <paramref name="at"/>'s height is the target's (a Level row, a spawn point, an object's position); false when
    /// it's only a guess (a gathering area from the map), and the player's own height is gone by as before.
    /// </param>
    /// <param name="giver">A daily giver to reach on the ground, via their saved or known landing spot.</param>
    /// <param name="step">The step's arrival rule, including any exact search site.</param>
    public void GoTo(string description, uint territoryId, Vector3 at, float withinYalms, Func<Vector3?>? exactPosition,
        bool knownHeight = true, uint giver = 0, StepPlan? step = null)
    {
        what = description;
        territory = territoryId;
        target = at;
        within = withinYalms;
        heightKnown = knownHeight;
        exact = exactPosition;
        this.step = step;
        this.giver = giver;
        giverLanding = null;
        nextGiverCheck = default;
        looked = false;
        if (VisitingGiver)
        {
            var actor = GiverNpc(territory, giver);
            giverAt = actor?.Position ?? target;
            if (ActionAtGiver(actor) == GiverAction.Approach)
                giverLanding = GiverApproach.Landing(territory, giver, giverAt, Travel.Landings?.Invoke());
        }
        triedCloser = false;
        legs = 0;
        paidIn.Clear();
        broken.Clear();
        again.Reset();
        Failure = null;
        RouteRefusal = null;
        Plan();
    }

    /// <summary>
    /// A new goal for the trip under way (a target came into view on the way to the step's marker), taken while the character keeps
    /// moving when nothing else is under way (<see cref="TripRedirect"/>): the same arrival rules as <see cref="GoTo"/> with these
    /// arguments, the way worked out meanwhile. False, with nothing changed, when the trip has to be stopped and started again; the
    /// caller then cancels it and calls <see cref="GoTo"/>.
    /// </summary>
    /// <param name="modeChanged">The new goal is travelled to otherwise (on foot, without flying, on a quest mount) than the trip under way.</param>
    public bool Redirect(string description, uint territoryId, Vector3 at, float withinYalms, Func<Vector3?>? exactPosition,
        bool knownHeight, uint giver, StepPlan step, bool modeChanged)
    {
        var me = Services.Objects.LocalPlayer?.Position;
        var here = Services.ClientState.TerritoryType;
        var seen = exactPosition?.Invoke();
        var spot = seen ?? at;
        var (walking, manoeuvre, transport, moving) = travel.RedirectState;
        var why = me == null ? "no character" : TripRedirect.WhyNot(new RedirectCheck(here, territory, territoryId,
            OrdinaryLeg: Current == State.Travelling && leg == null,
            PortalAhead: PortalRoute.First(here, me.Value, territoryId, spot, Portals.List, CanTeleport, broken) != null,
            Giver: VisitingGiver || giver != 0, ModeChanged: modeChanged, Walking: walking, OwnManoeuvre: manoeuvre,
            TransportEvent: transport, NavMoving: moving));
        // As Plan hands an ordinary leg to Travel (no giver here, no closer try yet).
        if (why == null && !travel.Redirect(description, new Vector2(spot.X, spot.Z), withinYalms, exactPosition,
                knownHeight || seen != null ? spot.Y : null, useSavedLanding: !step.ExactSite,
                walkRise: StepPlan.WalkRise(step.Kind, exactPosition != null, knownHeight)))
            why = "a saved landing for the new goal";
        if (why != null)
        {
            Note($"{what}: not re-aimed at {description} while moving ({why}); starting again");
            return false;
        }
        Note($"{what}: re-aimed while moving at {description}");
        what = description;
        territory = territoryId;
        target = at;
        within = withinYalms;
        heightKnown = knownHeight;
        exact = exactPosition;
        this.step = step;
        triedCloser = false;
        Failure = null;
        RouteRefusal = null;
        return true;
    }

    public static IGameObject? GiverNpc(uint territory, uint giver)
        => territory == Services.ClientState.TerritoryType ? Interact.Nearest(ObjectKind.EventNpc, id => id == giver) : null;

    public static bool FlyingToGiver => Services.Condition[ConditionFlag.InFlight] && !Services.Condition[ConditionFlag.Diving];

    public static GiverAction ActionAtGiver(IGameObject? npc, bool atLanding = false)
        => GiverApproach.Next(npc == null ? null : Interact.Distance(npc), FlyingToGiver, Services.Condition[ConditionFlag.Mounted],
            npc == null ? null : Interact.InReach(npc), atLanding);

    public void Cancel()
    {
        if (Current == State.AtPortal) Interact.StopApproach();
        travel.Cancel();
        if (Current is not (State.Idle or State.Arrived or State.Failed)) Note($"{what}: cancelled while {Current}");
        Current = State.Idle;
    }

    public void Tick()
    {
        switch (Current)
        {
            case State.Travelling:
                travel.Tick();
                Status = travel.Status;
                if (travel.Current == Travel.State.Failed)
                {
                    if (travel.SteeringConflict || !FollowMovedGiver())
                    {
                        if (travel.TicketFailure == null) RouteRefusal = travel.RouteRefusal;
                        Fail(travel.Failure ?? L("the trip failed"));
                    }
                    return;
                }
                // A phased giver may first appear after the flight has started.
                if (giverLanding.HasValue && DateTime.UtcNow >= nextGiverCheck && TransportEvent == LinkEventState.None)
                {
                    nextGiverCheck = DateTime.UtcNow.AddSeconds(0.5);
                    if (FollowMovedGiver()) return;
                }
                if (travel.Current == Travel.State.Arrived) Plan(afterTrip: true);
                return;

            case State.ToPortal:
                travel.Tick();
                Status = travel.Status;
                if (travel.Current == Travel.State.Failed)
                {
                    // A portal the ground doesn't lead to is no better than one that doesn't work: another way may do. What stops any
                    // trip (the player, another plugin steering, a ticket choice, a teleport) still ends this one. A refusal that passes (the
                    // map wasn't ready, the plan took too long) says nothing about the portal: the same way once more, then the trip ends. Not one for
                    // a rescue the game holds back: there the way to the portal was tried.
                    var portal = leg!.Portal;
                    var outOfReach = travel.SpotOutOfReach && !travel.StoppedByPlayer && !travel.SteeringConflict && travel.TicketFailure == null;
                    var passing = travel.PassingRefusal && !travel.RescueWasHeld;
                    if (outOfReach && again.Take(portal.Holder, passing, travel.AskedForTicket))
                    {
                        Note($"{what}: asking for the way to the portal {portal.Holder} once more ({travel.Failure})");
                        Plan();
                    }
                    else if (outOfReach && !passing) GiveUpOnPortal(portal, $"couldn't be reached ({travel.Failure})");
                    else Fail(L($"couldn't get to the portal: {travel.Failure}"));
                    return;
                }
                if (travel.Current != Travel.State.Arrived) return;
                tries = 0;
                sawLoading = false;
                nextTry = default;
                deadline = DateTime.UtcNow.AddSeconds(60);
                Current = State.AtPortal;
                return;

            case State.AtPortal:
                TickPortal();
                return;

            case State.Dismounting:
                TickGiverDismount();
                return;

            case State.Looking:
                if (!arrival.Waiting(GiverNpc(territory, giver) != null, DateTime.UtcNow)) Plan(afterTrip: true);
                return;
        }
    }

    private bool GiverMoved(IGameObject actor) => Vector3.DistanceSquared(giverAt, actor.Position) > 1f;

    private bool FollowMovedGiver()
    {
        if (!giverLanding.HasValue || Travel.OwnTripLanding || Navigator.Failure?.ByPlayer == true
            || GiverNpc(territory, giver) is not { } actor || !GiverMoved(actor)) return false;
        travel.Cancel();
        giverLanding = null;
        Plan();
        return true;
    }

    private void TickGiverDismount()
    {
        var now = DateTime.UtcNow;
        var c = Services.Condition;
        var settled = Services.ClientState.TerritoryType == territory && Services.Objects.LocalPlayer != null && !FlyingToGiver
            && !c[ConditionFlag.BetweenAreas] && !c[ConditionFlag.BetweenAreas51] && !c[ConditionFlag.MountOrOrnamentTransition]
            && !c[ConditionFlag.Jumping] && !c[ConditionFlag.Jumping61] && !Scene.Busy;
        if (settled && !c[ConditionFlag.Mounted]) { Plan(); return; }
        if (now >= deadline) { Fail(L($"couldn't dismount to reach {what}.")); return; }
        if (!settled || now < nextTry) return;
        nextTry = now.AddSeconds(2);
        QuestSteps.GetOff();
    }

    /// <summary>The next leg from where the character is: done, a portal first, or an ordinary trip.</summary>
    /// <param name="afterTrip">The ordinary trip just arrived (it already came down where it had to).</param>
    private void Plan(bool afterTrip = false)
    {
        var me = Services.Objects.LocalPlayer?.Position;
        var here = Services.ClientState.TerritoryType;
        if (me == null) { Fail(L("no character")); return; }
        var actor = VisitingGiver ? GiverNpc(territory, giver) : null;
        // A phased or moved NPC has its own live position; the landing next to its old position no longer applies.
        if (giverLanding.HasValue && actor != null && GiverMoved(actor))
            giverLanding = null;
        var seen = giverLanding ?? actor?.Position ?? exact?.Invoke();
        var spot = seen ?? target;
        var reach = giverLanding.HasValue ? 1f : VisitingGiver ? Math.Min(within, StepRules.TalkWithin) : within;
        // Up on a ledge or down below the real target isn't there (the game won't talk that far up or down). In the air
        // beside it isn't either: getting off there would drop the character beside it, so the trip comes down first.
        // A spot whose height is known, not in view, is there only within Travel's reach of that height (at the foot
        // of the cliff a spawn point stands on isn't).
        // After the trip, its own arrival stands (it went by the walkable point at that height, which can lie off the
        // Level row's own height); before it, the same point is compared against.
        var level = KeepMount || (seen != null ? Math.Abs(me.Value.Y - spot.Y) <= 3f
            : afterTrip || !heightKnown || Math.Abs(me.Value.Y - Travel.FloorNear(spot).Y) <= Math.Max(Travel.SpotRise, reach));
        var inAirBeside = !afterTrip && seen != null && !KeepMount && Services.Condition[ConditionFlag.InFlight] && !Landing.RightAboveIt(me.Value, spot);
        var nearSpot = !inAirBeside && (step is { ExactSite: true } site
            ? afterTrip || site.AtSite(me.Value, spot.Y)
            : level && StepPlan.WithinTravelRange(me.Value, spot, reach, step?.Kind, exact != null));
        GiverAction? action = VisitingGiver ? ActionAtGiver(actor, giverLanding.HasValue) : null;
        // Travel may project a journal marker horizontally onto the walkable floor. Its arrival there finishes
        // the search leg. The stepper rechecks exact sites against the same floor before looking around.
        // Someone to talk to, behind a deep counter or on a dais: Travel ends as close as the ground gets when the game allows
        // the talk from there, so the game is asked here too (another leg would end on the same ground).
        var talk = afterTrip && action == null && step?.Kind == StepKind.Talk ? exact?.Invoke() : null;
        var gameReach = talk is { } them && Interact.At(them) is { } there ? Interact.InReach(there) : null;
        if (here == territory && GiverApproach.Reached(nearSpot, giverLanding.HasValue, action,
                afterTrip && (exact == null || talk != null) ? step?.Kind : null, gameReach))
        {
            if (action == GiverAction.Dismount)
            {
                Current = State.Dismounting;
                Status = L($"Dismounting to reach {what}");
                nextTry = default;
                deadline = DateTime.UtcNow.AddSeconds(8);
                return;
            }
            if (action == GiverAction.WalkToGiver)
            {
                giverLanding = null;
                travel.OnFoot = true;
                triedCloser = false;
                Note($"{what}: landed; walking to the giver");
                Plan();
                return;
            }
            if (VisitingGiver && actor == null && !looked && !FlyingToGiver)
            {
                looked = true;
                arrival.Begin(DateTime.UtcNow);
                Current = State.Looking;
                Status = L($"Arrived at {what}");
                return;
            }
            if (action is null or GiverAction.Talk || actor == null && !giverLanding.HasValue && !FlyingToGiver && !Services.Condition[ConditionFlag.Mounted])
            {
                Current = State.Arrived;
                Status = L($"Arrived at {what}");
                return;
            }
            if (afterTrip)
            {
                if (triedCloser) { Fail(L($"couldn't finish the approach to {what} from here.")); return; }
                triedCloser = true;
            }
        }
        // The leg before this one, however it ended (before the next trip clears its count; the first leg has none).
        if (legs > 0 && travel.TeleportedInZone) paidIn.Add(leg?.Portal.Territory ?? territory);
        if (++legs > MaxLegs) { Fail(L($"couldn't find the way to {what} (too many legs).")); return; }

        leg = PortalRoute.First(here, me.Value, territory, spot, Portals.List, CanTeleport, broken);
        // Reaching the portal itself can need another one first (Elysion's portal stands in A-4 Research).
        if (leg != null && leg.Portal.Territory == here
            && PortalRoute.First(here, me.Value, here, leg.Portal.At, Portals.List, CanTeleport, broken) is { } inner && inner.Portal != leg.Portal)
            leg = inner;
        var (goalZone, goal) = leg is { Portal: var ahead } ? (ahead.Territory, ahead.At) : (territory, spot);
        travel.AllowInZoneTeleport = !StayHere && !paidIn.Contains(goalZone);
        travel.LeaveByLink = !Services.Condition[ConditionFlag.InFlight] && !Services.Condition[ConditionFlag.Swimming] && !Services.Condition[ConditionFlag.Diving]
            && SahaginFerry.LeavesByLink(QuestFacts.LevelSpot, here, me.Value, goalZone, goal);

        if (leg == null)
        {
            if (legs > 1 && here == territory) Note($"{what}: on from here ({Flat(me.Value, spot):0} yalms)");
            Func<Vector3?>? live = giverLanding is { } floor ? () => floor
                : VisitingGiver ? () => GiverNpc(territory, giver)?.Position ?? exact?.Invoke() : exact;
            // A marked spot or area with nothing live to reach is there within the height the arrival above allows: its walk may end
            // that far up or down too.
            travel.GoTo(what, territory, new Vector2(spot.X, spot.Z), triedCloser ? Math.Min(reach, 1f) : reach,
                live, heightKnown || seen != null ? spot.Y : null, useSavedLanding: !VisitingGiver && step?.ExactSite != true,
                exactLanding: giverLanding.HasValue, walkRise: StepPlan.WalkRise(step?.Kind, live != null, heightKnown));
            Current = State.Travelling;
            return;
        }
        var p = leg.Portal;
        Note($"{what}: through the portal {p.Holder} in zone {p.Territory} (\"{Portals.Question(p.Warp)}\", to zone {p.To})");
        travel.GoTo(L("the portal"), p.Territory, new Vector2(p.At.X, p.At.Z), 3f, () => Holder(p)?.Position);
        Current = State.ToPortal;
    }

    /// <summary>At the portal: talk to it, answer its question, and go on once the character has moved through.</summary>
    private void TickPortal()
    {
        var p = leg!.Portal;
        Status = L("Taking the portal");
        if (Services.Condition[ConditionFlag.BetweenAreas] || Services.Condition[ConditionFlag.BetweenAreas51]) { sawLoading = true; return; }
        var me = Services.Objects.LocalPlayer?.Position;
        var here = Services.ClientState.TerritoryType;
        if (me != null && here == p.To && (p.To != p.Territory || sawLoading || Vector3.Distance(me.Value, p.At) > 20f))
        {
            Note($"{what}: through the portal, now in zone {here} at {me.Value.X:0},{me.Value.Y:0},{me.Value.Z:0}");
            Plan();
            return;
        }
        // However the portal's windows behave (a menu while scene tasks are pending, a game that stays busy), it gets
        // this long.
        if (DateTime.UtcNow > deadline)
        {
            GiveUpOnPortal(p, "didn't take the character in time");
            return;
        }
        // Each click (a talk, Yes, the menu entry) waits out its own pause: never again on the next frame, to a closing window.
        if (DateTime.UtcNow < nextTry) return;
        if (Interact.SkipTalk()) { nextTry = DateTime.UtcNow.AddSeconds(0.5); return; }
        if (QuestSteps.Question() is { } question)
        {
            if (StepRules.KnownQuestion(question, new[] { Portals.Question(p.Warp) }))
            {
                if (QuestSteps.Yes()) Note($"{what}: \"{question}\" -> Yes");
                MoveIntent.Expect(30, "a portal");
                nextTry = DateTime.UtcNow.AddSeconds(2);
                return;
            }
            Fail(Questions.NotOursReason + ".");
            return;
        }
        if (QuestSteps.Menu() is { } menu)
        {
            if (Scene.Busy) return;
            var name = StepRules.Normal(Portals.MenuName(p.Warp));
            var question2 = StepRules.Normal(Portals.Question(p.Warp)).TrimEnd('?');
            var at = menu.Entries.FindIndex(e => StepRules.Normal(e) is var n && n.Length > 0
                                                  && (name.Length > 0 && n.Equals(name, StringComparison.CurrentCultureIgnoreCase)
                                                      || question2.Length > 0 && n.TrimEnd('.', '?').Equals(question2, StringComparison.CurrentCultureIgnoreCase)));
            if (at < 0) { Fail(L("the portal's menu has no entry for the destination. Go through yourself.")); return; }
            Note($"{what}: menu \"{StepRules.Normal(menu.Entries[at])}\"");
            menu.Select(at);
            nextTry = DateTime.UtcNow.AddSeconds(1);
            return;
        }
        if (DateTime.UtcNow < nextTry || QuestSteps.Busy) return;
        // Not in view yet: looked for again until the time runs out, without costing a try.
        if (Holder(p) is not { } obj) { nextTry = DateTime.UtcNow.AddSeconds(1); return; }
        if (Interact.Refusal(obj) is { } refused)
        {
            GiveUpOnPortal(p, $"couldn't be talked to ({refused})");
            return;
        }
        if (tries >= PortalTries)
        {
            GiveUpOnPortal(p, "didn't take the character");
            return;
        }
        // Only a click that went out is a try: while the talk guard waits or steps nearer, the click from there is still to come.
        var sent = Interact.TryStart(obj, travels: true).HasValue;
        if (sent) tries++;
        nextTry = DateTime.UtcNow.AddSeconds(sent ? 3 : 0.5);
    }

    /// <summary>The portal doesn't work this trip: another way (or, with none, the ordinary trip, which says why it can't).</summary>
    private void GiveUpOnPortal(Portal p, string why)
    {
        Note($"[!] {what}: the portal {p.Holder} {why}; trying another way");
        broken.Add((p.Holder, p.Warp));
        Plan();
    }

    private static Dalamud.Game.ClientState.Objects.Types.IGameObject? Holder(Portal p)
        => Interact.Nearest(p.Npc ? ObjectKind.EventNpc : ObjectKind.EventObj, id => id == p.Holder);

    private static bool CanTeleport(uint zone) => Teleporter.NearestTo(zone, null) != null;

    private static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));

    private void Fail(string message)
    {
        Note($"[!] {what}: {message}");
        travel.Cancel();
        Failure = message;
        Status = message;
        Current = State.Failed;
    }

    private static void Note(string text) => DebugLog.Write("steps", "travel: " + text);
}
