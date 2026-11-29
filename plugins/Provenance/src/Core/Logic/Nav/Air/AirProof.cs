using System;
using System.Collections.Generic;
using System.Numerics;

namespace Provenance.Core.Logic.Nav.Air;

/// <summary>What <see cref="AirProof.Check"/> found on one path.</summary>
/// <param name="Crossings">Legs that go through a triangle the proof's own reading holds solid.</param>
/// <param name="Clearance">The least distance from the path to anything solid, in yalms (no more than the reach that was asked for).</param>
/// <param name="UnderGround">
/// Points on the path that are in the inside of the ground: the underside of a floor straight above them and no
/// floor to be on straight below (see <see cref="AirProof.Under"/>).
/// </param>
/// <param name="Roofed">
/// Points that have the underside of a floor straight above them and a floor below: on a level of the zone that
/// lies under another one. Not a fault, but worth a look where it was not expected.
/// </param>
/// <param name="Worst">Where the first crossing is; without one, where the path comes closest to something solid.</param>
/// <param name="FlyThrough">
/// Legs through a surface the proof's reading lets a flyer through (a wall that stops walkers only, the unseen roof
/// or exit of a diving zone, a mark for fishing): allowed, and counted so that how much a map leans on that reading
/// is seen.
/// </param>
/// <param name="DiveEntries">Legs through the top of water one can dive into: allowed only where a path may dive.</param>
/// <param name="WaterCrossings">Legs through the top of water one can't dive into: never allowed.</param>
/// <param name="UnderTerrain">
/// Points whose first surface straight above is a triangle of the zone's terrain facing up: the brief's own test for
/// "under the ground", stricter than <paramref name="UnderGround"/> (a level under another level of terrain counts too).
/// Reported, not judged: whether to judge by it is an open question.
/// </param>
public readonly record struct AirProofResult(int Crossings, float Clearance, int UnderGround, int Roofed, Vector3 Worst,
    int FlyThrough = 0, int DiveEntries = 0, int WaterCrossings = 0, int UnderTerrain = 0)
{
    /// <summary>
    /// Through nothing solid by the proof's reading, never through water one can't dive into, through the top of
    /// divable water only when the path may dive (a flight stays out of all water), not in the inside of the ground,
    /// and kept the given distance from everything solid.
    /// </summary>
    public bool Safe(float clearance, AirMode mode)
        => Crossings == 0 && WaterCrossings == 0 && UnderGround == 0 && Clearance >= clearance
           && (mode == AirMode.Either || DiveEntries == 0);
}

/// <summary>What a triangle is to the proof, by its own reading of the material bits.</summary>
internal enum ProofKind : byte
{
    /// <summary>Not part of the proof's world.</summary>
    None,
    /// <summary>Stops a flyer.</summary>
    Solid,
    /// <summary>A flyer passes it (a wall that stops walkers only, a diving zone's roof or exit, a mark for fishing).</summary>
    FlyThrough,
    /// <summary>The top of water one can't dive into.</summary>
    Water,
    /// <summary>The top of water one can dive into.</summary>
    DiveWater,
}

/// <summary>
/// Checks a path against the zone's triangles themselves, with exact geometry and without the flight map: does a
/// leg go through a solid triangle or the top of water, how close does the path come to something solid, does it run
/// under the ground. It is the judge the map is measured by (in the tests and on the bench), so it reads the
/// material bits on its own (<see cref="KindOf"/>) instead of asking the map's builder what is solid: a triangle the
/// builder lets flyers through is still a crossing here, counted apart. It shares with the map only how a triangle
/// faces.
/// </summary>
internal sealed class AirProof
{
    private readonly ZoneScene scene;
    private readonly float cell, minX, minZ;
    private readonly int width, depth;
    /// <summary>Per cell of a grid over the zone where its triangles start in <see cref="refs"/>.</summary>
    private readonly int[] first;
    /// <summary>A triangle as its placement and its number in the placement's mesh.</summary>
    private readonly (int Instance, int Triangle)[] refs;
    /// <summary>Per entry of <see cref="refs"/>, what the triangle is to the proof.</summary>
    private readonly ProofKind[] kinds;

