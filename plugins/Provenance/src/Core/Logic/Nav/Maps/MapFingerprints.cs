using System;
using System.Collections.Generic;
using System.Globalization;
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
    /// <summary>The flight map's version (<see cref="AirMap.Version"/>), which a saved flight map carries too.</summary>
    public const int FlightBuilderVersion = AirMap.Version;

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
        hash.Add(settings.Fine);
        hash.Add(settings.HalfWidth);
        hash.Add(settings.FineMargin);
        hash.Add(settings.FineGap);
        hash.Add(settings.FineGain);
        hash.Add(settings.FineReach);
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

    /// <summary>
    /// The fingerprint of the ground tiles a map holds inside a box of tiles (each tile's place and
    /// <see cref="GroundTile.Fingerprint"/>, which carries the builder's version and settings): the lab tool's map and the
    /// game's give the same one exactly when they hold the same tiles there, built alike from the same zone.
    /// </summary>
    public static (int Tiles, ulong Print) Ground(GroundMap ground, TileCoord low, TileCoord high)
    {
        var hash = Fnv.Start();
        var held = ground.TilesIn(low, high);
        foreach (var (coord, tile) in held)
        {
            hash.Add(coord.X);
            hash.Add(coord.Z);
            hash.Add(tile.Fingerprint);
        }
        return (held.Count, hash.Value);
    }

    /// <summary>
    /// The map a plan was made on, for the debug log and the lab tool alike: the builders' versions, the ground tiles
    /// round the trip (<see cref="Ground"/>) and the flight map's fingerprint (<see cref="Flight"/>; 0: none). A logged
    /// seed replays the same way only where these agree.
    /// </summary>
    public static string Line(int tiles, ulong ground, ulong flight)
        => string.Create(CultureInfo.InvariantCulture,
            $"tile builder {TileFingerprint.BuilderVersion}, flight builder {FlightBuilderVersion}, DotRecast {TileFingerprint.Library}; "
            + $"{tiles} ground tiles round the trip, print {ground:x16}; flight print {(flight == 0 ? "none" : flight.ToString("x16", CultureInfo.InvariantCulture))}");
}
