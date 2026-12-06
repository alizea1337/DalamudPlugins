using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using Provenance.Core.Logic.Nav.Ground;

namespace Provenance.Core.Logic.Nav.Maps;

internal readonly record struct WardTile(ulong Fingerprint, ulong Exteriors, ulong Others);
internal sealed record WardFingerprint(IReadOnlyDictionary<TileCoord, WardTile> Tiles);
internal readonly record struct WardTileChange(TileCoord Tile, bool Exterior, bool Other);

/// <summary>Two opt-in readings of the same division, independent of the order in which the game listed its furniture.</summary>
internal static class WardProbe
{
    public static YardRecord[] Sample(IReadOnlyList<YardRecord> records)
    {
        var sorted = records.OrderBy(r => r.Id).ThenBy(r => r.Position.X).ThenBy(r => r.Position.Z)
            .ThenBy(r => r.Position.Y).ThenBy(r => r.Rotation).ToArray();
        var count = Math.Min(5, sorted.Length);
        var sample = new YardRecord[count];
        for (var i = 0; i < count; i++) sample[i] = sorted[i * sorted.Length / count];
        return sample;
    }

    public static IReadOnlyList<(YardRecord Old, YardRecord? New)> Match(IReadOnlyList<YardRecord> sample, IReadOnlyList<YardRecord> fresh)
    {
        var matches = new List<(YardRecord, YardRecord?)>();
        var taken = new HashSet<int>();
        foreach (var old in sample)
        {
            var best = -1;
            var distance = 0.25f * 0.25f;
            var turn = float.MaxValue;
            for (var i = 0; i < fresh.Count; i++)
            {
                var candidate = fresh[i];
                if (candidate.Id != old.Id || taken.Contains(i)) continue;
                var d = Vector3.DistanceSquared(old.Position, candidate.Position);
                var angle = MathF.Abs(MathF.IEEERemainder(old.Rotation - candidate.Rotation, MathF.Tau));
                if (d > distance || d == distance && angle >= turn) continue;
                best = i;
                distance = d;
                turn = angle;
            }
            if (best >= 0) taken.Add(best);
            matches.Add((old, best < 0 ? null : fresh[best]));
        }
        return matches;
    }

    public static WardFingerprint Fingerprints(ZoneLayout layout, ZoneScene scene, ZoneFixes fixes, CancellationToken cancel)
    {
        var exteriorKeys = layout.Pieces.Where(p => p.Path.Contains("/hou/dyna/", StringComparison.OrdinalIgnoreCase))
            .Select(p => p.Key).ToHashSet();
        var tiles = new Dictionary<TileCoord, WardTile>();
        var settings = GroundSettings.Game;
        var hits = new List<int>();
        var exterior = new List<ulong>();
        var others = new List<ulong>();
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, settings, fixes))
        {
            cancel.ThrowIfCancellationRequested();
            hits.Clear(); exterior.Clear(); others.Clear();
            var bounds = GroundTileBuilder.SourceBox(scene, tile, settings);
            scene.InstancesTouching(bounds, hits);
            foreach (var index in hits)
            {
                var part = scene.Instances[index];
                var hash = TileFingerprint.Placement(part, scene.Meshes[part.Mesh]);
                (exteriorKeys.Contains(part.Key) ? exterior : others).Add(hash);
            }
            var actual = TileFingerprint.Of(scene, hits, tile, settings, fixes.Carried(layout.Doors, tile, settings), fixes.Touching(bounds),
                fixes.Landing(layout.Doors, tile, settings));
            tiles.Add(tile, new WardTile(actual, Combine(exterior), Combine(others)));
        }
        return new WardFingerprint(tiles);
    }

    public static IReadOnlyList<WardTileChange> Diff(WardFingerprint old, WardFingerprint fresh)
    {
        var changes = new List<WardTileChange>();
        foreach (var tile in old.Tiles.Keys.Union(fresh.Tiles.Keys).OrderBy(t => t.X).ThenBy(t => t.Z))
        {
            old.Tiles.TryGetValue(tile, out var before);
            fresh.Tiles.TryGetValue(tile, out var after);
            if (before.Fingerprint != after.Fingerprint)
                changes.Add(new(tile, before.Exteriors != after.Exteriors, before.Others != after.Others));
        }
        return changes;
    }

    private static ulong Combine(List<ulong> values)
    {
        if (values.Count == 0) return 0;
        values.Sort();
        var hash = Fnv.Start();
        foreach (var value in values) hash.Add(value);
        return hash.Value;
    }
}
