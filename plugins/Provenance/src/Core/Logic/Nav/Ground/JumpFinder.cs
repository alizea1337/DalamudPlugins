using System;
using System.Collections.Generic;
using System.Numerics;
using DotRecast.Recast;

namespace Provenance.Core.Logic.Nav.Ground;

/// <summary>Finds directed jumps and walk-offs where the border of a walking polygon meets a physical ledge.
/// The source tile owns each crossing.</summary>
internal sealed class JumpFinder(GroundTileBuilder builder, GroundSettings settings, TileCoord tile, SpanGrid grid, FixVolume[] blocks)
{
    private const int NoNeighbour = 0xffff;
    private const float Spacing = 2.5f, Sample = 0.5f, TimeStep = 0.035f;
    private static readonly (float Cos, float Sin)[] Fan = Array.ConvertAll(new[] { 0, -15, 15, -30, 30, -45, 45 },
        deg => (MathF.Cos(deg * MathF.PI / 180), MathF.Sin(deg * MathF.PI / 180)));

    private readonly JumpField field = new(grid, settings, blocks);
    private readonly List<GroundLink> links = new();

    public static bool HasBorder(RcPolyMesh mesh)
    {
        for (var p = 0; p < mesh.npolys; p++)
        {
            if (!GroundTileBuilder.IsDryGround(mesh.areas[p])) continue;
            var at = p * 2 * mesh.nvp;
            for (var i = 0; i < mesh.nvp && mesh.polys[at + i] != NoNeighbour; i++)
                if (Border(mesh.polys[at + mesh.nvp + i])) return true;
        }
        return false;
    }

    public List<GroundLink> Find(RcPolyMesh mesh)
    {
        Span<Vector3> corners = stackalloc Vector3[mesh.nvp];
        for (var p = 0; p < mesh.npolys; p++)
        {
            if (!GroundTileBuilder.IsDryGround(mesh.areas[p])) continue;
            var at = p * 2 * mesh.nvp;
            var centre = Vector3.Zero;
            var count = 0;
            while (count < mesh.nvp && mesh.polys[at + count] != NoNeighbour)
            {
                var v = mesh.polys[at + count] * 3;
                corners[count] = new(mesh.bmin.X + mesh.verts[v] * mesh.cs, mesh.bmin.Y + mesh.verts[v + 1] * mesh.ch,
                    mesh.bmin.Z + mesh.verts[v + 2] * mesh.cs);
                centre += corners[count++];
            }
            centre /= count;
            for (var i = 0; i < count; i++)
                if (Border(mesh.polys[at + mesh.nvp + i])) Edge(corners[i], corners[(i + 1) % count], centre);
        }
        return links;
    }

    // A portal on the tile rim may face a tiny eroded sliver in the next tile which has no walking polygon.
    // Crossing() proves the physical break in support before using either a portal or an unjoined edge.
    private static bool Border(int neighbour) => (neighbour & 0x8000) != 0;

    private void Edge(Vector3 a, Vector3 b, Vector3 centre)
    {
        var normal = new Vector3(b.Z - a.Z, 0, a.X - b.X);
        var length = normal.Length();
        if (length < 0.1f) return;
        normal /= length;
        if (Vector3.Dot(normal, a - centre) < 0) normal = -normal;
        var count = Math.Max(1, (int)MathF.Ceiling(length / Sample));
        for (var i = 0; i < count; i++)
        {
            var sample = Vector3.Lerp(a, b, (i + 0.5f) / count) - normal * 0.4f;
            if (!field.Floor(sample, settings.AgentClimb, out sample.Y) || Covered(sample, normal)) continue;
            foreach (var (cos, sin) in Fan)
            {
                var direction = new Vector3(normal.X * cos - normal.Z * sin, 0, normal.X * sin + normal.Z * cos);
                if (Crossing(sample, direction) is not { } link || !link.CarriedBy(tile, settings)) continue;
                links.Add(link);
                break;
            }
        }
    }

