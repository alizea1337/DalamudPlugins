using System;
using System.Numerics;
using Provenance.Core.Logic.Nav.Ground;

namespace Provenance.Core.Logic.Nav.Maps;

/// <summary>Which live barriers belong in a ground map and where their fixed openings lie.</summary>
public static class LayoutGates
{
    private const string MistGate = "bg/ffxiv/sea_s1/shared/for_hou/sgho_s1h1_b1_door1.sgb";

    public readonly record struct PlotPlacement(GroundLink? Crossing, Matrix4x4? Block, bool Unresolved = false);

    public static bool BoxPresent(bool instanceActive, ulong material, bool colliderActive, bool doorBox)
        => instanceActive && !doorBox && (!Surfaces.IsSwitched(material) || colliderActive);

    /// <summary>Top-level groups keep their instance key. Nested groups include their sub-id; the reader rejects colliding ids.</summary>
    public static uint DoorId(ulong mapKey)
    {
        var parent = (uint)(mapKey >> 32);
        if ((uint)mapKey == 0 && parent is > 0 and < 0x40000000) return parent;
        var hash = Fnv.Start();
        hash.Add(mapKey);
        return (uint)hash.Value & 0x3fffffffu;
    }

    /// <summary>Resolve the controller's base transform at the fixed threshold, including a parent-relative prefab placement.</summary>
    public static Matrix4x4? LeafAtThreshold(in Matrix4x4 rest, in Matrix4x4 group, in Matrix4x4 threshold)
    {
        if (!Matrix4x4.Invert(threshold, out var inverse)) return null;
        var placed = rest * group;
        var centre = threshold.Translation;
        var pose = Vector3.DistanceSquared(rest.Translation, centre) <= Vector3.DistanceSquared(placed.Translation, centre) ? rest : placed;
        var local = Vector3.Transform(pose.Translation, inverse);
        // A hinge lies at the side or foot of the box. Reject uninitialised or unrelated placements.
        return MathF.Abs(pose.GetDeterminant()) > .00001f && MathF.Abs(local.X) < 2f && MathF.Abs(local.Y) < 2f && MathF.Abs(local.Z) < 2f
            ? pose : null;
    }

    public static GroundLink? PlotDoor(string path, uint id, bool solidLeaf, in Matrix4x4 threshold)
    {
        if (!solidLeaf || id == 0 || !IsPlot(path)) return null;
        var x = Vector3.TransformNormal(Vector3.UnitX, threshold);
        var z = Vector3.TransformNormal(Vector3.UnitZ, threshold);
        var up = Vector3.TransformNormal(Vector3.UnitY, threshold);
        // The fixed controller box is centred on the opening. Cross its short horizontal axis from floor level.
        var normal = x.LengthSquared() < z.LengthSquared() ? x : z;
        var halfDepth = normal.Length();
        var halfWidth = MathF.Max(x.Length(), z.Length());
        if (!(halfDepth > .01f && halfDepth <= 1.5f && halfWidth >= 1.25f * halfDepth
            && up.Y > .1f && MathF.Abs(normal.Y) < .1f * halfDepth)) return null;
        var floor = threshold.Translation - up;
        normal.Y = 0;
        var reach = Vector3.Normalize(normal) * (halfDepth + 1.15f);
        var from = floor - reach;
        var to = floor + reach;
        return ZoneScene.Sane(from, floor, to) ? new GroundLink(from, to, LinkKind.Door, true, id) : null;
    }

    public static bool IsPlot(string path)
    {
        var file = path.AsSpan(path.LastIndexOf('/') + 1);
        return file.StartsWith("sgho_", StringComparison.OrdinalIgnoreCase) && file.EndsWith("_door1.sgb", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A partial solid gate stays blocked. A link needs the native threshold and each confirmed collision leaf at rest.</summary>
    public static PlotPlacement PlanPlotDoor(string path, uint id, int declared, int placed, in Matrix4x4 threshold, Matrix4x4? group)
    {
        if (!IsPlot(path)) return default;
        var mist = string.Equals(path, MistGate, StringComparison.OrdinalIgnoreCase);
        if (!mist && declared == 0) return default;
        var enough = placed == declared && placed >= (mist ? 2 : 1);
        if (PlotDoor(path, id, enough, threshold) is { } crossing) return new(crossing, null);
        if (ValidBox(threshold)) return new(null, threshold);
        if (mist && group is { } position)
        {
            // Measured from Mist's gate prefab in the installed files. Its two hinged leaves span this fixed box.
            var box = Matrix4x4.CreateScale(3.553712f, 3.002425f, .1156616f) * Matrix4x4.CreateTranslation(0, 2.729477f, 0) * position;
            if (ValidBox(box)) return new(null, box);
        }
        // Both validated bounds have been tried. No plot area can be located from the remaining data,
        // so the ward must stay unavailable if the visit's read budget expires.
        return new(null, null, true);
    }

    private static bool ValidBox(in Matrix4x4 box)
    {
        var bounds = Box3.Of(UnitShapes.Box.Vertices, box);
        return MathF.Abs(box.GetDeterminant()) > .00001f && ZoneScene.Sane(bounds.Min, box.Translation, bounds.Max);
    }
}
