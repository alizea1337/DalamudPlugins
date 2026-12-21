using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
using Provenance.Core.Logic.Run;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Game;

/// <summary>
/// Indoors, under roofs and on raised floors. Flying straight at a target under a roof lands on the roof or outside the
/// walls, and getting off in the air drops the character straight down (into the water below a platform). So:
/// <list type="bullet">
/// <item>with own navigation a covered ground route stays on foot. Other trips starting under a roof walk out before mounting;</item>
/// <item>the planner joins a landing to the real target with a walk, including under roofs;</item>
/// <item>getting off in the air happens only right above the spot; beside the target, the character comes down on the
/// floor at it first (also when it arrives in the air with no floor right below at the target's height).</item>
/// </list>
/// Trips to targets in the open behave as before. A roof is something solid straight above, found with the game's own
/// collision raycast (<c>BGCollisionModule.RaycastMaterialFilter</c>, FFXIVClientStructs, MIT): once per trip for the
/// target, once per walk for the start, every few seconds while walking out, and once per point of the landing search
/// (a ring per frame).
/// </summary>
internal sealed unsafe partial class Travel
{
    private enum Descent { None, Down, GettingOff }

    /// <summary>Walking out of a building on foot: at most this long, looking for the open sky this often.</summary>
    private static readonly TimeSpan WalkOutLimit = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan OutLookEvery = TimeSpan.FromSeconds(1.5);
    /// <summary>Coming down on a floor point: at most this long, and paths there at most this often.</summary>
    private static readonly TimeSpan DescentPatience = TimeSpan.FromSeconds(12);
    private const int DescentPaths = 4;
    /// <summary>Getting off right above the floor point again after this long, when the first didn't take.</summary>
    private static readonly TimeSpan DropAgainAfter = TimeSpan.FromSeconds(3);
    /// <summary>Hovering low over the floor point: Dismount again after this long (the first press lands, the next gets off).</summary>
    private static readonly TimeSpan LandAgainAfter = TimeSpan.FromSeconds(1.5);
    /// <summary>Landed and still mounted: Dismount again after this long.</summary>
    private static readonly TimeSpan GetOffAgainAfter = TimeSpan.FromSeconds(1.5);
    /// <summary>Time allowed for a covered walk before looking for a way outside.</summary>
    private static readonly TimeSpan IndoorPatience = TimeSpan.FromSeconds(6);
    /// <summary>How close a low hover has to be for the dismount retry.</summary>
    private const float LandingSpotReach = 2.5f;
    /// <summary>Maximum distance for a recovery descent beside a covered target.</summary>
    private const float StuckLandWithin = 30f;
    /// <summary>Arriving in the air beside the target: a floor right below within this much of the target's height is its floor.</summary>
    private const float FloorBelowWithin = 1.5f;

    // The target's roof and floor once its real position is in view.
    private bool? roofOverTarget;
    private Vector3 roofFor;
    private bool floorLooked;
    private Vector3 floorFor;
    private Vector3? floorAtTarget;
    // The walk (from the start of each, after a teleport too).
    private bool startLooked;
    private bool walkingOut;
    private bool indoorPathAsked;
    private Task<List<Vector3>>? indoorPath;
    private DateTime indoorPathSince;
    private Vector3 indoorPathGoal;
    /// <summary>A bounded local search only when the ground path gives no usable exit.</summary>
    private LandingSearch? outSearch;
    private Vector3? walkOutTo;
    /// <summary>Where the walk out last made headway, and when: a few seconds without it and the walk out is given up.</summary>
    private Vector3 outMovedFrom;
    private DateTime outMovedAt;
    private static readonly TimeSpan WalkOutStill = TimeSpan.FromSeconds(5);
    private DateTime walkOutUntil;
    private DateTime nextOutLook;
    /// <summary>Down on the ground near the target (or close by on foot): the rest on foot, no mount, no flying.</summary>
    private bool onFootRest;
    /// <summary>Coming down didn't work: from here on as before (never getting off in the air beside the target, though).</summary>
    private bool indoorsOff;
    private bool landFirstLooked;
    private bool hoverChecked;
    private bool dropRefusedNoted;
    private Descent descent;
    private Vector3 descentTo;
    private DateTime descentSince;
    private int descentPaths;
    private DateTime dropAt;
    private bool getOffRetried;