    private bool Covered(Vector3 start, Vector3 normal)
    {
        foreach (var link in links)
        {
            var offset = link.From - start;
            if (MathF.Abs(offset.Y) > settings.AgentClimb || offset.X * offset.X + offset.Z * offset.Z >= Spacing * Spacing) continue;
            var across = link.To - link.From;
            across.Y = 0;
            if (Vector3.Dot(normal, across) > 0.6f * across.Length()) return true;
        }
        return false;
    }

    private GroundLink? Crossing(Vector3 sample, Vector3 direction)
    {
        // Erosion pulls the walk outline in from the true lip. Walk out over the source collision to find the
        // break in support; an ordinary continuous floor or slope does not justify an off-mesh connection.
        var lip = sample;
        var stride = MathF.Min(0.2f, settings.CellSize);
        var limit = 0.4f + settings.AgentRadius + settings.CellSize * 4;
        for (float distance = stride; distance <= limit; distance += stride)
        {
            var next = sample + direction * distance;
            next.Y = lip.Y;
            if (!field.Floor(next, MathF.Max(settings.CellHeight + 0.01f, stride), out next.Y))
            {
                lip += direction * (stride / 2);
                var from = lip - direction * JumpSettings.PressBeforeLip;
                // A walk-off needs no key, so it may start inside the owning polygon when the usual point is in
                // an eroded sliver beyond the seam. A jump must still use its measured key position.
                if (settings.TileOf(from) != tile)
                {
                    if (Vector3.Dot(lip - sample, direction) < JumpSettings.PressBeforeLip || !Approach(ref sample, direction)) return null;
                    return Flight(sample, lip, direction, drop: true);
                }
                if (!Approach(ref from, direction)) return null;
                var drop = Flight(from, lip, direction, drop: true);
                if (drop.HasValue) return drop;
                var takeoff = from + direction * (JumpSettings.RunSpeed * JumpSettings.CrouchTime);
                if (Flight(from, takeoff, direction, drop: false) is { } jump) return jump;
                // A raised face immediately in front needs more room to rise before the toes meet it.
                var raised = next;
                raised.Y = lip.Y + settings.Jumps.JumpUp;
                if (!field.Floor(raised, settings.Jumps.JumpUp - settings.AgentClimb, out var ledge)) return null;
                from -= direction * 1f;
                if (settings.TileOf(from) != tile || !Approach(ref from, direction)) return null;
                var higher = Flight(from, from + direction * (JumpSettings.RunSpeed * JumpSettings.CrouchTime), direction, drop: false);
                return higher is { } h && h.To.Y - h.From.Y > settings.AgentClimb && MathF.Abs(h.To.Y - ledge) <= settings.CellHeight ? h : null;
            }
            lip = next;
        }
        return null;
    }

    private bool Approach(ref Vector3 from, Vector3 direction)
    {
        if (!field.Floor(from, settings.AgentClimb, out from.Y)) return false;
        var previous = from.Y;
        for (float d = 0; d <= JumpSettings.RunUp; d += 0.25f)
        {
            var at = from - direction * d;
            at.Y = previous;
            if (!field.Floor(at, settings.CellHeight + 0.05f, out at.Y) || !field.Stand(at, direction)) return false;
            previous = at.Y;
        }
        return true;
    }