    /// <summary>
    /// The proof's own reading of a material, written out from the raw bits here instead of asked of the builder or
    /// of <see cref="Surfaces"/>' readings, so that a map can't grade itself: where the builder lets a flyer through
    /// something this reading holds solid, the proof counts a crossing. The bits' names are <see cref="Surfaces"/>'.
    /// </summary>
    internal static ProofKind KindOf(ulong material)
    {
        if ((material & Surfaces.Water) == Surfaces.Water) return (material & Surfaces.Switched) != 0 ? ProofKind.DiveWater : ProofKind.Water;
        if ((material & (Surfaces.WalkersOnly | Surfaces.DiveRoof | Surfaces.DiveExit)) != 0) return ProofKind.FlyThrough;
        // A mark for fishing: the fishing bit, not water, and none of the three collision bits.
        if ((material & Surfaces.Fishing) != 0 && (material & Surfaces.CollisionKinds) == 0) return ProofKind.FlyThrough;
        return ProofKind.Solid;
    }

    /// <param name="cell">Side of the cells the triangles are sorted into, in yalms.</param>
    public AirProof(ZoneScene scene, float cell = 8f)
    {
        this.scene = scene;
        this.cell = cell;
        var bounds = scene.Bounds;
        if (bounds.IsEmpty) bounds = new Box3(Vector3.Zero, Vector3.One);
        minX = bounds.Min.X;
        minZ = bounds.Min.Z;
        width = Math.Max(1, (int)MathF.Floor((bounds.Max.X - minX) / cell) + 1);
        depth = Math.Max(1, (int)MathF.Floor((bounds.Max.Z - minZ) / cell) + 1);
        first = new int[width * depth + 1];

        // Twice over every triangle: once to count how many each cell gets, once to put them there.
        var counts = first;
        Each((int _, int _, ProofKind _, in Vector3 a, in Vector3 b, in Vector3 c) =>
        {
            var (x0, z0, x1, z1) = Cells(a, b, c);
            for (var z = z0; z <= z1; z++)
                for (var x = x0; x <= x1; x++) counts[z * width + x + 1]++;
        });
        for (var i = 0; i < width * depth; i++) first[i + 1] += first[i];
        var all = new (int, int)[first[^1]];
        var allKinds = new ProofKind[first[^1]];
        var next = new int[width * depth];
        Array.Copy(first, next, next.Length);
        Each((int instance, int triangle, ProofKind kind, in Vector3 a, in Vector3 b, in Vector3 c) =>
        {
            var (x0, z0, x1, z1) = Cells(a, b, c);
            for (var z = z0; z <= z1; z++)
                for (var x = x0; x <= x1; x++)
                {
                    allKinds[next[z * width + x]] = kind;
                    all[next[z * width + x]++] = (instance, triangle);
                }
        });
        refs = all;
        kinds = allKinds;
    }

    /// <summary>How many triangles the proof holds solid by every reading (each counted once).</summary>
    public long SolidTriangles { get; private set; }

    private delegate void Visit(int instance, int triangle, ProofKind kind, in Vector3 a, in Vector3 b, in Vector3 c);

    private void Each(Visit visit)
    {
        SolidTriangles = 0;
        var corners = Array.Empty<Vector3>();
        for (var index = 0; index < scene.Instances.Count; index++)
        {
            var at = scene.Instances[index];
            var mesh = scene.Meshes[at.Mesh];
            if (corners.Length < mesh.Vertices.Length) corners = new Vector3[mesh.Vertices.Length];
            for (var v = 0; v < mesh.Vertices.Length; v++) corners[v] = Vector3.Transform(mesh.Vertices[v], at.World);
            for (var t = 0; t < mesh.Materials.Length; t++)
            {
                var kind = KindOf(at.Material(mesh.Materials[t]));
                if (kind == ProofKind.Solid) SolidTriangles++;
                visit(index, t, kind, corners[mesh.Indices[t * 3]], corners[mesh.Indices[t * 3 + 1]], corners[mesh.Indices[t * 3 + 2]]);
            }
        }
    }

