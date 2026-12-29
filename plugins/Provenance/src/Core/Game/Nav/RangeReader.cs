using System.Collections.Generic;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Layer;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Nav.Move;
using LayoutCollider = FFXIVClientStructs.FFXIV.Client.LayoutEngine.Layer.ColliderType;

namespace Provenance.Core.Game.Nav;

/// <summary>
/// Reads the zone's trigger ranges from its layout as it is now: its exits, which a trip's ways are kept out of (<see cref="ExitGuard"/>),
/// and, for the log alone, the map ranges that forbid mounts or flight. Asked for on the framework thread, looked up afresh each time.
/// </summary>
internal static unsafe class RangeReader
{
    /// <summary>Most ranges of a kind looked at in one read (a zone has a few exits and some dozen map ranges).</summary>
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

    /// <summary>The map range round <paramref name="at"/> that forbids mounts, or, when <paramref name="flight"/>, either of mounts and flight; null when none does.</summary>
    public static (TriggerRange Space, bool NoMounts, bool NoFlight)? Forbidding(Vector3 at, bool flight)
    {
        if (Layout() is not { } layout) return null;
        var looked = 0;
        foreach (var address in ZoneReader.Instances((LayoutManager*)layout, InstanceType.MapRange))
        {
            if (++looked > Most) break;
            var range = (MapRangeLayoutInstance*)address;
            var noMounts = (range->MapRangeFlags3 & MapRangeFlag3.MountsAndOrnamentsDisabled) != 0;
            var noFlight = (range->MapRangeFlags2 & MapRangeFlag2.FlyingDisabled) != 0;
            if (!(noMounts || flight && noFlight) || !((ILayoutInstance*)address)->IsActive) continue;
            var space = Space(&range->TriggerBoxLayoutInstance);
            if (space.Contains(at)) return (space, noMounts, noFlight);
        }
        return null;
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