    private void ResetIndoors(bool trip)
    {
        if (trip)
        {
            roofOverTarget = null;
            floorLooked = false;
            floorAtTarget = null;
        }
        startLooked = false;
        walkingOut = false;
        indoorPathAsked = false;
        indoorPath = null;
        outSearch = null;
        walkOutTo = null;
        onFootRest = false;
        indoorsOff = false;
        landFirstLooked = false;
        hoverChecked = false;
        dropRefusedNoted = false;
        descent = Descent.None;
    }

    // Ask once for the real walk. It can reach an indoor goal or show us the door towards an outdoor one.
    private bool TryIndoorWalk(Vector3 me, Vector3 target, DateTime now)
    {
        if (!indoorPathAsked)
        {
            indoorPathAsked = true;
            indoorPathGoal = target;
            indoorPathSince = now;
            indoorPath = Navigator.GroundPath(me, target);
            if (indoorPath != null && walkingTo != null)
            {
                Navigator.Stop();
                walkingTo = null;
            }
        }
        if (indoorPath is not { } task) return false;
        if (!task.IsCompleted && now - indoorPathSince < IndoorPatience)
        {
            Status = L($"Checking the walk to {what}");
            return true;
        }
        indoorPath = null;
        if (!task.IsCompletedSuccessfully || Vector3.Distance(indoorPathGoal, target) > 1f) return false;
        var path = task.Result;
        if (path.Count == 0 || Vector3.Distance(path[0], me) > Landing.RightAbove) return false;
        if (!Landing.IndoorWalk(path, target, range, RoofOver, out var exit))
        {
            if (exit is not { } outside) return false;
            walkOutTo = outside;
            outMovedFrom = me;
            outMovedAt = now;
            Note($"{what}: following the walk out to open sky at {Where(outside)}");
            return false;
        }

        walkingOut = false;
        outSearch = null;
        walkOutTo = null;
        if (Services.Condition[ConditionFlag.Mounted])
            StartDescent(me, $"the ground route to {what} stays under cover; getting off here");
        else
        {
            onFootRest = true;
            Note($"{what}: the ground route stays under cover; walking to the target");
        }
        return true;
    }

    /// <summary>These rules apply: not carrying something on foot, not on a quest mount, not under water, and coming down hasn't failed.</summary>
    private bool IndoorsApplies => RoofAware && !OnFoot && !KeepMount && !NoFly && !indoorsOff && !Services.Condition[ConditionFlag.Diving];

    /// <summary>Walking out of a building, or the rest of the way on foot after coming down: no mount, no flying.</summary>
    private bool StayOnFoot => walkingOut || onFootRest;

    /// <summary>Do not force a descent through the roof while approaching a covered goal.</summary>
    private bool ApproachingCover => IndoorsApplies && roofOverTarget == true && !onFootRest && Services.Condition[ConditionFlag.Mounted];

    /// <summary>In the air and not right above the spot: getting off here would drop the character beside it.</summary>
    private static bool InAirBeside(Vector3 me, Vector3 spot)
        => Services.Condition[ConditionFlag.InFlight] && !Landing.RightAboveIt(me, spot);

    /// <summary>Something solid straight above the spot (a roof, a ceiling, a floor above), looking up from above head height.</summary>
    internal static bool RoofOver(Vector3 at)
        => BGCollisionModule.RaycastMaterialFilter(at + new Vector3(0, Landing.RoofLookFrom, 0), Vector3.UnitY, out _, Landing.RoofLookUp);

    /// <summary>Whether a roof is over the target: looked at when its real position is first in view (again only when it moved far).</summary>
    private void LookForRoof(Vector3 real)
    {
        if (!IndoorsApplies || roofOverTarget != null && Vector3.Distance(roofFor, real) <= 5f) return;
        roofFor = real;
        roofOverTarget = RoofOver(real);
        Note($"{what}: {(roofOverTarget == true ? "a roof over the target" : "the target is in the open")} at {Where(real)}");
    }

