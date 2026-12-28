using System.Collections.Generic;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Layer;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Links;
using LayoutCollider = FFXIVClientStructs.FFXIV.Client.LayoutEngine.Layer.ColliderType;

namespace Provenance.Core.Game.Nav;

/// <summary>
/// Reads the trigger ranges the debug log mentions from the zone's layout as it is now: its exits. Asked for on the framework thread, looked up afresh each time, and used for nothing but the log.
/// </summary>
internal static unsafe class RangeReader
{
    /// <summary>Most ranges of a kind looked at in one read.</summary>
    private const int Most = 256;

    /// <summary>The zone's exits; null while its layout isn't settled.</summary>
    public static List<ZoneExit>? Exits()
    {
        if (Layout() is not { } layout) return null;
        var exits = new List<ZoneExit>();
        foreach (var address in ZoneReader.Instances((LayoutManager*)layout, InstanceType.ExitRange))
        {
            if (exits.Count >= Most) break;
            var range = (ExitRangeLayoutInstance*)address;
            exits.Add(new ZoneExit((int)range->ExitType, range->TerritoryType, Space(&range->TriggerBoxLayoutInstance), ((ILayoutInstance*)address)->IsActive));
        }
        return exits;
    }

    private static nint? Layout()
    {
        var world = LayoutWorld.Instance();
        return world != null && ZoneReader.Settled(world->ActiveLayout) ? (nint)world->ActiveLayout : null;
    }

    private static TriggerRange Space(TriggerBoxLayoutInstance* box)
        => new(box->Type switch
        {
            LayoutCollider.Sphere => PieceShape.Sphere,
            LayoutCollider.Cylinder => PieceShape.Cylinder,
            _ => PieceShape.Box,
        }, box->Transform.Compose());
}