    private (int X0, int Z0, int X1, int Z1) Cells(in Vector3 a, in Vector3 b, in Vector3 c)
        => (CellX(MathF.Min(a.X, MathF.Min(b.X, c.X))), CellZ(MathF.Min(a.Z, MathF.Min(b.Z, c.Z))),
            CellX(MathF.Max(a.X, MathF.Max(b.X, c.X))), CellZ(MathF.Max(a.Z, MathF.Max(b.Z, c.Z))));

    private int CellX(float x) => Math.Clamp((int)MathF.Floor((x - minX) / cell), 0, width - 1);
    private int CellZ(float z) => Math.Clamp((int)MathF.Floor((z - minZ) / cell), 0, depth - 1);

    /// <summary>The corners of a triangle in the zone's space, wound so that it faces the side they run counter-clockwise from.</summary>
    private void Corners((int Instance, int Triangle) of, out Vector3 a, out Vector3 b, out Vector3 c)
    {
        var at = scene.Instances[of.Instance];
        var mesh = scene.Meshes[at.Mesh];
        a = Vector3.Transform(mesh.Vertices[mesh.Indices[of.Triangle * 3]], at.World);
        b = Vector3.Transform(mesh.Vertices[mesh.Indices[of.Triangle * 3 + 1]], at.World);
        c = Vector3.Transform(mesh.Vertices[mesh.Indices[of.Triangle * 3 + 2]], at.World);
        if (at.Mirrored) (b, c) = (c, b);
    }

    /// <summary>
    /// Checks a path given as its corners. Distances are measured up to <paramref name="reach"/> yalms (further
    /// away counts as that far). The stretches within <paramref name="endSlack"/> yalms of the two ends are left
    /// out of the clearance (not of the crossings): a path may start and end right beside something.
    /// </summary>
    public AirProofResult Check(IReadOnlyList<Vector3> path, float reach = 3f, float endSlack = 0f)
    {
        var crossings = 0;
        int underGround = 0, roofed = 0, flyThrough = 0, diveEntries = 0, waterCrossings = 0, underTerrain = 0;
        var clearance = reach;
        var worst = Vector3.Zero;
        var crossed = false;
        float total = 0;
        for (var i = 1; i < path.Count; i++) total += Vector3.Distance(path[i - 1], path[i]);

        float walked = 0;
        for (var i = 1; i < path.Count; i++)
        {
            Vector3 p = path[i - 1], q = path[i];
            var length = Vector3.Distance(p, q);
            // The part of this leg that is far enough from both ends of the path to be held to the clearance.
            var from = Math.Clamp((endSlack - walked) / MathF.Max(length, 1e-6f), 0, 1);
            var to = Math.Clamp((total - endSlack - walked) / MathF.Max(length, 1e-6f), 0, 1);
            Vector3 p2 = Vector3.Lerp(p, q, from), q2 = Vector3.Lerp(p, q, to);
            bool hit = false, passHit = false, waterHit = false, diveHit = false;
            var hitAt = p;
            var near = float.PositiveInfinity;
            var nearAt = p;
            Near(p, q, reach, (ProofKind kind, in Vector3 a, in Vector3 b, in Vector3 c) =>
            {
                if (Crosses(p, q, a, b, c, out var at))
                {
                    if (kind == ProofKind.Water) waterHit = true;
                    else if (kind == ProofKind.DiveWater) diveHit = true;
                    else if (kind == ProofKind.FlyThrough) passHit = true;
                    else
                    {
                        if (!hit) hitAt = at;
                        hit = true;
                    }
                    return;
                }
                // Clearance is kept from what is solid by every reading.
                if (kind != ProofKind.Solid || to <= from) return;
                var d = Distance(p2, q2, a, b, c, out var closest);
                if (d >= near) return;
                near = d;
                nearAt = closest;
            });
            if (hit)
            {
                crossings++;
                if (!crossed) worst = hitAt;
                crossed = true;
            }
            if (passHit) flyThrough++;
            if (waterHit) waterCrossings++;
            if (diveHit) diveEntries++;
            if (near < clearance)
            {
                clearance = near;
                if (!crossed) worst = nearAt;
            }

            // Every two yalms along the leg, and at its end: what lies straight above?
            var steps = Math.Max(1, (int)MathF.Ceiling(length / 2f));
            for (var s = i == 1 ? 0 : 1; s <= steps; s++)
            {
                var point = Vector3.Lerp(p, q, (float)s / steps);
                switch (Under(point, out var terrainRoof))
                {
                    case 1: underGround++; break;
                    case 2: roofed++; break;
                }
                if (terrainRoof) underTerrain++;
            }
            walked += length;
        }
        return new AirProofResult(crossings, clearance, underGround, roofed, worst, flyThrough, diveEntries, waterCrossings, underTerrain);
    }

