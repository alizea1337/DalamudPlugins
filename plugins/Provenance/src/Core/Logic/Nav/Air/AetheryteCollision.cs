using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;

namespace Provenance.Core.Logic.Nav.Air;

/// <summary>The solid faces within snapping distance of one crystal, while its flight region is chosen.</summary>
internal sealed class AetheryteCollision
{
    private readonly record struct Face(Vector3 A, Vector3 B, Vector3 C)
    {
        public bool Faces(Vector3 direction) => Vector3.Dot(Vector3.Cross(B - A, C - A), direction) < 0;
    }

    private readonly record struct Piece(List<Face> Faces, bool BoundsHoldMarker, bool HoldsMarker);

    private readonly Vector3 marker;
    private readonly float reach;
    private readonly List<Piece> pieces = new();
    private readonly List<float> exits = new();
    private const float SamePoint = 0.001f;

    /// <summary>
    /// How far above its marker the way out of a crystal may start, in yalms. Some crystals' markers lie a little
    /// inside their own plinth, under a raised rim (Shaaloani's three): out at the marker's height every way runs
    /// into the rim, so the way out may first rise through the plinth's top, up to about a character's height.
    /// </summary>
    private static readonly float[] Rises = { 0f, 0.5f, 1f, 1.5f, 2f };

    private static readonly Vector3[] Level = { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitZ };

    public AetheryteCollision(ZoneScene scene, Vector3 marker, float reach, CancellationToken cancel)
    {
        this.marker = marker;
        this.reach = reach;
        var bounds = new Box3(marker, marker).Grown(reach);
        var hits = new List<int>();
        scene.InstancesTouching(bounds, hits);
        foreach (var hit in hits)
        {
            cancel.ThrowIfCancellationRequested();
            var placement = scene.Instances[hit];
            var faces = new List<Face>();
            scene.Triangles(hit, (in Vector3 a, in Vector3 b, in Vector3 c, ulong material) =>
            {
                if (AirMapBuilder.Kind(material, placement.Origin) == AirSolid.Solid && new Box3(a, a).With(b).With(c).Touches(bounds))
                    faces.Add(new(a, b, c));
            });
            if (faces.Count == 0) continue;
            var boundsHold = placement.Bounds.Holds(marker);
            // The marker is inside this collider when the first face met going out level, every way, is passed on the
            // way out: the crystal's own body. A sheet or floor nearby (a cave's roof just over the crystal) is not.
            var holds = boundsHold;
            foreach (var way in Level)
                holds = holds && ExitsBeforeEntry(faces, marker, marker + way * reach, out _) > 0;
            pieces.Add(new(faces, boundsHold, holds));
        }
    }

    /// <summary>
    /// Step sideways out of the crystal, then up or down into the candidate. The step starts at the marker's height,
    /// or a little above it (<see cref="Rises"/>). Any crystal may rise through free air before it steps: the rise
    /// is refused only where it would enter something (a ceiling's underside) or pass through a collider other
    /// than the crystal's own (a roof sheet just over it); faces of the crystal's own collider are passed on the
    /// way out.
    /// Crystals can have several nested, open-ended shells. Each side passed on exit needs an
    /// opposing side around the start in the same collider. The vertical leg must clear every face.
    /// </summary>
    public bool CanReach(Vector3 point)
    {
        foreach (var rise in Rises)
            if (CanReach(point, marker + Vector3.UnitY * rise)) return true;
        return false;
    }

    private bool CanReach(Vector3 point, Vector3 start)
    {
        var beside = point with { Y = start.Y };
        var direction = beside - start;
        var opposite = direction == Vector3.Zero ? start : start - Vector3.Normalize(direction) * reach;
        foreach (var (faces, boundsHoldMarker, holdsMarker) in pieces)
        {
            if (start != marker)
                foreach (var face in faces)
                {
                    if (!ZoneScene.Crosses(marker, start, face.A, face.B, face.C, out var at)) continue;
                    // Only out of the crystal, never into anything, and through nothing else but where the marker touches it.
                    if (face.Faces(Vector3.UnitY) || (!holdsMarker && Vector3.DistanceSquared(at, marker) > SamePoint * SamePoint)) return false;
                }
            if (point.Y != start.Y)
                foreach (var face in faces)
                {
                    if (!ZoneScene.Crosses(beside, point, face.A, face.B, face.C, out var at)) continue;
                    if (Vector3.DistanceSquared(at, beside) > SamePoint * SamePoint || face.Faces(point - beside)) return false;
                }
            if (direction == Vector3.Zero) continue;
            var through = ExitsBeforeEntry(faces, start, beside, out var entered);
            if (entered) return false;
            if (through > 0 && (!boundsHoldMarker || ExitsBeforeEntry(faces, start, opposite, out _) < through)) return false;
        }
        return true;
    }

    // Count distinct outward faces along the level ray before it enters any solid. A ray
    // through a shared edge can meet two triangles at the same point.
    private int ExitsBeforeEntry(List<Face> faces, Vector3 from, Vector3 to, out bool entered)
    {
        var entry = float.PositiveInfinity;
        var direction = to - from;
        exits.Clear();
        foreach (var face in faces)
        {
            if (!ZoneScene.Crosses(from, to, face.A, face.B, face.C, out var at)) continue;
            var distance = Vector3.Distance(at, from);
            if (face.Faces(direction)) entry = MathF.Min(entry, distance);
            else if (distance > SamePoint) exits.Add(distance);
        }
        entered = float.IsFinite(entry);
        exits.Sort();
        var count = 0;
        var last = float.NegativeInfinity;
        foreach (var distance in exits)
        {
            if (distance >= entry) break;
            if (distance - last <= SamePoint) continue;
            count++;
            last = distance;
        }
        return count;
    }
}