    /// <summary>
    /// Walk out before mounting, or approach a nearby covered target on foot. True when it took the tick.
    /// </summary>
    private bool Indoors(Vector3 me, Vector3 target)
    {
        if (!IndoorsApplies) return false;
        var now = DateTime.UtcNow;

        // The planner can retry a blocked departure on foot. A flight across disconnected ground still needs a way outside.
        if (!startLooked)
        {
            startLooked = true;
            // The way out is for the mount that follows: where none can be called, the walk goes straight for the target.
            if (!Services.Condition[ConditionFlag.InFlight] && Nav.OwnNavigator.MayRideIn(territory) && RoofOver(me))
            {
                walkingOut = true;
                walkOutUntil = now + WalkOutLimit;
                nextOutLook = now + OutLookEvery;
                walkOutTo = null;
                outMovedFrom = me;
                outMovedAt = now;
                Note($"{what}: starting under a roof at {Where(me)}");
            }
        }
        if (walkingOut)
        {
            if (!Services.Condition[ConditionFlag.InFlight] && TryIndoorWalk(me, target, now)) return true;
            // The walk may be missing, fully covered but incomplete, or late. Search locally only then.
            if (walkOutTo == null && outSearch == null) outSearch = new LandingSearch(me);
            if (outSearch is { Done: false })
            {
                outSearch.Step(p => Navigator.NearestPoint(p, 3f, 10f), RoofOver);
                if (!outSearch.Done) return true;
                walkOutTo = outSearch.Found;
                outMovedFrom = me;
                outMovedAt = now;
                Note(walkOutTo is { } found
                    ? $"{what}: walking out to the nearest open spot, {Vector3.Distance(me, found):0} yalms away at {Where(found)}"
                    : $"{what}: no open spot within {Landing.Radii[^1]:0} yalms; walking out towards the target");
                return true;
            }
            // No headway to the open spot (pushing against a wall): the spot is dropped and the walk out goes on as
            // before, on foot towards the target, looking for the sky, within its time.
            if (Vector3.Distance(me, outMovedFrom) > 1.5f)
            {
                outMovedFrom = me;
                outMovedAt = now;
            }
            else if (walkOutTo != null && now - outMovedAt > WalkOutStill)
                return DropOpenSpot($"no headway to the open spot for {WalkOutStill.TotalSeconds:0} seconds at {Where(me)}");
            // At the open spot: look for the sky now.
            if (walkOutTo is { } spotOut && Landing.Flat(me, spotOut) <= 2f) nextOutLook = now;
            if (now < nextOutLook) return false;
            nextOutLook = now + OutLookEvery;
            var open = !RoofOver(me);
            if (!open && now < walkOutUntil)
            {
                // The walk to a spot at the roof's edge ends up to a yalm short of it, still under cover: asked for again it would go nowhere.
                if (walkOutTo is { } edge && walkingTo is { } sent && Landing.Flat(sent, edge) <= 1f && Landing.Flat(me, edge) <= 2f
                    && !Navigator.Busy && Navigator.Failure == null)
                    return DropOpenSpot($"still under the roof at the end of the walk to the open spot, at {Where(me)}");
                return false;
            }
            walkingOut = false;
            walkOutTo = null;
            Note(open
                ? $"{what}: out in the open at {Where(me)}; on as usual"
                : $"{what}: still under a roof after {WalkOutLimit.TotalSeconds:0} seconds on foot, at {Where(me)}; on as usual");
            // The walk out stops, so the mount-up (when it's far) comes next.
            Navigator.Stop();
            walkingTo = null;
            return true;
        }

        if (roofOverTarget != true || onFootRest) return false;
        var mounted = Services.Condition[ConditionFlag.Mounted];
        var away = Vector3.Distance(me, target);

        // Close by on the ground at about its level: straight in on foot.
        if (!Services.Condition[ConditionFlag.InFlight] && away <= RideFrom && me.Y - target.Y <= MaxRise)
        {
            if (mounted)
            {
                StartDescent(me, $"the target is under a roof {away:0} yalms away; getting off here and walking in");
                return true;
            }
            onFootRest = true;
            Note($"{what}: the target is under a roof {away:0} yalms away; walking in on foot");
            return false;
        }
        // Leave the flight and its joined walk to the planner, even when the target comes into view mid-flight.
        return false;
    }

    /// <summary>The open spot is given up, and the walk out goes on: a search round here if there was none yet, else towards the target. Takes the tick.</summary>
    private bool DropOpenSpot(string why)
    {
        walkOutTo = null;
        Note($"{what}: {why}; walking out {(outSearch == null ? "by another open spot" : "towards the target")}");
        Navigator.Stop();
        walkingTo = null;
        return true;
    }

    // NAV-LEGACY W20: air-arrival fallback. See .scratch/nav-cut/leftovers.md.
    /// <summary>
    /// A walkable floor point near the target to come down on when Dismount won't land where the character hovers: the
    /// floor at the target when it's a yalm or more away from here, else the nearest walkable point of a 3-yalm ring
    /// around the target at its height that is that far away.
    /// </summary>
    private Vector3? LandingNear(Vector3 me, Vector3 target)
    {
        if (FloorAt(target) is { } at && Landing.Flat(me, at) >= 1f) return at;
        Vector3? best = null;
        foreach (var p in Landing.Ring(target, 3f))
            if (Navigator.NearestPoint(p, 1.5f, 2f) is { } q && MathF.Abs(q.Y - target.Y) <= 2f && Landing.Flat(me, q) >= 1f
                && (best is not { } b || Landing.Flat(me, q) < Landing.Flat(me, b)))
                best = q;
        return best;
    }

