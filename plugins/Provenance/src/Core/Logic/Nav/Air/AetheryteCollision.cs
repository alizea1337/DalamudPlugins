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

    private readonly Vector3 marker;
    private readonly float reach;
    private readonly List<(List<Face> Faces, bool BoundsHoldMarker)> pieces = new();
    private readonly List<float> exits = new();
    private const float SamePoint = 0.001f;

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
            if (faces.Count > 0) pieces.Add((faces, placement.Bounds.Holds(marker)));
        }
    }

    /// <summary>
    /// Step sideways out of the crystal at its marker's height, then up or down into the candidate.
    /// Crystals can have several nested, open-ended shells. Each side passed on exit needs an
    /// opposing side around the marker in the same collider. The vertical leg must clear every face.
    /// </summary>
    public bool CanReach(Vector3 point)
    {
        var beside = point with { Y = marker.Y };
        var direction = beside - marker;
        var opposite = direction == Vector3.Zero ? marker : marker - Vector3.Normalize(direction) * reach;
        foreach (var (faces, boundsHoldMarker) in pieces)
        {
            if (point.Y != marker.Y)
                foreach (var face in faces)
                {
                    if (!ZoneScene.Crosses(beside, point, face.A, face.B, face.C, out var at)) continue;
                    if (Vector3.DistanceSquared(at, beside) > SamePoint * SamePoint || face.Faces(point - beside)) return false;
                }
            if (direction == Vector3.Zero) continue;
            var through = ExitsBeforeEntry(faces, beside, out var entered);
            if (entered) return false;
            if (through > 0 && (!boundsHoldMarker || ExitsBeforeEntry(faces, opposite, out _) < through)) return false;
        }
        return true;
    }

    // Count distinct outward faces along the horizontal ray before it enters any solid. A ray
    // through a shared edge can meet two triangles at the same point.
    private int ExitsBeforeEntry(List<Face> faces, Vector3 to, out bool entered)
    {
        var entry = float.PositiveInfinity;
        var direction = to - marker;
        exits.Clear();
        foreach (var face in faces)
        {
            if (!ZoneScene.Crosses(marker, to, face.A, face.B, face.C, out var at)) continue;
            var distance = Vector3.Distance(at, marker);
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
