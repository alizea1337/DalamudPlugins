using System;
using System.Collections.Generic;
using System.Numerics;
using Provenance.Core.Logic.Nav.Climb;

namespace Provenance.Core.Logic.Nav.Ground;

/// <summary>Queries the solid columns cut directly from the zone's triangles, before the walk mesh rounds off a ledge.</summary>
internal sealed class JumpField(SpanGrid grid, GroundSettings settings, FixVolume[] blocks) : IClimbGround
{
    /// <summary>Whether the column under this point lies on the field at all.</summary>
    public bool Covers(float x, float z) => (uint)X(x) < grid.Width && (uint)Z(z) < grid.Height;

    /// <summary>Every dry walkable surface with room to stand in the column under this point, lowest first.</summary>
    public void Floors(float x, float z, List<float> heights)
    {
        heights.Clear();
        int cx = X(x), cz = Z(z);
        if ((uint)cx >= grid.Width || (uint)cz >= grid.Height) return;
        for (var span = grid.First(cx, cz); span >= 0; span = grid.Next(span))
        {
            if (!GroundTileBuilder.IsDryGround(grid.Area(span))) continue;
            var next = grid.Next(span);
            if (next >= 0 && grid.Min(next) - grid.Max(span) < settings.WalkableHeightCells) continue;
            heights.Add(Height(grid.Max(span)));
        }
    }

    private int X(float x) => (int)MathF.Floor(x * (1f / grid.CellSize)) - grid.OriginX;
    private int Z(float z) => (int)MathF.Floor(z * (1f / grid.CellSize)) - grid.OriginZ;
    private float Height(int cell) => (cell + grid.BaseY) * grid.CellHeight;

    /// <summary>Closest dry walkable surface on this storey with room to stand. Other storeys do not mask it.</summary>
    public bool Floor(Vector3 at, float tolerance, out float height)
    {
        var x = X(at.X);
        var z = Z(at.Z);
        height = 0;
        if ((uint)x >= grid.Width || (uint)z >= grid.Height) return false;
        var found = false;
        for (var span = grid.First(x, z); span >= 0; span = grid.Next(span))
        {
            if (!GroundTileBuilder.IsDryGround(grid.Area(span))) continue;
            var top = grid.Max(span);
            var next = grid.Next(span);
            if (next >= 0 && grid.Min(next) - top < settings.WalkableHeightCells) continue;
            var y = Height(top);
            var d = MathF.Abs(y - at.Y);
            if (d > tolerance) continue;
            found = true;
            height = y;
            tolerance = d;
        }
        return found;
    }

    /// <summary>The standing footprint is supported fore, aft and on either side, on this floor.</summary>
    public bool Stand(Vector3 at, Vector3 heading)
    {
        var along = heading * settings.AgentRadius;
        var across = new Vector3(-along.Z, 0, along.X);
        var step = settings.AgentClimb;
        return Floor(at, step, out _) && Floor(at + along, step, out _) && Floor(at - along, step, out _)
            && Floor(at + across, step, out _) && Floor(at - across, step, out _) && Clear(at, 0, 0);
    }

    /// <summary>The upright capsule clears every intersected solid column, including walls and the underside of roofs.
    /// Pad by the displacement between samples so a narrow obstruction cannot fall between two checks.</summary>
    public bool Clear(Vector3 feet, float horizontalPad, float verticalPad)
    {
        var body = settings.AgentRadius;
        var radius = body + horizontalPad;
        foreach (var blocked in blocks)
            if (blocked.TouchesBody(feet, radius, feet.Y - grid.CellHeight - verticalPad, feet.Y + settings.AgentHeight + verticalPad)) return false;
        int x0 = X(feet.X - radius), z0 = Z(feet.Z - radius), x1 = X(feet.X + radius), z1 = Z(feet.Z + radius);
        if (x0 < 0 || z0 < 0 || x1 >= grid.Width || z1 >= grid.Height) return false;
        for (var z = z0; z <= z1; z++)
        {
            var nearZ = (z + grid.OriginZ) * grid.CellSize;
            var dz = feet.Z - Math.Clamp(feet.Z, nearZ, nearZ + grid.CellSize);
            for (var x = x0; x <= x1; x++)
            {
                var nearX = (x + grid.OriginX) * grid.CellSize;
                var dx = feet.X - Math.Clamp(feet.X, nearX, nearX + grid.CellSize);
                var squared = dx * dx + dz * dz;
                if (squared > radius * radius) continue;
                var distance = MathF.Max(0, MathF.Sqrt(squared) - horizontalPad);
                var cap = body - MathF.Sqrt(MathF.Max(0, body * body - distance * distance));
                var bottom = feet.Y + cap - verticalPad + 0.02f;
                var top = feet.Y + settings.AgentHeight - cap + verticalPad - 0.02f;
                for (var span = grid.First(x, z); span >= 0; span = grid.Next(span))
                {
                    if (Height(grid.Min(span)) >= top) break;
                    if (Height(grid.Max(span)) > bottom) return false;
                }
            }
        }
        return true;
    }
}
