using System.Globalization;
using System.Numerics;
using System.Text;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Move;

namespace NavLab;

/// <summary>
/// Draws a planned trip as one SVG file: the whole way from above, its end close up from above, the whole way from the
/// side over the ground beneath it, and its end from the side at true scale. Every leg and every corner is drawn, and
/// the steps between legs (setting down, getting off) as dashed lines, so the picture shows the way the plugin draws in
/// game, not only its flight.
/// </summary>
internal static class TripPicture
{
    private const float Width = 1000;
    private const float EndHalf = 15;    // the close-up from above: yalms each side of the trip's end
    private const float EndStretch = 35; // the side view of the end: the last yalms of the way, measured flat

    private readonly record struct Spot(Vector3 At, int Leg, bool Joint);

    public static void Write(string path, ZoneScene scene, string title, TripRequest request, TripPlan plan)
    {
        var spots = Spots(plan);
        if (spots.Count < 2) throw new BenchException("The trip has no way to draw.");
        var legs = plan.Legs;
        var landing = legs.LastOrDefault(l => l.Kind == LegKind.Fly && l.Land)?.Points[^1];
        var end = landing ?? spots[^1].At;

        var svg = new StringBuilder();
        var y = 0f;
        Text(svg, 0, y += 22, title, 17, "bold");
        Text(svg, 0, y += 20, Summary(plan), 13);
        y += 14;
        y = Legend(svg, y, legs);

        Text(svg, 0, y += 26, "From above, the whole way (north at the top)", 14, "bold");
        y = TopView(svg, scene, spots, legs, request, Box(spots.Select(s => s.At).Append(request.To), 12), Width, 620, y + 8, false);

        Text(svg, 0, y += 30, $"From above, the end close up ({2 * EndHalf:0} × {2 * EndHalf:0} yalms round the {(landing != null ? "landing" : "end")})", 14, "bold");
        var near = new Box3(new Vector3(end.X - EndHalf, float.NegativeInfinity, end.Z - EndHalf), new Vector3(end.X + EndHalf, float.PositiveInfinity, end.Z + EndHalf));
        y = TopView(svg, scene, spots, legs, request, near, 520, 520, y + 8, true);

        var profile = Profile(scene, spots);
        Text(svg, 0, y += 30, "From the side, the whole way (heights scaled to fit; distance is measured flat along the way)", 14, "bold");
        y = SideView(svg, profile, spots, legs, 0, profile[^1].S, Width, 280, y + 8, false);

        var from = MathF.Max(0, profile[^1].S - EndStretch);
        Text(svg, 0, y += 30, $"From the side, the last {profile[^1].S - from:0} yalms at true scale (one yalm across is one yalm up)", 14, "bold");
        y = SideView(svg, profile, spots, legs, from, profile[^1].S, Width, 360, y + 8, true);

        var page = new StringBuilder();
        page.Append(Invariant($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"-10 0 {Width + 20} {y + 20}\" width=\"{Width + 20}\" font-family=\"Segoe UI, sans-serif\">"));
        page.Append(Invariant($"<rect x=\"-10\" y=\"0\" width=\"{Width + 20}\" height=\"{y + 20}\" fill=\"#15171c\"/>"));
        page.Append(svg).Append("</svg>");
        File.WriteAllText(path, page.ToString());
    }

    /// <summary>The trip's corners in order, each with its leg; a corner where a leg starts away from where the last one ended is a joint (setting down, getting off).</summary>
    private static List<Spot> Spots(TripPlan plan)
    {
        var spots = new List<Spot>();
        for (var i = 0; i < plan.Legs.Count; i++)
            foreach (var p in plan.Legs[i].Points)
            {
                if (spots.Count > 0 && Vector3.DistanceSquared(spots[^1].At, p) < 1e-6f) continue;
                spots.Add(new Spot(p, i, spots.Count > 0 && spots[^1].Leg != i));
            }
        return spots;
    }

    private static string Summary(TripPlan plan)
        => Invariant($"about {plan.Seconds:0.0} s: ") + string.Join(", then ", plan.Legs.Select(l => Invariant($"{Name(l)} {l.Length:0} yalms ({l.Points.Count} corners)")));

