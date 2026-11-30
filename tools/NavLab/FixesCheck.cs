using System.Numerics;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;

namespace NavLab;

internal static class FixesCheck
{
    public static int Zone(Bench bench, uint id, ZoneFixes fixes)
    {
        if (bench.Zone(id) == null) throw new BenchException($"Territory {id} has no zone scene.");
        var scene = bench.Load(id);
        var settings = GroundSettings.Game;
        var coordinates = GroundTileBuilder.TilesToBuild(scene, settings, fixes);
        var builder = new GroundTileBuilder(settings);
        var errors = 0;
        foreach (var fix in fixes.Entries)
        {
            var area = fix.Bounds;
            // A link has two ends; a distant square between them does not anchor either end.
            var touching = coordinates.Where(c => GroundTileBuilder.SourceBox(scene, c, settings).Touches(area)).ToArray();
            var inside = touching.Where(c =>
            {
                var (x, z, x2, z2) = settings.TileArea(c);
                return area.Min.X < x2 && area.Max.X >= x && area.Min.Z < z2 && area.Max.Z >= z;
            }).ToArray();
            var label = $"{id}/{fix.Id}";
            var extent = scene.Bounds.Grown(settings.CellSize);
            if (inside.Length == 0 || area.Min.X < extent.Min.X || area.Max.X > extent.Max.X ||
                area.Min.Z < extent.Min.Z || area.Max.Z > extent.Max.Z)
            {
                Console.Error.WriteLine($"{label}: outside the zone's ground tiles.");
                errors++;
                continue;
            }
            if (fix.Link is { } link && !link.CarriedBy(settings.TileOf(link.From), settings))
            {
                Console.Error.WriteLine($"{label}: the link ends beyond the neighbouring tiles.");
                errors++;
                continue;
            }

            // Compare this entry with the same tiles built with all the other entries in place.
            var others = new ZoneFixes(fixes.Entries.Where(e => e.Id != fix.Id).ToArray());
            using var map = new GroundMap(settings);
            var changed = false;
            var walkable = false;
            foreach (var c in touching)
            {
                var tile = builder.Build(scene, c, fixes: fixes);
                if (tile.Problem != null) throw new BenchException($"{label}: tile {c} failed to build: {tile.Problem}");
                if (fix.Kind is FixKind.Block or FixKind.Floor)
                {
                    var without = builder.Build(scene, c, fixes: others);
                    if (without.Problem != null) throw new BenchException($"{label}: tile {c} failed without this fix: {without.Problem}");
                    changed |= !SameMesh(tile, without);
                }
                if (fix.Kind == FixKind.Cost && !walkable)
                    tile.DetailTriangles((triangle, _) => walkable |= Intersects(triangle, fix.Volume!));
                map.Add(tile);
            }
            if (fix.Link is { } crossing)
            {
                if (map.JoinedLinkEnds(crossing) is not { } ends)
                {
                    Console.Error.WriteLine($"{label}: the map did not connect both ends of the link to walkable ground.");
                    errors++;
                }
                else if (crossing.Kind == LinkKind.Drop && !NavFixTable.ValidDropHeight(ends.From, ends.To))
                {
                    Console.Error.WriteLine($"{label}: the joined drop goes from height {ends.From.Y:R} to {ends.To.Y:R}. It must descend by at most six yalms.");
                    errors++;
                }
                foreach (var point in new[] { crossing.From, crossing.To })
                    if (map.Nearest(point, GroundLink.Reach, GroundLink.Reach, walkOnly: true) is not { } ground ||
                        Vector3.Distance(ground, point) > GroundLink.Reach)
                    {
                        Console.Error.WriteLine($"{label}: endpoint {point} has no walkable ground within {GroundLink.Reach} yalm.");
                        errors++;
                    }
            }
            if (fix.Kind is FixKind.Block or FixKind.Floor && !changed)
                Console.WriteLine($"Warning: {label} has no effect on the ground mesh.");
            else if (fix.Kind == FixKind.Cost && (!walkable || fix.Factor == 1))
                Console.WriteLine($"Warning: {label} has no effect on travel costs.");
            else if (fix.Kind == FixKind.Suppress)
                Console.WriteLine($"Warning: {label} has no effect in this scene build; it contains no generated links.");
            Console.WriteLine($"{label}: {fix.Kind.ToString().ToLowerInvariant()}, {inside.Length} overlapping tiles.");
        }
        return errors;
    }

    private static bool SameMesh(GroundTile a, GroundTile b)
    {
        // The normal saved bytes include the fix's fingerprint, even when no polygon changes.
        static byte[] Mesh(GroundTile tile) => new GroundTile(tile.Coord, 0, tile.Data, 0).ToBytes();
        return Mesh(a).AsSpan().SequenceEqual(Mesh(b));
    }

    /// <summary>Clip a detail triangle to the footprint and height band, including a cost entirely inside a polygon.</summary>
    private static bool Intersects(ReadOnlySpan<Vector3> triangle, FixVolume volume)
    {
        var bounds = Box3.Empty;
        foreach (var point in triangle) bounds = bounds.With(point);
        if (!bounds.Touches(volume.Bounds)) return false;
        var polygon = triangle.ToArray().ToList();
        void Clip(Func<Vector3, float> distance)
        {
            if (polygon.Count == 0) return;
            var next = new List<Vector3>();
            var last = polygon[^1];
            var a = distance(last);
            foreach (var point in polygon)
            {
                var b = distance(point);
                if ((a < 0) != (b < 0)) next.Add(Vector3.Lerp(last, point, a / (a - b)));
                if (b >= 0) next.Add(point);
                (last, a) = (point, b);
            }
            polygon = next;
        }
        Clip(p => p.Y - volume.Bounds.Min.Y);
        Clip(p => volume.Bounds.Max.Y - p.Y);
        for (var i = 0; i < volume.Corners.Length && polygon.Count != 0; i++)
        {
            var a = volume.Corners[i];
            var edge = volume.Corners[(i + 1) % volume.Corners.Length] - a;
            Clip(p => edge.X * (p.Z - a.Y) - edge.Y * (p.X - a.X));
        }
        return polygon.Count > 0;
    }
}
