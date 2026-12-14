using System;
using System.Collections.Generic;
using System.Numerics;
using Provenance.Core.Logic.Nav.Ground;

namespace Provenance.Core.Logic.Nav.Climb;

/// <summary>
/// The ground a climb is planned on: the zone's own triangles round a tile, not a grid cut from them. A grid rounds
/// every floor up to its cell top and every wall out to its cell edge, which turns a 1.78 yalm ledge into a 1.9 one and
/// eats the narrow ledges puzzles are made of; the triangles keep both exact.
/// <para>
/// The body is an upright capsule. Its radius was measured on 2026-12-14: pressed square into a wall, the character's
/// middle stops 0.50 yalms from the face (0.514 and 0.505 on two presses). Walkable floors never stop the body: a floor
/// only matters where the feet land on it, and its ledge's face (a wall) stops a body that comes at it from the side.
/// </para>
/// </summary>
internal sealed class ExactGround : IClimbGround
{
    /// <summary>The body's radius, measured: see the class summary.</summary>
    public const float Radius = 0.5f;
    private const float Cell = 1f;
    /// <summary>Touching is not hitting: a body this close to a face still has room.</summary>
    private const float Touch = 0.01f;

    private readonly float[] verts;
    private readonly int[] areas;
    private readonly FixVolume[] blocks;
    private readonly float height;
    private readonly float minX, minZ, maxX, maxZ;
    private readonly int columns, rows;
    private readonly List<int>?[] cells;
    // Which triangles a question has looked at already (a triangle sits in every cell it covers), per thread so several
    // jumps can be proved at once.
    [ThreadStatic] private static int[]? seenOnThread;
    [ThreadStatic] private static int stampOnThread;

    /// <param name="verts">Nine numbers per triangle, its corners counter-clockwise seen from the side it faces.</param>
    /// <param name="areas">Each triangle's area as the map builder gives it (dry ground, water, or an obstacle).</param>
    /// <param name="minX">The known ground's west edge; questions beyond the four edges fail.</param>
    public ExactGround(ReadOnlySpan<float> verts, ReadOnlySpan<int> areas, float minX, float minZ, float maxX, float maxZ, FixVolume[] blocks, float height)
    {
        this.verts = verts.ToArray();
        this.areas = areas.ToArray();
        this.blocks = blocks;
        this.height = height;
        (this.minX, this.minZ, this.maxX, this.maxZ) = (minX, minZ, maxX, maxZ);
        columns = Math.Max(1, (int)MathF.Ceiling((maxX - minX) / Cell));
        rows = Math.Max(1, (int)MathF.Ceiling((maxZ - minZ) / Cell));
        cells = new List<int>?[columns * rows];
        for (var t = 0; t < areas.Length; t++)
        {
            var v = t * 9;
            var (x0, x1) = Column(MathF.Min(verts[v], MathF.Min(verts[v + 3], verts[v + 6])), MathF.Max(verts[v], MathF.Max(verts[v + 3], verts[v + 6])), minX, columns);
            var (z0, z1) = Column(MathF.Min(verts[v + 2], MathF.Min(verts[v + 5], verts[v + 8])), MathF.Max(verts[v + 2], MathF.Max(verts[v + 5], verts[v + 8])), minZ, rows);
            for (var z = z0; z <= z1; z++)
                for (var x = x0; x <= x1; x++)
                    (cells[x + z * columns] ??= new List<int>()).Add(t);
        }
    }

    /// <summary>A fresh mark for this thread's look at the triangles.</summary>
    private (int[] Seen, int Stamp) Visit()
    {
        if (seenOnThread is not { } seen || seen.Length < areas.Length) seenOnThread = seen = new int[Math.Max(areas.Length, 1024)];
        if (++stampOnThread == int.MaxValue)
        {
            Array.Clear(seen);
            stampOnThread = 1;
        }
        return (seen, stampOnThread);
    }

    private static (int From, int To) Column(float low, float high, float origin, int count)
        => (Math.Clamp((int)MathF.Floor((low - origin) / Cell), 0, count - 1), Math.Clamp((int)MathF.Floor((high - origin) / Cell), 0, count - 1));

    public int Triangles => areas.Length;

    public bool Covers(float x, float z) => x >= minX && x < maxX && z >= minZ && z < maxZ;

    private static bool Solid(int area) => !GroundTileBuilder.IsDryGround(area) && !GroundTileBuilder.IsWater(area);

    /// <summary>The steepest a surface under the rounded bottom may be and still hold the character, as the map's slope limit.</summary>
    private static readonly float SlopeCos = MathF.Cos(GroundSettings.Game.MaxSlope / 180f * MathF.PI);

