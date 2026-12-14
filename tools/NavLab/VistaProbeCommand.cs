using System.Globalization;
using System.Numerics;
using Lumina.Excel.Sheets;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Maps;
using Provenance.Modules.Sightseeing.Logic;

namespace NavLab;

/// <summary>
/// What stands under a vista's volume: the floors the zone's triangles hold inside it (with room for a character), whether they are
/// water, the floor below it, and where the ground map comes closest. To tell a spot the map wears away from one only a jump or a dive
/// reaches.
/// </summary>
public sealed class VistaProbeCommand : ICommand
{
    public string Name => "vistaprobe";
    public string Help => "vistaprobe <id>[,<id>...] [stage options]\n"
        + "For each Adventure row: the volume, the share of its footprint with a floor (2 yalms of room) at a height the volume credits,\n"
        + "the highest of them, water, the highest floor below the volume, and the ground map's nearest walkable point (built over the\n"
        + "tiles around it) with its distance across and height off.";

    public int Run(string[] args, Bench bench)
    {
        GroundBench.Pin(args);
        if (args.Length == 0) throw new BenchException(Help.Split('\n')[0]);
        var ids = args[0].Split(',').Select(s => uint.Parse(s, CultureInfo.InvariantCulture)).ToList();
        var levels = bench.Game.GetExcelSheet<Level>()!;
        var adventures = bench.Game.GetExcelSheet<Adventure>()!;
        var volumes = VistaVolumes.Parse(File.ReadAllText(Path.Combine(GroundBench.Resources(), "vista-spots.json")));
        var settings = GroundBench.Settings(args);
        var slope = MathF.Cos(GroundSettings.Game.MaxSlope / 180f * MathF.PI);
        foreach (var group in ids.GroupBy(id => levels.GetRow(adventures.GetRow(id).Level.RowId).Territory.RowId))
        {
            var zone = bench.Zone(group.Key) ?? throw new BenchException($"Territory {group.Key} is gone.");
            var scene = GroundBench.Load(bench, zone, args);
            var fixes = NavFixTable.Read(File.ReadAllText(Path.Combine(GroundBench.Resources(), "nav-fixes.json"))).For(group.Key);
            foreach (var id in group)
            {
                var row = adventures.GetRow(id);
                var level = levels.GetRow(row.Level.RowId);
                var at = new Vector3(level.X, level.Y, level.Z);
                var v = volumes.TryGetValue(id, out var vv) ? vv : VistaVolume.FromLevel(at, level.Radius);
                float lo = v.Centre.Y - v.Half.Y, hi = v.Centre.Y + v.Half.Y;
                int samples = 0, standing = 0, wet = 0;
                float top = float.NegativeInfinity, below = float.NegativeInfinity;
                var reach = MathF.Max(v.Half.X, v.Half.Z) + 0.1f;
                for (var x = -reach; x <= reach; x += 0.2f)
                for (var z = -reach; z <= reach; z += 0.2f)
                {
                    var world = v.ToWorld(new Vector3(x, 0, z));
                    if (v.HorizontalMargin(world with { Y = v.Centre.Y }) < 0) continue;
                    samples++;
                    var hits = Hits(scene, new Vector2(world.X, world.Z), slope);
                    var floors = Floors(hits);
                    var inRange = floors.Where(f => f.Y >= lo - 0.05f && f.Y <= hi).ToList();
                    if (inRange.Count > 0) { standing++; top = MathF.Max(top, inRange.Max(f => f.Y)); }
                    if (hits.Any(h => h.Water && h.Y >= lo - 2 && h.Y <= hi + 2)) wet++;
                    foreach (var f in floors) if (f.Y < lo - 0.05f) below = MathF.Max(below, f.Y);
                }

                var tiles = GroundBench.Widened(new[] { settings.TileOf(v.Centre) }).ToList();
                var build = GroundBench.BuildZone(scene, settings, GroundBench.Threads(args), tiles, fixes);
                using var ground = build.Map;
                var stand = v.Stand(at);
                var near = ground.Nearest(stand, 6, 8, walkOnly: true);
                var mapNote = near is { } n
                    ? $"map nearest {Text.Show(n)}: {Vector2.Distance(new(n.X, n.Z), new(stand.X, stand.Z)):0.0} across, {n.Y - stand.Y:+0.0;-0.0} up, margins {v.HorizontalMargin(n):0.00}/{v.VerticalMargin(n):0.00}"
                    : "map has nothing within 6";
                Console.WriteLine($"{id} {row.Name.ExtractText()} [{group.Key}] vol y {lo:0.00}..{hi:0.00} half {v.Half.X:0.0}x{v.Half.Z:0.0}{(v.Cylinder ? " cyl" : "")}: "
                    + $"floors in range {standing}/{samples}{(standing > 0 ? $" top {top:0.00}" : "")}, water {wet}, floor below {(below > float.NegativeInfinity ? below.ToString("0.00", CultureInfo.InvariantCulture) : "-")}; {mapNote}");
            }
        }
        return 0;
    }

    private static List<(float Y, bool Up, bool Water, bool Barred)> Hits(ZoneScene scene, Vector2 p, float slope)
    {
        var hits = new List<(float Y, bool Up, bool Water, bool Barred)>();
        var box = new Box3(new Vector3(p.X, scene.Bounds.Min.Y, p.Y), new Vector3(p.X, scene.Bounds.Max.Y, p.Y));
        scene.Triangles(box, (in Vector3 a, in Vector3 b, in Vector3 c, ulong material) =>
        {
            var d = (b.Z - c.Z) * (a.X - c.X) + (c.X - b.X) * (a.Z - c.Z);
            if (MathF.Abs(d) < 1e-9f) return;
            var wa = ((b.Z - c.Z) * (p.X - c.X) + (c.X - b.X) * (p.Y - c.Z)) / d;
            var wb = ((c.Z - a.Z) * (p.X - c.X) + (a.X - c.X) * (p.Y - c.Z)) / d;
            var wc = 1 - wa - wb;
            if (wa < 0 || wb < 0 || wc < 0) return;
            var y = wa * a.Y + wb * b.Y + wc * c.Y;
            var n = Vector3.Normalize(Vector3.Cross(b - a, c - a));
            var surface = Surfaces.Of(material);
            hits.Add((y, n.Y >= slope, (surface & (Surface.DiveWater | Surface.SolidWater)) != 0,
                (surface & (Surface.NoWalking | Surface.ZoneWall)) != 0));
        });
        hits.Sort((l, r) => l.Y.CompareTo(r.Y));
        return hits;
    }

    /// <summary>Upward faces with 2 yalms of room above them up to the next surface.</summary>
    private static List<(float Y, bool Water)> Floors(List<(float Y, bool Up, bool Water, bool Barred)> hits)
    {
        var floors = new List<(float, bool)>();
        for (var k = 0; k < hits.Count; k++)
        {
            if (!hits[k].Up || hits[k].Barred) continue;
            var next = k + 1 < hits.Count ? hits[k + 1].Y : float.PositiveInfinity;
            if (next - hits[k].Y >= 2f) floors.Add((hits[k].Y, hits[k].Water));
        }
        return floors;
    }
}