    // NAV-LEGACY W20: air-arrival fallback. See .scratch/nav-cut/leftovers.md.
    /// <summary>
    /// Stuck on a mount near a target under a roof: come
    /// down on the floor right below, when it's open sky here and that floor is at about the target's level, and walk
    /// the rest. True when it started that.
    /// </summary>
    private bool LandWhereStuck(Vector3 me, Vector3 target)
    {
        if (!hoverChecked && ApproachingCover && descent == Descent.None && Services.Condition[ConditionFlag.InFlight]
            && Landing.Flat(me, target) <= StuckLandWithin)
        {
            hoverChecked = true;
            if (Navigator.OpenGroundNear(target, FloorBelow(me, target)) is { } open)
            {
                StartDescent(open, $"coming down on open ground at {Where(open)}, then walking under cover");
                return true;
            }
        }
        if (!IndoorsApplies || roofOverTarget != true || onFootRest || descent != Descent.None) return false;
        if (!Services.Condition[ConditionFlag.Mounted] || Landing.Flat(me, target) > StuckLandWithin || RoofOver(me)) return false;
        if (FloorBelow(me, target) is not { } below || MathF.Abs(below.Y - target.Y) > Landing.MaxHeightOff || RoofOver(below)) return false;
        StartDescent(below, $"stuck {Landing.Flat(me, target):0} yalms from the target under a roof; coming down right here at {Where(below)}, then walking in");
        return true;
    }

    // NAV-LEGACY W20: air-arrival fallback. See .scratch/nav-cut/leftovers.md.
    /// <summary>
    /// Arriving in the air beside the target (not right above it): getting off drops straight down, so when there's no
    /// floor right below at the target's height (a platform's edge, the water below), the floor at the target is come
    /// down on first. Looked at once per walk. True when it started that.
    /// </summary>
    private bool LandFirst(Vector3 me, Vector3 target, Vector3? seen)
    {
        if (seen == null || landFirstLooked || !IndoorsApplies || !InAirBeside(me, target)) return false;
        landFirstLooked = true;
        if (Navigator.NearestPoint(new Vector3(me.X, target.Y, me.Z), 0.5f, FloorBelowWithin) != null) return false;
        if (FloorAt(target) is not { } floor) return false;
        StartDescent(floor, $"arriving in the air {Landing.Flat(me, target):0.0} yalms beside the target with no floor right below at its height; coming down on the floor at it, {Where(floor)}, first");
        return true;
    }

    /// <summary>
    /// The floor right at the target: the walkable point nearest it (2 yalms around, 3 up or down), else the nearest point
    /// of the first ring at its height. Looked for once per target.
    /// </summary>
    private Vector3? FloorAt(Vector3 target)
    {
        if (floorLooked && Vector3.Distance(floorFor, target) < 1f) return floorAtTarget;
        floorLooked = true;
        floorFor = target;
        floorAtTarget = Navigator.NearestPoint(target, 2f, 3f);
        if (floorAtTarget == null)
        {
            Vector3? best = null;
            foreach (var p in Landing.Ring(target, Landing.Radii[0]))
                if (Navigator.NearestPoint(p, 3f, 1.5f) is { } q && MathF.Abs(q.Y - target.Y) <= 1.5f
                    && (best is not { } b || Vector3.Distance(q, target) < Vector3.Distance(b, target)))
                    best = q;
            floorAtTarget = best;
        }
        Note($"{what}: the floor at the target: {(floorAtTarget is { } at ? Where(at) : "none found")}");
        return floorAtTarget;
    }

    // NAV-LEGACY W20: air-arrival fallback. See .scratch/nav-cut/leftovers.md.
    /// <summary>The floor below the character: at the target's height first (not the roof over it), else whatever is below.</summary>
    private static Vector3? FloorBelow(Vector3 me, Vector3 target)
        => Navigator.NearestPoint(new Vector3(me.X, target.Y, me.Z), 4f, Landing.MaxHeightOff) ?? Navigator.NearestPoint(me, 4f, 80f);