    /// <summary>
    /// Where the body's bottom ball comes to rest on one dry floor triangle when lowered from <paramref name="top"/> to
    /// <paramref name="bottom"/> over the point: the feet's height then, or null when it doesn't touch the triangle in that
    /// range, touches it already at the top, or touches it on a slope too steep to hold. The ball rests on a plank's edge
    /// with its middle past the edge, which is how the character stands on boards and lips narrower than itself.
    /// </summary>
    private float? Rest(int t, float x, float z, float top, float bottom)
    {
        if (!GroundTileBuilder.IsDryGround(areas[t])) return null;
        var v = t * 9;
        var a = new Vector3(verts[v], verts[v + 1], verts[v + 2]);
        var b = new Vector3(verts[v + 3], verts[v + 4], verts[v + 5]);
        var c = new Vector3(verts[v + 6], verts[v + 7], verts[v + 8]);
        if (MathF.Max(a.X, MathF.Max(b.X, c.X)) < x - Radius || MathF.Min(a.X, MathF.Min(b.X, c.X)) > x + Radius
            || MathF.Max(a.Z, MathF.Max(b.Z, c.Z)) < z - Radius || MathF.Min(a.Z, MathF.Min(b.Z, c.Z)) > z + Radius
            || MathF.Max(a.Y, MathF.Max(b.Y, c.Y)) < bottom - 0.01f || MathF.Min(a.Y, MathF.Min(b.Y, c.Y)) > top + 0.01f) return null;
        // Facing up only: an underside never holds anything.
        if (Vector3.Cross(b - a, c - a).Y <= 0) return null;
        Vector3 Ball(float feet) => new(x, feet + Radius, z);
        float Gap(float feet) => Vector3.Distance(Ball(feet), Closest(Ball(feet), a, b, c)) - Radius;
        if (Gap(top) <= 0) return null;
        // The gap along the drop is convex: find its least, then the highest height where the ball just touches.
        float low = bottom, high = top;
        for (var i = 0; i < 24; i++)
        {
            var m1 = low + (high - low) / 3;
            var m2 = high - (high - low) / 3;
            if (Gap(m1) < Gap(m2)) high = m2;
            else low = m1;
        }
        var deepest = (low + high) / 2;
        if (Gap(deepest) > 0) return null;
        float hit = deepest, free = top;
        for (var i = 0; i < 20; i++)
        {
            var mid = (hit + free) / 2;
            if (Gap(mid) <= 0) hit = mid;
            else free = mid;
        }
        var ball = Ball(free);
        var normal = Vector3.Normalize(ball - Closest(ball, a, b, c));
        return normal.Y >= SlopeCos ? free : null;
    }

    public bool Floor(Vector3 at, float tolerance, out float floor)
    {
        // The ball is lowered from the top of the range: the first floor it rests on is the one the character is on.
        floor = float.NegativeInfinity;
        if (!Covers(at.X, at.Z)) return false;
        var top = at.Y + tolerance;
        var bottom = at.Y - tolerance;
        var (seen, stamp) = Visit();
        var (x0, x1) = Column(at.X - Radius, at.X + Radius, minX, columns);
        var (z0, z1) = Column(at.Z - Radius, at.Z + Radius, minZ, rows);
        for (var z = z0; z <= z1; z++)
            for (var x = x0; x <= x1; x++)
            {
                if (cells[x + z * columns] is not { } list) continue;
                foreach (var t in list)
                {
                    if (seen[t] == stamp) continue;
                    seen[t] = stamp;
                    if (Rest(t, at.X, at.Z, top, bottom) is { } y && y > floor) floor = y;
                }
            }
        return floor > float.NegativeInfinity;
    }

    public void Floors(float x, float z, List<float> heights)
    {
        heights.Clear();
        if (!Covers(x, z)) return;
        // Every storey: lower the ball from above the zone, rest, and go on from just under each floor found.
        var top = float.MaxValue;
        var (seen, stamp) = Visit();
        var (x0, x1) = Column(x - Radius, x + Radius, minX, columns);
        var (z0, z1) = Column(z - Radius, z + Radius, minZ, rows);
        var candidates = new List<int>();
        for (var cz = z0; cz <= z1; cz++)
            for (var cx = x0; cx <= x1; cx++)
                if (cells[cx + cz * columns] is { } list)
                    foreach (var t in list)
                        if (seen[t] != stamp) { seen[t] = stamp; candidates.Add(t); }
        var highest = float.NegativeInfinity;
        var lowest = float.PositiveInfinity;
        foreach (var t in candidates)
            for (var k = 0; k < 9; k += 3)
            {
                highest = MathF.Max(highest, verts[t * 9 + k + 1]);
                lowest = MathF.Min(lowest, verts[t * 9 + k + 1]);
            }
        top = highest + 0.01f;
        while (top > lowest - 0.01f)
        {
            float? best = null;
            foreach (var t in candidates)
                if (Rest(t, x, z, top, lowest - 0.01f) is { } y && (best == null || y > best)) best = y;
            if (best is not { } found) break;
            heights.Add(found);
            // Under this floor the next one must leave the body room: a body's height below.
            top = found - height;
        }
        heights.Reverse();
    }

