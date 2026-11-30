using System.Globalization;
using System.Numerics;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;

namespace NavLab;

/// <summary>What the zone's triangles hold along a line, spot by spot: to see why the ground map is cut there.</summary>
public sealed class SliceCommand : ICommand
{
    public string Name => "slice";

    public string Help => "slice <territory> <x0> <z0> <x1> <z1> [--step S] [--low Y] [--high Y] [stage options]\n"
        + "Walks the line in steps of S yalms (0.25 unless given) and prints, for each spot, every surface the upright\n"
        + "line through it meets between Y low and high (all heights unless given), from the bottom up: U for a face\n"
        + "looking up that one could stand on, u for one too steep, D for one looking down, with the height and, after a\n"
        + "slash, the surface kinds that matter (w water, x no walking, z zone wall, k walkers only). Then the gaps an\n"
        + "upright character (2 yalms) could stand in on each U.";

    public int Run(string[] args, Bench bench)
    {
        if (args.Length < 5) throw new BenchException(Help.Split('\n')[0]);
        var zone = bench.Need(args[0]);
        float F(int i) => float.Parse(args[i], CultureInfo.InvariantCulture);
        Vector2 from = new(F(1), F(2)), to = new(F(3), F(4));
        var step = GroundBench.Number(args, "--step") ?? 0.25f;
        var low = GroundBench.Number(args, "--low") ?? float.NegativeInfinity;
        var high = GroundBench.Number(args, "--high") ?? float.PositiveInfinity;
        var scene = GroundBench.Load(bench, zone, args);
        var slope = MathF.Cos(GroundSettings.Game.MaxSlope / 180f * MathF.PI);
        var steps = Math.Max(1, (int)MathF.Ceiling(Vector2.Distance(from, to) / step));
        for (var i = 0; i <= steps; i++)
        {
            var p = Vector2.Lerp(from, to, i / (float)steps);
            var hits = new List<(float Y, char Kind, string Flags)>();
            var box = new Box3(new Vector3(p.X, MathF.Max(low, scene.Bounds.Min.Y), p.Y), new Vector3(p.X, MathF.Min(high, scene.Bounds.Max.Y), p.Y));
            scene.Triangles(box, (in Vector3 a, in Vector3 b, in Vector3 c, ulong material) =>
            {
                // Where the upright line through the spot meets the triangle (barycentric over the flat shape).
                var d = (b.Z - c.Z) * (a.X - c.X) + (c.X - b.X) * (a.Z - c.Z);
                if (MathF.Abs(d) < 1e-9f) return;
                var wa = ((b.Z - c.Z) * (p.X - c.X) + (c.X - b.X) * (p.Y - c.Z)) / d;
                var wb = ((c.Z - a.Z) * (p.X - c.X) + (a.X - c.X) * (p.Y - c.Z)) / d;
                var wc = 1 - wa - wb;
                if (wa < 0 || wb < 0 || wc < 0) return;
                var y = wa * a.Y + wb * b.Y + wc * c.Y;
                if (y < low || y > high) return;
                var n = Vector3.Normalize(Vector3.Cross(b - a, c - a));
                var surface = Surfaces.Of(material);
                var flags = ((surface & (Surface.DiveWater | Surface.SolidWater)) != 0 ? "w" : "")
                    + ((surface & Surface.NoWalking) != 0 ? "x" : "") + ((surface & Surface.ZoneWall) != 0 ? "z" : "")
                    + ((material & Surfaces.WalkersOnly) != 0 ? "k" : "");
                hits.Add((y, n.Y >= slope ? 'U' : n.Y > 0 ? 'u' : 'D', flags));
            });
            hits.Sort((l, r) => l.Y.CompareTo(r.Y));
            var text = string.Join(' ', hits.Select(h => $"{h.Kind}{h.Y:0.00}{(h.Flags.Length > 0 ? "/" + h.Flags : "")}"));
            // Room over each floor one could stand on: up to the next surface above it.
            var rooms = new List<string>();
            for (var k = 0; k < hits.Count; k++)
            {
                if (hits[k].Kind != 'U' || hits[k].Flags.Contains('x') || hits[k].Flags.Contains('z')) continue;
                var next = k + 1 < hits.Count ? hits[k + 1].Y : float.PositiveInfinity;
                if (next - hits[k].Y >= 2f) rooms.Add($"{hits[k].Y:0.00}");
            }
            Console.WriteLine($"({p.X:0.00}, {p.Y:0.00})  {text}   stand: {(rooms.Count > 0 ? string.Join(",", rooms) : "-")}");
        }
        return 0;
    }
}
