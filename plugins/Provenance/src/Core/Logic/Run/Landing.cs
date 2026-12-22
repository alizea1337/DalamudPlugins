using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Provenance.Core.Logic.Run;

/// <summary>
/// Walking out from under a roof, recognising a covered walk and getting off safely above a floor.
/// </summary>
public static class Landing
{
    /// <summary>The rings searched around a covered target, nearest first, in yalms.</summary>
    public static readonly float[] Radii = { 6f, 10f, 15f, 22f, 30f, 40f };
    /// <summary>Directions sampled on each ring.</summary>
    public const int Directions = 12;
    /// <summary>A landing spot is this far above or below the target at most (more is another floor, or the roof).</summary>
    public const float MaxHeightOff = 10f;
    /// <summary>Within this far of a spot on the ground, the character is right above it.</summary>
    public const float RightAbove = 2f;
    /// <summary>A roof is looked for this far up, starting this far above the spot (above a standing character's head).</summary>
    public const float RoofLookUp = 60f;
    public const float RoofLookFrom = 2f;

    /// <summary>Can this ground route take the player to the covered target without a separate outdoor leg?</summary>
    /// <param name="exit">The first open sample on the walk, even if the goal itself needs a flight.</param>
    public static bool IndoorWalk(IReadOnlyList<Vector3> path, Vector3 target, float range, Func<Vector3, bool> roofOver, out Vector3? exit)
    {
        exit = null;
        // Check corners and the space between them, so a street between two buildings still gets the outdoor approach.
        // Stop at a fixed budget of collision queries on the framework thread.
        var checks = 0;
        for (var i = 1; i < path.Count; ++i)
        {
            var from = path[i - 1];
            var to = path[i];
            var steps = Math.Max(1, (int)MathF.Ceiling(Vector3.Distance(from, to) / 6f));
            for (var step = 1; step <= steps; ++step)
            {
                if (++checks > 32) return false;
                var sample = Vector3.Lerp(from, to, (float)step / steps);
                if (roofOver(sample)) continue;
                exit = sample;
                return false;
            }
        }
        // A partial route, or a point on another floor, cannot confirm an indoor arrival.
        return path.Count > 0 && Vector3.Distance(path[^1], target) <= range;
    }

    /// <summary>A ring's sample points around the target, at its height, a twelfth of a turn apart.</summary>
    public static IEnumerable<Vector3> Ring(Vector3 target, float radius)
    {
        for (var i = 0; i < Directions; i++)
        {
            var angle = i * MathF.Tau / Directions;
            yield return target + new Vector3(MathF.Cos(angle) * radius, 0, MathF.Sin(angle) * radius);
        }
    }

    public static Vector3? OpenApproach(Vector3 floor, IEnumerable<Vector3> candidates,
        Func<Vector3, bool> roofOver, Func<Vector3, Vector3, bool> walkable)
    {
        foreach (var spot in candidates)
            if (MathF.Abs(spot.Y - floor.Y) <= 2f && Flat(spot, floor) >= 3f
                && walkable(spot, floor) && walkable(floor, spot) && !roofOver(spot)) return spot;
        return null;
    }

    /// <summary>Rings farther out searched for a take-off spot when no open spot is a straight walk away (under a camp's tents).</summary>
    public static readonly float[] LaunchRadii = { 9f, 12f, 16f };
    /// <summary>A take-off spot is this far above or below the character at most.</summary>
    public const float LaunchRise = 4f;
    /// <summary>Ways asked for on the ground map at most, one per open spot, nearest first (each is a search on the framework thread).</summary>
    public const int LaunchWays = 4;
    /// <summary>Spots looked at for a roof at most (each is a ray cast on the framework thread).</summary>
    public const int LaunchLooks = 12;
    /// <summary>Spots closer together than this count as one (ring samples snapped onto the same edge).</summary>
    private const float LaunchApart = 1.5f;