    public bool Clear(Vector3 feet, float horizontalPad, float verticalPad)
    {
        var r = Radius + horizontalPad;
        // The lowest ball's bottom is at the feet (less the pad), the highest ball's top at the head (plus the pad).
        var low = feet.Y - verticalPad + 0.02f + r;
        var high = MathF.Max(low, feet.Y + height + verticalPad - 0.02f - r);
        foreach (var blocked in blocks)
            if (blocked.TouchesBody(feet, r, feet.Y - verticalPad, feet.Y + height + verticalPad)) return false;
        if (feet.X - r < minX || feet.X + r >= maxX || feet.Z - r < minZ || feet.Z + r >= maxZ) return false;
        var (x0, x1) = Column(feet.X - r, feet.X + r, minX, columns);
        var (z0, z1) = Column(feet.Z - r, feet.Z + r, minZ, rows);
        var balls = Math.Max(1, (int)MathF.Ceiling((high - low) / (r * 0.5f)));
        var reach = (r - Touch) * (r - Touch);
        var (seen, stamp) = Visit();
        for (var z = z0; z <= z1; z++)
            for (var x = x0; x <= x1; x++)
            {
                if (cells[x + z * columns] is not { } list) continue;
                foreach (var t in list)
                {
                    if (seen[t] == stamp) continue;
                    seen[t] = stamp;
                    if (!Solid(areas[t])) continue;
                    var v = t * 9;
                    var a = new Vector3(verts[v], verts[v + 1], verts[v + 2]);
                    var b = new Vector3(verts[v + 3], verts[v + 4], verts[v + 5]);
                    var c = new Vector3(verts[v + 6], verts[v + 7], verts[v + 8]);
                    if (MathF.Max(a.Y, MathF.Max(b.Y, c.Y)) < low - r || MathF.Min(a.Y, MathF.Min(b.Y, c.Y)) > high + r) continue;
                    if (MathF.Max(a.X, MathF.Max(b.X, c.X)) < feet.X - r || MathF.Min(a.X, MathF.Min(b.X, c.X)) > feet.X + r) continue;
                    if (MathF.Max(a.Z, MathF.Max(b.Z, c.Z)) < feet.Z - r || MathF.Min(a.Z, MathF.Min(b.Z, c.Z)) > feet.Z + r) continue;
                    for (var k = 0; k <= balls; k++)
                    {
                        var centre = new Vector3(feet.X, low + (high - low) * k / balls, feet.Z);
                        if (Vector3.DistanceSquared(centre, Closest(centre, a, b, c)) < reach) return false;
                    }
                }
            }
        return true;
    }

    /// <summary>The distance from a point to the nearest solid triangle, up to <paramref name="within"/>.</summary>
    public float SolidGap(Vector3 p, float within)
    {
        var best = within;
        var (x0, x1) = Column(p.X - within, p.X + within, minX, columns);
        var (z0, z1) = Column(p.Z - within, p.Z + within, minZ, rows);
        var (seen, stamp) = Visit();
        for (var z = z0; z <= z1; z++)
            for (var x = x0; x <= x1; x++)
            {
                if (cells[x + z * columns] is not { } list) continue;
                foreach (var t in list)
                {
                    if (seen[t] == stamp) continue;
                    seen[t] = stamp;
                    if (!Solid(areas[t])) continue;
                    var v = t * 9;
                    var a = new Vector3(verts[v], verts[v + 1], verts[v + 2]);
                    var b = new Vector3(verts[v + 3], verts[v + 4], verts[v + 5]);
                    var c = new Vector3(verts[v + 6], verts[v + 7], verts[v + 8]);
                    best = MathF.Min(best, Vector3.Distance(p, Closest(p, a, b, c)));
                }
            }
        return best;
    }

    /// <summary>The point of a triangle closest to a point (Ericson, Real-Time Collision Detection, 5.1.5).</summary>
    private static Vector3 Closest(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        var ab = b - a;
        var ac = c - a;
        var ap = p - a;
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
        var denom = 1f / (va + vb + vc);
        return a + ab * (vb * denom) + ac * (vc * denom);
    }
}