    /// <summary>
    /// Whether a point lies under a floor, by the first surfaces the upright line through it meets above and below:
    /// 0 when what is above is a real ceiling or nothing; 1 when it is the underside of a floor and below the point
    /// there is no floor to be on (the back of an underside, a floor nobody can be on, or nothing): the inside of
    /// the ground; 2 when it is the underside of a floor and below there is a floor: a level under another level.
    /// Floors are made of sheets that don't always meet (a terrace ends, the next begins a step lower and a yalm
    /// further on; a platform's underside is a little smaller than its top), so the answer 1 is only given when
    /// eight spots two yalms round the point say the same; one of them with a floor below makes it 2, one with
    /// nothing but a real ceiling above makes it 0. The zone's own wall and lid and other sheets that only bar the
    /// way say nothing and are passed over.
    /// </summary>
    public int Under(Vector3 point) => Under(point, out _);

    /// <summary>The same, and whether the first surface straight above the point is up-facing terrain (<see cref="UnderTerrainAt"/>).</summary>
    public int Under(Vector3 point, out bool terrainRoof)
    {
        Line(point, out var roofed, out var floored, out terrainRoof);
        if (!roofed) return 0;
        if (floored) return 2;
        for (var i = 0; i < 8; i++)
        {
            var angle = i * MathF.PI / 4;
            Line(point + new Vector3(MathF.Cos(angle) * 2, 0, MathF.Sin(angle) * 2), out roofed, out floored, out _);
            if (!roofed) return 0;
            if (floored) return 2;
        }
        return 1;
    }

    /// <summary>
    /// What the upright line through a point meets first above it (the underside of a floor? terrain facing up?) and
    /// first below it (a floor to be on?).
    /// </summary>
    private void Line(Vector3 point, out bool roofed, out bool floored, out bool terrainRoof)
    {
        float above = float.PositiveInfinity, below = float.NegativeInfinity;
        roofed = false;
        floored = false;
        terrainRoof = false;
        var cellAt = CellZ(point.Z) * width + CellX(point.X);
        for (var r = first[cellAt]; r < first[cellAt + 1]; r++)
        {
            if (kinds[r] != ProofKind.Solid) continue;
            Corners(refs[r], out var a, out var b, out var c);
            // Where the upright line through the point meets the triangle, by the triangle's shadow on the ground.
            var d = (b.Z - c.Z) * (a.X - c.X) + (c.X - b.X) * (a.Z - c.Z);
            if (MathF.Abs(d) < 1e-9f) continue;
            var u = ((b.Z - c.Z) * (point.X - c.X) + (c.X - b.X) * (point.Z - c.Z)) / d;
            var v = ((c.Z - a.Z) * (point.X - c.X) + (a.X - c.X) * (point.Z - c.Z)) / d;
            if (u < 0 || v < 0 || u + v > 1) continue;
            var y = u * a.Y + v * b.Y + (1 - u - v) * c.Y;
            // Two surfaces at one height (the two sides of a thin thing): the one that speaks for free space counts.
            const float Same = 1e-3f;
            if (y > point.Y ? y > above + Same : y < below - Same) continue;
            var at = scene.Instances[refs[r].Instance];
            var mesh = scene.Meshes[at.Mesh];
            var material = at.Material(mesh.Materials[refs[r].Triangle]);
            // Sheets that only bar the way (and the zone's own wall and lid) say nothing. Anything else the line goes
            // through faces up or down, however steep it stands: here the plain sign decides, since the line does cross it.
            if (AirMapBuilder.IsSheet(mesh, at.Origin) || Surfaces.IsZoneWall(material)) continue;
            var up = (b.Z - a.Z) * (c.X - a.X) - (b.X - a.X) * (c.Z - a.Z) > 0;
            if (y > point.Y)
            {
                var terrainUp = up && at.Origin == ColliderOrigin.Terrain;
                roofed = y < above - Same ? up : roofed && up;
                terrainRoof = y < above - Same ? terrainUp : terrainRoof || terrainUp;
                above = MathF.Min(above, y);
            }
            else
            {
                var floor = up && !Surfaces.IsDeadFloor(material);
                floored = y > below + Same ? floor : floored || floor;
                below = MathF.Max(below, y);
            }
        }
    }

