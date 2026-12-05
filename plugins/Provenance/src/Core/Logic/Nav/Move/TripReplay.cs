using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Links;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// Everything a plan was asked, written as the lab tool's trip arguments (<c>navlab trip …</c>) and read back from them:
/// the zone, the request, the trip's seed and exact mode, and the links that were usable. The debug log writes it for
/// every plan, so a tester's trip can be planned again on the same map (<see cref="TripPlanner.Plan"/> with
/// <see cref="Request"/>, <see cref="Pick"/> and <see cref="Variation"/>).
/// </summary>
/// <param name="Zone">The zone as written (a territory number in the log; the lab tool also takes a name).</param>
/// <param name="Links">The usable links' ids, in the order the planner got them; null: all of the zone's.</param>
public sealed record TripReplay(string Zone, TripRequest Request, TripVariation Variation, IReadOnlyList<uint>? Links)
{
    /// <summary>The lab tool's range when none is given.</summary>
    public const float DefaultRange = 1.5f;

    /// <summary>
    /// The lab tool builds the ground tiles within this many yalms of the box round the trip's two points (its
    /// <c>--around</c>) when none is given; a long trip gets more (<see cref="Around"/>), at most <see cref="MostAround"/>.
    /// </summary>
    public const float DefaultAround = 160f, MostAround = 600f;

    /// <summary>
    /// How far round the trip's two points the lab tool should build the ground for a replay: half the trip's length
    /// across (a long way can bend far round a mountain or a bay), at least <see cref="DefaultAround"/>, in steps of 20.
    /// </summary>
    public static float Around(Vector3 from, Vector3 to)
    {
        var across = Vector2.Distance(new Vector2(from.X, from.Z), new Vector2(to.X, to.Z));
        return Math.Clamp(MathF.Ceiling(across / 2 / 20) * 20, DefaultAround, MostAround);
    }

    /// <summary>The ground tiles a replay builds: those of the box round both points, widened by <paramref name="around"/>.</summary>
    public static (TileCoord Low, TileCoord High) Box(Vector3 from, Vector3 to, float around, GroundSettings settings)
        => (settings.TileOf(Vector3.Min(from, to) - new Vector3(around)), settings.TileOf(Vector3.Max(from, to) + new Vector3(around)));

    /// <summary>The options <see cref="Read"/> knows (with or without a value); the lab tool adds its own.</summary>
    public static readonly IReadOnlySet<string> Options = new HashSet<string>
    {
        "--range", "--seed", "--exact", "--air", "--dive", "--unmounted", "--no-mount", "--no-fly", "--precise", "--no-walk-off",
        "--floor", "--links", "--walk", "--around", "--keep",
    };

    /// <summary>
    /// The options in <paramref name="args"/> that neither <see cref="Read"/> nor <paramref name="others"/> knows (a typo
    /// would otherwise plan a different trip without a word).
    /// </summary>
    public static IReadOnlyList<string> Unknown(IReadOnlyList<string> args, IReadOnlySet<string> others)
        => args.Skip(7).Where(a => a.StartsWith("--", StringComparison.Ordinal) && !Options.Contains(a) && !others.Contains(a)).Distinct().ToList();

    /// <summary>
    /// The lab tool's arguments for a plan (a re-plan's with the kind of way it keeps). Numbers are written so they read back exactly. Only what differs from the
    /// lab tool's defaults (mounted, may fly and mount, may walk off) is written as an option, except the range, the seed,
    /// the floor rule, the links and how much ground to build round the trip (<see cref="Around"/>), which are always there.
    /// </summary>
    public static string Arguments(uint zone, TripRequest r, TripVariation variation, IReadOnlyList<NavLink>? links)
    {
        var parts = new List<string> { zone.ToString(CultureInfo.InvariantCulture) };
        Point(parts, r.From);
        Point(parts, r.To);
        parts.Add("--range");
        parts.Add(Number(r.Range));
        parts.Add("--seed");
        parts.Add(variation.Seed.ToString(CultureInfo.InvariantCulture));
        if (variation.Exact) parts.Add("--exact");
        if (variation.Keep is { } keep)
        {
            parts.Add("--keep");
            parts.Add(keep.ToString().ToLowerInvariant());
        }
        if (r.Flying) parts.Add("--air");
        if (r.Diving) parts.Add("--dive");
        if (!r.Mounted) parts.Add("--unmounted");
        if (!r.MayMount) parts.Add("--no-mount");
        if (!r.MayFly) parts.Add("--no-fly");
        if (r.PreciseEnd) parts.Add("--precise");
        if (!r.WalkOff) parts.Add("--no-walk-off");
        parts.Add("--floor");
        parts.Add(r.Floor.ToString().ToLowerInvariant());
        parts.Add("--links");
        var ids = links?.Select(l => l.Id).Distinct().ToList();
        parts.Add(ids is { Count: > 0 } ? string.Join(",", ids.Select(i => i.ToString(CultureInfo.InvariantCulture))) : "none");
        parts.Add("--around");
        parts.Add(Number(Around(r.From, r.To)));
        return string.Join(" ", parts);
    }