    private GroundLink? Flight(Vector3 from, Vector3 launch, Vector3 direction, bool drop)
    {
        var limits = settings.Jumps;
        if (drop ? limits.MaxDrop <= settings.AgentClimb : limits.JumpAcross <= 0) return null;
        var up = drop ? 0 : JumpSettings.UpSpeed;
        var speed = drop ? JumpSettings.DropSpeed : MathF.Min(JumpSettings.RunSpeed,
            limits.JumpAcross * JumpSettings.Gravity / (2 * up));
        var descent = drop ? limits.MaxDrop : settings.AgentClimb;
        var end = (up + MathF.Sqrt(up * up + 2 * JumpSettings.Gravity * descent)) / JumpSettings.Gravity;
        Vector3 Feet(float t) => launch + direction * (speed * t) + Vector3.UnitY * ((up - 0.5f * JumpSettings.Gravity * t) * t);

        // Find the first floor actually crossed on descent. Only then pay for a swept-body check. Never pick a
        // lower floor through another one, or treat the top of water as a landing.
        for (var t = up / JumpSettings.Gravity; t < end; )
        {
            var next = MathF.Min(end, t + TimeStep);
            var at = Feet(next);
            var high = Feet(t).Y;
            var low = at.Y;
            at.Y = (high + low) * 0.5f;
            if (field.Floor(at, (high - low) * 0.5f + 0.001f, out var floor))
            {
                var rise = floor - from.Y;
                if (drop ? rise >= -settings.AgentClimb || -rise > limits.MaxDrop + 0.001f
                         : rise < -settings.AgentClimb || rise > limits.JumpUp + 0.001f) return null;
                var time = (up + MathF.Sqrt(MathF.Max(0, up * up - 2 * JumpSettings.Gravity * (floor - launch.Y)))) / JumpSettings.Gravity;
                var to = Feet(time);
                to.Y = floor;
                if (!field.Stand(to, direction)) return null;
                // Include the travel after the key and the last steps to a walk-off. A narrow or overhead
                // blocker may sit between the checked run-up and the beginning of the airborne arc.
                var distance = Vector3.Dot(launch - from, direction);
                var stride = Math.Max(1, (int)MathF.Ceiling(distance / settings.CellSize));
                for (var i = 0; i < stride; i++)
                    if (!field.Clear(Vector3.Lerp(from, launch, (i + 0.5f) / stride), distance / (2 * stride),
                        MathF.Abs(launch.Y - from.Y) / (2 * stride))) return null;
                var parts = Math.Max(1, (int)MathF.Ceiling(time / TimeStep));
                for (var i = 0; i < parts; i++)
                {
                    var a = Feet(time * i / parts);
                    var b = Feet(time * (i + 1) / parts);
                    var middle = Feet(time * (i + 0.5f) / parts);
                    // The interval fits this envelope. At either end the feet may just touch their support.
                    if (!field.Clear(middle, speed * time / (2 * parts), MathF.Max(MathF.Abs(middle.Y - a.Y), MathF.Abs(b.Y - middle.Y)))) return null;
                }
                if (drop && speed * time > 2.5f)
                {
                    // A deep walk-off can carry the feet a little past the target. Both the capped target and
                    // the actual touchdown must be on the same clear landing.
                    var target = launch + direction * 2.5f;
                    target.Y = to.Y;
                    if (!field.Stand(target, direction)) return null;
                    to = target;
                }
                var start = from;
                var landing = to;
                if (!builder.FitFeet(ref start) || !builder.FitFeet(ref landing)) return null;
                var actual = landing.Y - start.Y;
                if (drop ? actual >= -settings.AgentClimb || -actual > limits.MaxDrop
                         : actual < -settings.AgentClimb || actual > limits.JumpUp) return null;
                var kind = drop ? LinkKind.Drop : LinkKind.Jump;
                var mountedStart = drop ? launch : from - direction * JumpSettings.MountedKeyLead;
                var mounted = (drop || Approach(ref mountedStart, direction) && MathF.Abs(mountedStart.Y - from.Y) < 0.05f)
                    && MountedCrossing.Clear(field, settings, mountedStart, to, direction, drop);
                return new(start, landing, kind, false, Id(start, landing, kind, mounted));
            }
            t = next;
        }
        return null;
    }

    private static uint Id(Vector3 from, Vector3 to, LinkKind kind, bool mounted)
    {
        var hash = Fnv.Start();
        foreach (var at in (ReadOnlySpan<float>)[from.X, from.Y, from.Z, to.X, to.Y, to.Z])
            hash.Add((int)MathF.Round(at * 10));
        hash.Add((int)kind);
        var bits = (uint)(hash.Value ^ (hash.Value >> 32));
        return mounted ? 0x20000000u | (bits & 0x1fffffffu) : 0x40000000u | (bits & 0x3fffffffu);
    }
}