    /// <summary>
    /// Comes down on a floor point and gets off there: flying, the path goes down to it (getting off in the air only
    /// right above it); on the ground, getting off right away. Then the rest is on foot.
    /// </summary>
    private void StartDescent(Vector3 at, string why)
    {
        Note($"{what}: {why}");
        Navigator.Stop();
        walkingTo = null;
        landingSince = default;
        descentTo = at;
        descentSince = DateTime.UtcNow;
        descentPaths = 0;
        dropAt = default;
        getOffRetried = false;
        if (Services.Condition[ConditionFlag.InFlight])
        {
            descent = Descent.Down;
            descentPaths++;
            MoveTo(at, true);
        }
        else if (Services.Condition[ConditionFlag.Mounted])
        {
            descent = Descent.GettingOff;
            GetOff();
        }
        else EndDescent(at);
    }

    // NAV-LEGACY W19: low-hover Dismount, drop and re-path parts (vnavmesh kept hovering); keep GettingOff. See .scratch/nav-cut/leftovers.md.
    /// <summary>Coming down and getting off. True while it takes the tick.</summary>
    private bool TickDescent(Vector3 me)
    {
        var now = DateTime.UtcNow;
        Status = L($"Coming down near {what}");
        switch (descent)
        {
            case Descent.Down:
                if (!Services.Condition[ConditionFlag.InFlight])
                {
                    Navigator.Stop();
                    if (!Services.Condition[ConditionFlag.Mounted]) { EndDescent(me); return true; }
                    Note($"{what}: down on the ground at {Where(me)}; getting off");
                    descent = Descent.GettingOff;
                    descentSince = now;
                    // Getting off high above the spot finishes by itself once down; landing from a low hover needs one more press.
                    GetOff();
                    return true;
                }
                if (now - descentSince > DescentPatience)
                {
                    Note($"[!] {what}: couldn't come down at {Where(descentTo)} within {DescentPatience.TotalSeconds:0} seconds (still {me.Y - descentTo.Y:0} yalms up); going on as before");
                    descent = Descent.None;
                    indoorsOff = true;
                    Navigator.Stop();
                    walkingTo = null;
                    return true;
                }
                // Hovering low over the spot (a flight that ended without touching down): Dismount lands from here, as
                // GatherBuddyReborn does within 3 yalms of the ground. Provenance's own navigation lands at the end of its
                // flight itself: nothing is pressed over it while it runs.
                if (Landing.Flat(me, descentTo) <= LandingSpotReach && MathF.Abs(me.Y - descentTo.Y) < Landing.LowHover && !Navigator.Busy)
                {
                    if (dropAt == default || now - dropAt > LandAgainAfter)
                    {
                        if (dropAt == default) Note($"{what}: hovering {me.Y - descentTo.Y:0.#} yalms above {Where(descentTo)}; landing");
                        Navigator.Stop();
                        dropAt = now;
                        GetOff();
                    }
                    return true;
                }
                if (Navigator.Busy) return true;
                // The flight stopped short of touching down: right above the spot, getting off brings the mount straight
                // down onto it.
                if (Landing.RightAboveIt(me, descentTo))
                {
                    if (dropAt == default || now - dropAt > DropAgainAfter)
                    {
                        Note($"{what}: right above {Where(descentTo)}, {me.Y - descentTo.Y:0.#} yalms up; getting off (the mount comes straight down onto it)");
                        dropAt = now;
                        GetOff();
                    }
                    return true;
                }
                if (descentPaths < DescentPaths)
                {
                    descentPaths++;
                    Note($"descent retry {descentPaths} of {DescentPaths}");
                    MoveTo(descentTo, true);
                }
                return true;

            case Descent.GettingOff:
                if (!Services.Condition[ConditionFlag.Mounted]) { EndDescent(me); return true; }
                if (now - descentSince < GetOffAgainAfter) return true;
                if (!getOffRetried)
                {
                    getOffRetried = true;
                    descentSince = now;
                    GetOff();
                    return true;
                }
                Note($"{what}: still mounted after getting off twice; going on mounted, on the ground");
                EndDescent(me);
                return true;
        }
        return false;
    }

    private void EndDescent(Vector3 me)
    {
        descent = Descent.None;
        onFootRest = true;
        walkingTo = null;
        landingSince = default;
        Note($"{what}: on the ground at {Where(me)}; the rest on foot");
    }

    /// <summary>General action "Dismount", when the game allows it now (from the air the mount comes straight down first).</summary>
    internal static void GetOff()
    {
        var am = ActionManager.Instance();
        if (am != null && am->GetActionStatus(ActionType.GeneralAction, Dismount) == 0) am->UseAction(ActionType.GeneralAction, Dismount);
    }
}
