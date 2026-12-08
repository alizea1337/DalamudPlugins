using System.Globalization;
using System.Numerics;
using Provenance.Core.Logic.Nav;

namespace NavLab;

/// <summary>Draws a zone from above, to see at a glance whether everything stands where it should.</summary>
public sealed class RenderCommand : ICommand
{
    public string Name => "render";

    public string Help => "render <territory> <out.png> [--size N] [--festivals] [--conditional] [--all-variants] [--stage KEY]\n"
        + "A picture from above, north at the top: the highest solid surface of each spot, lighter the higher it\n"
        + "lies and shaded by its slope. Water is tinted blue, surfaces a flying mount passes through violet, the\n"
        + "zone's outer wall is drawn red, invisible colliders are edged in orange. --size is the longer side in\n"
        + "pixels (2048 unless given).";

    public int Run(string[] args, Bench bench)
    {
        if (args.Length < 2) throw new BenchException("render <territory> <out.png> [--size N]");
        var info = bench.Need(args[0]);
        var size = 2048;
        var sizeAt = Array.IndexOf(args, "--size");
        if (sizeAt >= 0 && (sizeAt + 1 >= args.Length || !int.TryParse(args[sizeAt + 1], NumberStyles.None, CultureInfo.InvariantCulture, out size) || size is < 64 or > 16384))
            throw new BenchException("--size takes a number of pixels from 64 to 16384.");

        var zone = bench.LoadZone(info.Territory, SceneCommand.Options(args));
        var scene = zone.Scene;
        if (scene.Bounds.IsEmpty) throw new BenchException($"{info.Name} has no collision at all.");

        var picture = new Picture(scene.Bounds, size);
        for (var i = 0; i < scene.Instances.Count; i++)
        {
            picture.Invisible = scene.Instances[i].Origin == ColliderOrigin.Invisible;
            scene.Triangles(i, picture.Add);
        }
        Png.Write(args[1], picture.Width, picture.Height, picture.Colours());
        Console.WriteLine($"{info.Territory} {info.Name}: {picture.Width} × {picture.Height} pixels, {picture.Scale:0.###} yalms per pixel, heights {picture.Low:N1} to {picture.High:N1} -> {Path.GetFullPath(args[1])}");
        return 0;
    }

    /// <summary>The height map being drawn: per pixel the highest plain surface, and what special surfaces lie over it.</summary>
    internal sealed class Picture
    {
        private const byte Water = 1, FlyThrough = 2, Wall = 4, Edge = 8;

        private readonly float minX, minZ;
        private readonly float[] height;
        private readonly float[] over;   // the highest special surface, to know whether it lies above the ground
        private readonly byte[] marks;

        public Picture(Box3 bounds, int longerSide)
        {
            var size = bounds.Size;
            Scale = MathF.Max(size.X, size.Z) / longerSide;
            if (Scale <= 0) Scale = 1;
            Width = Math.Max(1, (int)MathF.Ceiling(size.X / Scale));
            Height = Math.Max(1, (int)MathF.Ceiling(size.Z / Scale));
            minX = bounds.Min.X;
            minZ = bounds.Min.Z;
            height = new float[Width * Height];
            over = new float[Width * Height];
            marks = new byte[Width * Height];
            Array.Fill(height, float.NegativeInfinity);
            Array.Fill(over, float.NegativeInfinity);
        }

        public int Width { get; }
        public int Height { get; }
        /// <summary>Yalms per pixel.</summary>
        public float Scale { get; }
        public float Low { get; private set; }
        public float High { get; private set; }
        /// <summary>The triangles now being added belong to an invisible collider.</summary>
        public bool Invisible { get; set; }