    /// <summary>
    /// A walk on the ground from <paramref name="stand"/> to the nearest open spot (no roof over it) that <paramref name="way"/>
    /// reaches, for a take-off that can't start where the character stands. A way that ends short of its spot, or winds more
    /// than twice as far as the spot lies (plus a few yalms), isn't taken.
    /// </summary>
    public static IReadOnlyList<Vector3>? LaunchPath(Vector3 stand, IEnumerable<Vector3> candidates, Func<Vector3, bool> roofOver,
        Func<Vector3, Vector3, IReadOnlyList<Vector3>?> way)
    {
        var asked = 0;
        var looked = new List<Vector3>();
        foreach (var spot in candidates.Where(c => MathF.Abs(c.Y - stand.Y) <= LaunchRise).OrderBy(c => Flat(c, stand)))
        {
            if (looked.Exists(l => Vector3.Distance(l, spot) < LaunchApart)) continue;
            if (looked.Count >= LaunchLooks) break;
            looked.Add(spot);
            if (roofOver(spot)) continue;
            if (++asked > LaunchWays) break;
            if (way(stand, spot) is not { Count: >= 2 } walk || Vector3.Distance(walk[^1], spot) > 1f) continue;
            var length = 0f;
            for (var i = 1; i < walk.Count; i++) length += Vector3.Distance(walk[i - 1], walk[i]);
            if (length <= 2 * Vector3.Distance(stand, spot) + 4f) return walk;
        }
        return null;
    }

    /// <summary>The character is right above the spot: getting off in the air brings it straight down onto it.</summary>
    public static bool RightAboveIt(Vector3 me, Vector3 spot) => Flat(me, spot) < RightAbove;

    /// <summary>Coming down on a floor point: at most this long, and this long while the navigation's own landing is under way.</summary>
    private static readonly TimeSpan DescentPatience = TimeSpan.FromSeconds(12), OwnLandingPatience = TimeSpan.FromSeconds(36);

    /// <summary>Coming down has taken too long. A landing of the navigation's own is let finish, so the mount isn't dropped in the middle of it.</summary>
    public static bool DescentOver(TimeSpan since, bool ownLanding) => since > (ownLanding ? OwnLandingPatience : DescentPatience);

    /// <summary>The distance on the ground (height left out).</summary>
    public static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));

    // NAV-LEGACY W19: low-hover landing. See .scratch/nav-cut/leftovers.md.
    /// <summary>Hovering this close above the floor point (or below it), a flight doesn't touch down by itself: Dismount lands.</summary>
    public const float LowHover = 3f;
}

/// <summary>
/// The search for an open spot to walk to from under a roof, one ring per step so the game isn't asked about every
/// point in one frame: each sample is snapped to the walkable mesh, kept when it's near the target's height and open to
/// the sky, and the search stops at the first ring that has one, taking the one nearest the target (a farther ring's
/// spots are farther away).
/// </summary>
public sealed class LandingSearch
{
    private readonly Vector3 target;
    private readonly List<Vector3> checkedPoints = new();
    private int ring;

    public LandingSearch(Vector3 target) => this.target = target;

    public Vector3 Target => target;
    public bool Done { get; private set; }
    /// <summary>The spot to land on; null when none was found (or not yet).</summary>
    public Vector3? Found { get; private set; }
    /// <summary>Lookups on the walkable mesh and roof checks so far (what the search cost).</summary>
    public int Lookups { get; private set; }
    public int RoofChecks { get; private set; }
    /// <summary>Mesh points left out: a roof over them, or too far above or below the target.</summary>
    public int Covered { get; private set; }
    public int OffLevel { get; private set; }
    /// <summary>Rings searched.</summary>
    public int Rings => ring;

    /// <summary>Searches the next ring.</summary>
    /// <param name="snap">The walkable point near a sample (null when there's none).</param>
    /// <param name="roofOver">Something solid is over the point.</param>
    public void Step(Func<Vector3, Vector3?> snap, Func<Vector3, bool> roofOver)
    {
        if (Done) return;
        Vector3? best = null;
        var bestDistance = float.MaxValue;
        foreach (var sample in Landing.Ring(target, Landing.Radii[ring]))
        {
            Lookups++;
            if (snap(sample) is not { } p) continue;
            // The same mesh point from a neighbouring sample is checked once.
            if (checkedPoints.Exists(c => Vector3.DistanceSquared(c, p) < 1f)) continue;
            checkedPoints.Add(p);
            if (MathF.Abs(p.Y - target.Y) > Landing.MaxHeightOff) { OffLevel++; continue; }
            RoofChecks++;
            if (roofOver(p)) { Covered++; continue; }
            var d = Vector3.Distance(p, target);
            if (d < bestDistance) { best = p; bestDistance = d; }
        }
        ring++;
        if (best != null) Found = best;
        Done = best != null || ring >= Landing.Radii.Length;
    }
}