    /// <summary>
    /// Reads the lab tool's trip arguments: the zone, two points, then options in any order (options it doesn't know are
    /// passed over). <c>--walk</c> is the old shorthand for on foot with no mount and no flying.
    /// </summary>
    /// <exception cref="FormatException">The zone or a point is missing, or an option's value can't be read.</exception>
    public static TripReplay Read(IReadOnlyList<string> args)
    {
        if (args.Count < 7) throw new FormatException("A trip is a zone and two points: <zone> <x y z> <x y z>.");
        var from = ReadPoint(args, 1);
        var to = ReadPoint(args, 4);
        bool Has(string option) => args.Skip(7).Contains(option);
        string? Value(string option)
        {
            for (var i = 7; i < args.Count; i++)
                if (args[i] == option)
                    return i + 1 < args.Count ? args[i + 1] : throw new FormatException($"{option} needs a value.");
            return null;
        }

        var walk = Has("--walk");
        var range = Value("--range") is { } rangeText ? ReadFloat(rangeText, "--range") : DefaultRange;
        var seed = Value("--seed") is { } seedText
            ? int.TryParse(seedText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) ? s : throw new FormatException($"--seed: \"{seedText}\" is no whole number.")
            : 0;
        var floor = Value("--floor") is { } floorText
            ? Enum.TryParse<RouteFloor>(floorText, ignoreCase: true, out var f) && Enum.IsDefined(f) ? f : throw new FormatException($"--floor: \"{floorText}\" is none of exact, nearby, flag.")
            : RouteFloor.Exact;
        var request = new TripRequest(from, to, range,
            MayFly: !walk && !Has("--no-fly"),
            MayMount: !walk && !Has("--no-mount"),
            Mounted: !walk && !Has("--unmounted"),
            Flying: !walk && Has("--air"),
            Diving: !walk && Has("--dive"),
            WalkOff: !Has("--no-walk-off"))
        {
            PreciseEnd = Has("--precise"),
            Floor = floor,
        };
        RouteKind? keep = Value("--keep") is { } keepText
            ? Enum.TryParse<RouteKind>(keepText, ignoreCase: true, out var k) && Enum.IsDefined(k) ? k : throw new FormatException($"--keep: \"{keepText}\" is none of {string.Join(", ", Enum.GetNames<RouteKind>()).ToLowerInvariant()}.")
            : null;
        return new TripReplay(args[0], request, new TripVariation(seed, Has("--exact")) { Keep = keep }, ReadLinks(Value("--links")));
    }

    /// <summary>The zone's links that were usable, in the zone's order (the order the plugin hands them to the planner).</summary>
    public IReadOnlyList<NavLink> Pick(IReadOnlyList<NavLink> zoneLinks)
    {
        if (Links == null) return zoneLinks;
        var wanted = Links.ToHashSet();
        return zoneLinks.Where(l => wanted.Contains(l.Id)).ToList();
    }

    private static IReadOnlyList<uint>? ReadLinks(string? text)
    {
        if (text == null || text == "none") return Array.Empty<uint>();
        if (text == "all") return null;
        var ids = new List<uint>();
        foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries))
            ids.Add(uint.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : throw new FormatException($"--links: \"{part}\" is no link number."));
        return ids;
    }

    private static void Point(List<string> parts, Vector3 p)
    {
        parts.Add(Number(p.X));
        parts.Add(Number(p.Y));
        parts.Add(Number(p.Z));
    }

    // .NET writes the shortest text that reads back to the same float.
    private static string Number(float value) => value.ToString(CultureInfo.InvariantCulture);

    private static Vector3 ReadPoint(IReadOnlyList<string> args, int at)
        => new(ReadFloat(args[at], "a point"), ReadFloat(args[at + 1], "a point"), ReadFloat(args[at + 2], "a point"));

    private static float ReadFloat(string text, string what)
        => float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : throw new FormatException($"{what}: \"{text}\" is no number.");
}