        public void Add(in Vector3 a, in Vector3 b, in Vector3 c, ulong material)
        {
            var surface = Surfaces.Of(material);
            byte mark = 0;
            if ((surface & (Surface.DiveWater | Surface.SolidWater)) != 0) mark = Water;
            else if ((surface & Surface.ZoneWall) != 0) mark = Wall;
            else if ((surface & Surface.FlyThrough) != 0) mark = FlyThrough;

            // A wall stands upright and covers no ground seen from above, so walls and invisible colliders are drawn by their edges.
            if (mark == Wall || Invisible)
            {
                var line = mark == Wall ? Wall : Edge;
                Line(a, b, line);
                Line(b, c, line);
                Line(c, a, line);
                if (mark == Wall) return;
            }

            float ax = (a.X - minX) / Scale, az = (a.Z - minZ) / Scale, bx = (b.X - minX) / Scale, bz = (b.Z - minZ) / Scale, cx = (c.X - minX) / Scale, cz = (c.Z - minZ) / Scale;
            var area = (bx - ax) * (cz - az) - (bz - az) * (cx - ax);
            if (MathF.Abs(area) < 1e-6f) return;
            int x0 = Math.Max(0, (int)MathF.Floor(MathF.Min(ax, MathF.Min(bx, cx)))), x1 = Math.Min(Width - 1, (int)MathF.Ceiling(MathF.Max(ax, MathF.Max(bx, cx))));
            int z0 = Math.Max(0, (int)MathF.Floor(MathF.Min(az, MathF.Min(bz, cz)))), z1 = Math.Min(Height - 1, (int)MathF.Ceiling(MathF.Max(az, MathF.Max(bz, cz))));
            for (var z = z0; z <= z1; z++)
                for (var x = x0; x <= x1; x++)
                {
                    float px = x + 0.5f, pz = z + 0.5f;
                    var wa = ((bx - px) * (cz - pz) - (bz - pz) * (cx - px)) / area;
                    var wb = ((cx - px) * (az - pz) - (cz - pz) * (ax - px)) / area;
                    var wc = 1 - wa - wb;
                    if (wa < 0 || wb < 0 || wc < 0) continue;
                    var y = wa * a.Y + wb * b.Y + wc * c.Y;
                    var at = z * Width + x;
                    if (mark == 0)
                    {
                        if (y > height[at]) height[at] = y;
                    }
                    else if (y > over[at])
                    {
                        over[at] = y;
                        marks[at] = (byte)(marks[at] & ~(Water | FlyThrough) | mark);
                    }
                }
        }

        private void Line(Vector3 from, Vector3 to, byte mark)
        {
            float fx = (from.X - minX) / Scale, fz = (from.Z - minZ) / Scale, tx = (to.X - minX) / Scale, tz = (to.Z - minZ) / Scale;
            var steps = Math.Min(100_000, (int)MathF.Ceiling(MathF.Max(MathF.Abs(tx - fx), MathF.Abs(tz - fz)) * 2) + 1);
            for (var s = 0; s <= steps; s++)
            {
                int x = (int)(fx + (tx - fx) * s / steps), z = (int)(fz + (tz - fz) * s / steps);
                if (x >= 0 && x < Width && z >= 0 && z < Height) marks[z * Width + x] |= mark;
            }
        }

        public byte[] Colours()
        {
            // The brightness runs between the heights most of the ground lies at, so one stray high point doesn't flatten the rest.
            var known = height.Where(h => !float.IsNegativeInfinity(h)).ToArray();
            Array.Sort(known);
            Low = known.Length == 0 ? 0 : known[(int)(known.Length * 0.01)];
            High = known.Length == 0 ? 1 : known[Math.Min(known.Length - 1, (int)(known.Length * 0.99))];
            var span = MathF.Max(High - Low, 0.001f);

            var rgb = new byte[Width * Height * 3];
            for (var z = 0; z < Height; z++)
                for (var x = 0; x < Width; x++)
                {
                    var at = z * Width + x;
                    var h = height[at];
                    Vector3 colour;
                    if (float.IsNegativeInfinity(h)) colour = new Vector3(0.05f, 0.05f, 0.07f);
                    else
                    {
                        var t = Math.Clamp((h - Low) / span, 0, 1);
                        // Light from the north-west: slopes facing it are lighter, slopes facing away darker.
                        var west = x > 0 && !float.IsNegativeInfinity(height[at - 1]) ? height[at - 1] : h;
                        var north = z > 0 && !float.IsNegativeInfinity(height[at - Width]) ? height[at - Width] : h;
                        var light = Math.Clamp(1 + ((h - west) + (h - north)) / Scale * 0.25f, 0.55f, 1.35f);
                        colour = new Vector3(0.22f + 0.68f * t) * light;
                    }

                    var mark = marks[at];
                    var special = over[at] >= h;
                    if ((mark & Water) != 0 && special) colour = Vector3.Lerp(colour, new Vector3(0.10f, 0.40f, 0.95f), 0.55f);
                    if ((mark & FlyThrough) != 0 && special) colour = Vector3.Lerp(colour, new Vector3(0.75f, 0.20f, 0.90f), 0.45f);
                    if ((mark & Edge) != 0) colour = Vector3.Lerp(colour, new Vector3(1.00f, 0.55f, 0.05f), 0.60f);
                    if ((mark & Wall) != 0) colour = new Vector3(0.95f, 0.10f, 0.10f);

                    rgb[at * 3] = (byte)(Math.Clamp(colour.X, 0, 1) * 255);
                    rgb[at * 3 + 1] = (byte)(Math.Clamp(colour.Y, 0, 1) * 255);
                    rgb[at * 3 + 2] = (byte)(Math.Clamp(colour.Z, 0, 1) * 255);
                }
            return rgb;
        }
    }
}
