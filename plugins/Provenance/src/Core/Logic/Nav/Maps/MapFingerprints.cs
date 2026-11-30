using System;
using System.Collections.Generic;
using System.Numerics;
using Provenance.Core.Logic.Nav.Air;
using Provenance.Core.Logic.Nav.Ground;

namespace Provenance.Core.Logic.Nav.Maps;

/// <summary>
/// The fingerprint of a zone's flight map: everything in the zone (each placement as <see cref="TileFingerprint"/>
/// hashes it, taken in the order of their hashes so the zone's own order doesn't matter), the settings, the points
/// the map is kept for, and the version of the builder. The flight map is one build per zone, so any change in the
/// zone builds it again whole.
/// </summary>
public static class MapFingerprints
{
    /// <summary>Raise whenever <see cref="AirMapBuilder"/> builds differently from the same input.</summary>
    public const int FlightBuilderVersion = 1;

    public static ulong Flight(ZoneScene scene, AirSettings settings, IReadOnlyList<Vector3>? seeds)
    {
        var each = new ulong[scene.Instances.Count];
        for (var i = 0; i < each.Length; i++) each[i] = TileFingerprint.Placement(scene.Instances[i], scene.Meshes[scene.Instances[i].Mesh]);
        Array.Sort(each);

        var hash = Fnv.Start();
        hash.Add(FlightBuilderVersion);
        hash.Add(settings.Cell);
        hash.Add(settings.Widen);
        hash.Add(settings.Margin);
        hash.Add(settings.MinGap);
        hash.Add(settings.Headroom);
        hash.Add(settings.HeightStep);
        hash.Add(settings.SearchLimit);
        hash.Add(settings.SnapReach);
        hash.Add(settings.SnapRegion);
        hash.Add(each.Length);
        foreach (var h in each) hash.Add(h);
        // No seeds (keep everything) differs from an empty list of them only by this mark.
        hash.Add(seeds == null ? -1 : seeds.Count);
        if (seeds != null)
            foreach (var s in seeds)
            {
                hash.Add(s.X);
                hash.Add(s.Y);
                hash.Add(s.Z);
            }
        return hash.Value;
    }
}