    private static string Name(TripLeg leg) => leg.Crossing is { } crossing ? crossing.Kind.ToString().ToLowerInvariant()
        : leg.Kind switch { LegKind.Fly => leg.Land ? "fly and land" : "fly", LegKind.Walk => "walk", LegKind.Link => "link", _ => leg.Kind.ToString().ToLowerInvariant() };

    private static string Colour(TripLeg leg) => leg.Kind switch
    {
        LegKind.Fly => "#ff4f9a",
        LegKind.Walk => "#42e07a",
        LegKind.Link => "#4fd2ff",
        _ => "#ffd23f",
    };

    private static float Legend(StringBuilder svg, float y, IReadOnlyList<TripLeg> legs)
    {
        var x = 0f;
        foreach (var name in legs.Select(l => (Name(l), Colour(l))).Distinct())
        {
            svg.Append(Invariant($"<line x1=\"{x}\" y1=\"{y}\" x2=\"{x + 26}\" y2=\"{y}\" stroke=\"{name.Item2}\" stroke-width=\"4\"/>"));
            Text(svg, x + 32, y + 4, name.Item1, 12);
            x += 140;
        }
        svg.Append(Invariant($"<line x1=\"{x}\" y1=\"{y}\" x2=\"{x + 26}\" y2=\"{y}\" stroke=\"#fff\" stroke-width=\"2\" stroke-dasharray=\"4 3\"/>"));
        Text(svg, x + 32, y + 4, "between legs (setting down, getting off)", 12);
        x += 290;
        svg.Append(Invariant($"<circle cx=\"{x + 6}\" cy=\"{y}\" r=\"5\" fill=\"#fff\"/>"));
        Text(svg, x + 16, y + 4, "start", 12);
        svg.Append(Invariant($"<circle cx=\"{x + 76}\" cy=\"{y}\" r=\"6\" fill=\"none\" stroke=\"#ffd23f\" stroke-width=\"2.5\"/>"));
        Text(svg, x + 88, y + 4, "goal", 12);
        return y + 6;
    }

    private static Box3 Box(IEnumerable<Vector3> points, float pad)
    {
        var list = points.ToList();
        float minX = list.Min(p => p.X), maxX = list.Max(p => p.X), minZ = list.Min(p => p.Z), maxZ = list.Max(p => p.Z);
        var side = MathF.Max(MathF.Max(maxX - minX, maxZ - minZ) + 2 * pad, 40);
        // Square enough to read: the shorter side is at least half the longer.
        float halfX = MathF.Max(maxX - minX + 2 * pad, side / 2) / 2, halfZ = MathF.Max(maxZ - minZ + 2 * pad, side / 2) / 2;
        float midX = (minX + maxX) / 2, midZ = (minZ + maxZ) / 2;
        return new Box3(new Vector3(midX - halfX, float.NegativeInfinity, midZ - halfZ), new Vector3(midX + halfX, float.PositiveInfinity, midZ + halfZ));
    }