    /// <summary>
    /// The brief's own test: whether the first triangle straight above the point (solid, not a sheet or the zone's
    /// wall) is one of the zone's terrain facing up, so that the point lies under the ground's own surface.
    /// </summary>
    public bool UnderTerrainAt(Vector3 point)
    {
        Line(point, out _, out _, out var terrainRoof);
        return terrainRoof;
    }

    /// <summary>The least distance from a point to anything solid by every reading, up to <paramref name="reach"/>.</summary>
    public float Clearance(Vector3 point, float reach = 3f)
    {
        var near = reach;
        Near(point, point, reach, (ProofKind kind, in Vector3 a, in Vector3 b, in Vector3 c) =>
        {
            if (kind == ProofKind.Solid) near = MathF.Min(near, Vector3.Distance(point, Closest(point, a, b, c)));
        });
        return near;
    }

    private delegate void Triangle(ProofKind kind, in Vector3 a, in Vector3 b, in Vector3 c);

    /// <summary>Every triangle that may come within <paramref name="reach"/> of the segment (and some that do not), with what it is to the proof.</summary>
    private void Near(Vector3 p, Vector3 q, float reach, Triangle visit)
    {
        int z0 = CellZ(MathF.Min(p.Z, q.Z) - reach), z1 = CellZ(MathF.Max(p.Z, q.Z) + reach);
        float lowY = MathF.Min(p.Y, q.Y) - reach, highY = MathF.Max(p.Y, q.Y) + reach;
        for (var z = z0; z <= z1; z++)
        {
            // The stretch of X the segment covers while it is in (or within reach of) this row of cells.
            float rowLow = minZ + z * cell - reach, rowHigh = minZ + (z + 1) * cell + reach;
            float xLow, xHigh;
            if (MathF.Abs(q.Z - p.Z) < 1e-6f)
            {
                xLow = MathF.Min(p.X, q.X);
                xHigh = MathF.Max(p.X, q.X);
            }
            else
            {
                float t0 = Math.Clamp((rowLow - p.Z) / (q.Z - p.Z), 0, 1), t1 = Math.Clamp((rowHigh - p.Z) / (q.Z - p.Z), 0, 1);
                float xa = p.X + (q.X - p.X) * t0, xb = p.X + (q.X - p.X) * t1;
                xLow = MathF.Min(xa, xb);
                xHigh = MathF.Max(xa, xb);
            }
            int x0 = CellX(xLow - reach), x1 = CellX(xHigh + reach);
            for (var x = x0; x <= x1; x++)
            {
                var at = z * width + x;
                for (var r = first[at]; r < first[at + 1]; r++)
                {
                    if (kinds[r] == ProofKind.None) continue;
                    Corners(refs[r], out var a, out var b, out var c);
                    if (MathF.Min(a.Y, MathF.Min(b.Y, c.Y)) > highY || MathF.Max(a.Y, MathF.Max(b.Y, c.Y)) < lowY) continue;
                    visit(kinds[r], a, b, c);
                }
            }
        }
    }