    /// <summary>The ground from above as a shaded height picture, with the way drawn over it. Surfaces well above the way (a ceiling, a canopy) are left out.</summary>
    private static float TopView(StringBuilder svg, ZoneScene scene, List<Spot> spots, IReadOnlyList<TripLeg> legs, TripRequest request, Box3 area,
        float maxWidth, float maxHeight, float top, bool close)
    {
        var ceiling = spots.Max(s => s.At.Y) + 8;
        var query = new Box3(new Vector3(area.Min.X, scene.Bounds.Min.Y, area.Min.Z), new Vector3(area.Max.X, ceiling, area.Max.Z));
        var size = area.Max - area.Min;
        var pixels = (int)MathF.Min(1400, MathF.Max(size.X, size.Z) * (close ? 24 : 6));
        var picture = new RenderCommand.Picture(new Box3(area.Min with { Y = 0 }, area.Max with { Y = 0 }), Math.Max(64, pixels));
        scene.Triangles(query, (in Vector3 a, in Vector3 b, in Vector3 c, ulong material) =>
        {
            if (MathF.Min(a.Y, MathF.Min(b.Y, c.Y)) <= ceiling) picture.Add(a, b, c, material);
        });
        var rgb = picture.Colours();
        var scale = MathF.Min(maxWidth / picture.Width, maxHeight / picture.Height);
        float w = picture.Width * scale, h = picture.Height * scale, perYalm = w / size.X;
        var image = Convert.ToBase64String(Png.Encode(picture.Width, picture.Height, rgb));
        svg.Append(Invariant($"<image x=\"0\" y=\"{top}\" width=\"{w}\" height=\"{h}\" preserveAspectRatio=\"none\" href=\"data:image/png;base64,{image}\"/>"));
        svg.Append(Invariant($"<svg x=\"0\" y=\"{top}\" width=\"{w}\" height=\"{h}\" overflow=\"hidden\">"));
        (float X, float Y) At(Vector3 p) => ((p.X - area.Min.X) * perYalm, (p.Z - area.Min.Z) * perYalm);
        Way(svg, spots, legs, i => At(spots[i].At), close ? 4 : 3);
        var labels = new List<(float X, float Y, string Text)>();
        foreach (var s in spots)
        {
            var (x, y) = At(s.At);
            svg.Append(Invariant($"<circle cx=\"{x}\" cy=\"{y}\" r=\"{(close ? 4 : 2.5f)}\" fill=\"#fff\" stroke=\"#000\" stroke-width=\"1\"/>"));
            if (!close || x < 0 || x > w || y < 0 || y > h) continue;
            // Corners straight above each other (a descent) share one label: their heights from the top down.
            var same = labels.FindIndex(l => MathF.Abs(l.X - x) < 1 && MathF.Abs(l.Y - y) < 1);
            if (same >= 0) labels[same] = labels[same] with { Text = labels[same].Text + Invariant($" / {s.At.Y:0.0}") };
            else labels.Add((x, y, Invariant($"{s.At.Y:0.0}")));
        }
        Labels(svg, labels);
        var (sx, sy) = At(spots[0].At);
        svg.Append(Invariant($"<circle cx=\"{sx}\" cy=\"{sy}\" r=\"7\" fill=\"#fff\"/>"));
        var (gx, gy) = At(request.To);
        svg.Append(Invariant($"<circle cx=\"{gx}\" cy=\"{gy}\" r=\"{(close ? 9 : 7)}\" fill=\"none\" stroke=\"#ffd23f\" stroke-width=\"3\"/>"));
        svg.Append("</svg>");
        var bar = MathF.Max(1, MathF.Round(size.X / 5 / (close ? 1 : 10)) * (close ? 1 : 10));
        svg.Append(Invariant($"<line x1=\"8\" y1=\"{top + h - 10}\" x2=\"{8 + bar * perYalm}\" y2=\"{top + h - 10}\" stroke=\"#fff\" stroke-width=\"3\"/>"));
        Text(svg, 8, top + h - 16, Invariant($"{bar:0} yalms"), 11);
        Text(svg, w + 10, top + 14, Invariant($"ground {picture.Low:0}–{picture.High:0} high, lighter is higher"), 11, fill: "#aab");
        return top + h;
    }

    /// <summary>The way as lines, each leg in its colour, the steps between legs dashed.</summary>
    private static void Way(StringBuilder svg, List<Spot> spots, IReadOnlyList<TripLeg> legs, Func<int, (float X, float Y)> at, float width)
    {
        for (var i = 1; i < spots.Count; i++)
        {
            var (x1, y1) = at(i - 1);
            var (x2, y2) = at(i);
            svg.Append(spots[i].Joint
                ? Invariant($"<line x1=\"{x1}\" y1=\"{y1}\" x2=\"{x2}\" y2=\"{y2}\" stroke=\"#fff\" stroke-width=\"{width * 0.6f}\" stroke-dasharray=\"5 4\"/>")
                : Invariant($"<line x1=\"{x1}\" y1=\"{y1}\" x2=\"{x2}\" y2=\"{y2}\" stroke=\"{Colour(legs[spots[i].Leg])}\" stroke-width=\"{width}\" stroke-linecap=\"round\"/>"));
        }
    }

    private readonly record struct Sample(float S, float Way, float? Ground);

    /// <summary>Along the way, measured flat: its height and the highest surface beneath it.</summary>
    private static List<Sample> Profile(ZoneScene scene, List<Spot> spots)
    {
        var flat = 0f;
        for (var i = 1; i < spots.Count; i++) flat += Flat(spots[i - 1].At, spots[i].At);
        var step = MathF.Max(0.25f, flat / 900);
        var samples = new List<Sample>();
        var s = 0f;
        for (var i = 1; i < spots.Count; i++)
        {
            Vector3 a = spots[i - 1].At, b = spots[i].At;
            var length = Flat(a, b);
            var count = Math.Max(1, (int)MathF.Ceiling(length / step));
            for (var k = 0; k <= count; k++)
            {
                if (k == 0 && i > 1) continue;
                var p = Vector3.Lerp(a, b, k / (float)count);
                samples.Add(new Sample(s + length * k / count, p.Y, GroundBelow(scene, p)));
            }
            s += length;
        }
        return samples;
    }

    private static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));

    private static float? GroundBelow(ZoneScene scene, Vector3 p)
    {
        float? best = null;
        var box = new Box3(new Vector3(p.X, scene.Bounds.Min.Y, p.Z), new Vector3(p.X, p.Y + 0.5f, p.Z));
        scene.Triangles(box, (in Vector3 a, in Vector3 b, in Vector3 c, ulong material) =>
        {
            var d = (b.Z - c.Z) * (a.X - c.X) + (c.X - b.X) * (a.Z - c.Z);
            if (MathF.Abs(d) < 1e-9f) return;
            var wa = ((b.Z - c.Z) * (p.X - c.X) + (c.X - b.X) * (p.Z - c.Z)) / d;
            var wb = ((c.Z - a.Z) * (p.X - c.X) + (a.X - c.X) * (p.Z - c.Z)) / d;
            var wc = 1 - wa - wb;
            if (wa < 0 || wb < 0 || wc < 0) return;
            var y = wa * a.Y + wb * b.Y + wc * c.Y;
            if (y > p.Y + 0.5f) return;
            if (best is not { } known || y > known) best = y;
        });
        return best;
    }

    private static float SideView(StringBuilder svg, List<Sample> profile, List<Spot> spots, IReadOnlyList<TripLeg> legs, float from, float to,
        float width, float maxHeight, float top, bool trueScale)
    {
        var shown = profile.Where(p => p.S >= from - 0.01f && p.S <= to + 0.01f).ToList();
        var heights = shown.Select(p => p.Way).Concat(shown.Where(p => p.Ground.HasValue).Select(p => p.Ground!.Value)).ToList();
        float low = heights.Min() - 2, high = heights.Max() + 2;
        const float left = 46;
        var plot = width - left - 10;
        float perX = plot / MathF.Max(to - from, 1), perY = (maxHeight - 30) / MathF.Max(high - low, 1);
        if (trueScale)
        {
            perY = perX = MathF.Min(perX, (maxHeight - 30) / MathF.Max(high - low, 1));
            high = low + (maxHeight - 30) / perY;
        }
        var height = (high - low) * perY;
        float X(float s) => left + (s - from) * perX;
        float Y(float h) => top + (high - h) * perY;

        svg.Append(Invariant($"<rect x=\"{left}\" y=\"{top}\" width=\"{plot}\" height=\"{height}\" fill=\"#1d2027\"/>"));
        var tick = Nice((high - low) / 5);
        for (var h = MathF.Ceiling(low / tick) * tick; h <= high; h += tick)
        {
            svg.Append(Invariant($"<line x1=\"{left}\" x2=\"{left + plot}\" y1=\"{Y(h)}\" y2=\"{Y(h)}\" stroke=\"#2c313b\"/>"));
            Text(svg, left - 6, Y(h) + 4, Invariant($"{h:0.#}"), 11, anchor: "end", fill: "#aab");
        }
        var across = Nice((to - from) / 8);
        for (var s = MathF.Ceiling(from / across) * across; s <= to; s += across)
            Text(svg, X(s), top + height + 15, Invariant($"{s:0.#}"), 11, anchor: "middle", fill: "#aab");

        // The ground: filled down to the bottom where it is known, gaps where nothing lies beneath.
        var run = new List<Sample>();
        void Close()
        {
            if (run.Count > 1)
            {
                var points = string.Join(' ', run.Select(p => Invariant($"{X(p.S)},{Y(p.Ground!.Value)}")));
                svg.Append(Invariant($"<polygon points=\"{X(run[0].S)},{top + height} {points} {X(run[^1].S)},{top + height}\" fill=\"#5a5f6b\" stroke=\"#8a909c\" stroke-width=\"1.5\"/>"));
            }
            run.Clear();
        }
        foreach (var p in shown)
        {
            if (p.Ground is { } g && g >= low) run.Add(p);
            else Close();
        }
        Close();

        // The way: each corner at its flat distance.
        var places = new List<(float S, Vector3 At)>();
        var s0 = 0f;
        for (var i = 0; i < spots.Count; i++)
        {
            if (i > 0) s0 += Flat(spots[i - 1].At, spots[i].At);
            places.Add((s0, spots[i].At));
        }
        svg.Append(Invariant($"<svg x=\"{left}\" y=\"{top}\" width=\"{plot}\" height=\"{height}\" overflow=\"hidden\"><g transform=\"translate({-left},{-top})\">"));
        Way(svg, spots, legs, i => (X(places[i].S), Y(places[i].At.Y)), trueScale ? 3.5f : 2.5f);
        svg.Append("</g></svg>");
        var labels = new List<(float X, float Y, string Text)>();
        for (var i = 0; i < places.Count; i++)
        {
            var (s, at) = places[i];
            if (s < from - 0.01f || s > to + 0.01f) continue;
            svg.Append(Invariant($"<circle cx=\"{X(s)}\" cy=\"{Y(at.Y)}\" r=\"{(trueScale ? 4 : 2.5f)}\" fill=\"#fff\" stroke=\"#000\"/>"));
            if (trueScale)
            {
                var ground = profile.MinBy(p => MathF.Abs(p.S - s)).Ground;
                labels.Add((X(s), Y(at.Y), Invariant($"{at.Y:0.0}") + (ground is { } g ? Invariant($" ({at.Y - g:0.0} over ground)") : "")));
            }
        }
        Labels(svg, labels);
        if (!trueScale) Text(svg, left + plot, top - 4, Invariant($"heights drawn ×{perY / perX:0.##} of the distance across"), 11, anchor: "end", fill: "#aab");
        return top + height + 18;
    }

    /// <summary>Labels beside their points, each moved down below any label it would overlap, with a thin line back to its point when moved.</summary>
    private static void Labels(StringBuilder svg, List<(float X, float Y, string Text)> labels)
    {
        var placed = new List<(float X, float Y, float Width)>();
        foreach (var (x, y, text) in labels.OrderBy(l => l.Y))
        {
            var width = text.Length * 6.2f;
            var at = y - 6;
            while (placed.Any(p => x + 7 < p.X + p.Width && p.X < x + 7 + width && MathF.Abs(p.Y - at) < 13)) at += 13;
            if (at > y - 6 + 0.5f) svg.Append(Invariant($"<line x1=\"{x}\" y1=\"{y}\" x2=\"{x + 6}\" y2=\"{at - 4}\" stroke=\"#aab\" stroke-width=\"1\"/>"));
            Text(svg, x + 7, at, text, 11);
            placed.Add((x + 7, at, width));
        }
    }

    private static float Nice(float raw)
    {
        foreach (var step in new[] { 0.5f, 1, 2, 5, 10, 20, 25, 50, 100, 200, 500 })
            if (step >= raw) return step;
        return 1000;
    }

    private static void Text(StringBuilder svg, float x, float y, string text, int size, string weight = "normal", string anchor = "start", string fill = "#e7eaf0")
        => svg.Append(Invariant($"<text x=\"{x}\" y=\"{y}\" font-size=\"{size}\" font-weight=\"{weight}\" text-anchor=\"{anchor}\" fill=\"{fill}\" stroke=\"#000\" stroke-width=\"2.5\" stroke-opacity=\"0.7\" paint-order=\"stroke\">"))
            .Append(System.Security.SecurityElement.Escape(text)).Append("</text>");

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