    /// <summary>Whether the segment goes through the triangle (from either side), and where.</summary>
    public static bool Crosses(in Vector3 p, in Vector3 q, in Vector3 a, in Vector3 b, in Vector3 c, out Vector3 at)
    {
        at = default;
        Vector3 e1 = b - a, e2 = c - a, d = q - p;
        var h = Vector3.Cross(d, e2);
        var det = Vector3.Dot(e1, h);
        if (MathF.Abs(det) < 1e-12f) return false; // along the triangle's own plane: touching shows as distance nought
        var inv = 1f / det;
        var s = p - a;
        var u = Vector3.Dot(s, h) * inv;
        if (u < 0 || u > 1) return false;
        var k = Vector3.Cross(s, e1);
        var v = Vector3.Dot(d, k) * inv;
        if (v < 0 || u + v > 1) return false;
        var t = Vector3.Dot(e2, k) * inv;
        if (t < 0 || t > 1) return false;
        at = p + d * t;
        return true;
    }

    /// <summary>The least distance between a segment and a triangle that it does not cross, and the point of the segment where it is.</summary>
    public static float Distance(in Vector3 p, in Vector3 q, in Vector3 a, in Vector3 b, in Vector3 c, out Vector3 onSegment)
    {
        var best = Vector3.DistanceSquared(p, Closest(p, a, b, c));
        onSegment = p;
        var other = Vector3.DistanceSquared(q, Closest(q, a, b, c));
        if (other < best)
        {
            best = other;
            onSegment = q;
        }
        for (var edge = 0; edge < 3; edge++)
        {
            Between(p, q, edge == 0 ? a : edge == 1 ? b : c, edge == 0 ? b : edge == 1 ? c : a, out var on, out var onEdge);
            other = Vector3.DistanceSquared(on, onEdge);
            if (other >= best) continue;
            best = other;
            onSegment = on;
        }
        return MathF.Sqrt(best);
    }

    /// <summary>The point of a triangle nearest to a point (found by which corner, edge or face the point lies over).</summary>
    public static Vector3 Closest(in Vector3 p, in Vector3 a, in Vector3 b, in Vector3 c)
    {
        Vector3 ab = b - a, ac = c - a, ap = p - a;
        float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0) return a;
        var bp = p - b;
        float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3) return b;
        var vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0) return a + ab * (d1 / (d1 - d3));
        var cp = p - c;
        float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6) return c;
        var vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0) return a + ac * (d2 / (d2 - d6));
        var va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) return b + (c - b) * ((d4 - d3) / (d4 - d3 + (d5 - d6)));
        var sum = va + vb + vc;
        if (MathF.Abs(sum) < 1e-20f) return a;
        return a + ab * (vb / sum) + ac * (vc / sum);
    }

    /// <summary>The two points, one on each segment, that are nearest to each other.</summary>
    private static void Between(in Vector3 p1, in Vector3 q1, in Vector3 p2, in Vector3 q2, out Vector3 on1, out Vector3 on2)
    {
        Vector3 d1 = q1 - p1, d2 = q2 - p2, r = p1 - p2;
        float a = Vector3.Dot(d1, d1), e = Vector3.Dot(d2, d2), f = Vector3.Dot(d2, r);
        float s, t;
        if (a <= 1e-12f && e <= 1e-12f)
        {
            on1 = p1;
            on2 = p2;
            return;
        }
        if (a <= 1e-12f)
        {
            s = 0;
            t = Math.Clamp(f / e, 0, 1);
        }
        else
        {
            var c = Vector3.Dot(d1, r);
            if (e <= 1e-12f)
            {
                t = 0;
                s = Math.Clamp(-c / a, 0, 1);
            }
            else
            {
                var b = Vector3.Dot(d1, d2);
                var denominator = a * e - b * b;
                s = denominator > 1e-12f ? Math.Clamp((b * f - c * e) / denominator, 0, 1) : 0;
                t = (b * s + f) / e;
                if (t < 0)
                {
                    t = 0;
                    s = Math.Clamp(-c / a, 0, 1);
                }
                else if (t > 1)
                {
                    t = 1;
                    s = Math.Clamp((b - c) / a, 0, 1);
                }
            }
        }
        on1 = p1 + d1 * s;
        on2 = p2 + d2 * t;
    }
}
