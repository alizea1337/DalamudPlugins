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
/// the zone, the request, the trip's seed and exact mode, the links that were usable and the time model's values that
/// weren't the starting ones (measured on the tester's PC: they decide between candidates). The debug log writes it for
/// every plan, so a tester's trip can be planned again on the same map (<see cref="TripPlanner.Plan"/> with
/// <see cref="Request"/>, <see cref="Pick"/>, <see cref="Variation"/> and <see cref="Times"/>).
/// </summary>
/// <param name="Zone">The zone as written (a territory number in the log; the lab tool also takes a name).</param>
/// <param name="Links">The usable links' ids, in the order the planner got them; null: all of the zone's.</param>
/// <param name="Times">The time model the plan was made with (the starting values with what <c>--times</c> names).</param>
public sealed record TripReplay(string Zone, TripRequest Request, TripVariation Variation, IReadOnlyList<uint>? Links, TripTimeModel Times)
{
    /// <summary>
    /// The extra searches the plan in game dropped for time (<c>--drop-extra links,second-ground</c>; empty: none): the lab tool,
    /// with all the time it wants, must drop those too, and only those, to plan the same way.
    /// </summary>
    public IReadOnlyList<RouteKind> Dropped { get; init; } = Array.Empty<RouteKind>();

    /// <summary>Which search found the ways over the ground (<c>--search</c>); null where the line doesn't say: one typed by hand, or logged by 0.62.0 or before, all of whose ways were Detour's.</summary>
    public WaySearch? Search { get; init; }

    /// <summary>The searches that are extras (<see cref="TripPlanner"/>), by their names in <c>--drop-extra</c>.</summary>
    private static readonly (RouteKind Kind, string Name)[] ExtraNames =
        [(RouteKind.Links, "links"), (RouteKind.SecondGround, "second-ground"), (RouteKind.SecondFlight, "second-flight"),
            (RouteKind.Flight, "ride-out")];

    /// <summary>
    /// The option naming the extra searches a plan dropped for time, as the lab tool reads it (<c>--drop-extra links,second-ground</c>;
    /// "" when none were).
    /// </summary>
    public static string DropOption(IEnumerable<RouteKind>? dropped)
    {
        var names = ExtraNames.Where(e => dropped?.Contains(e.Kind) == true).Select(e => e.Name).ToList();
        return names.Count == 0 ? "" : "--drop-extra " + string.Join(",", names);
    }

    /// <summary>
    /// The extra searches <c>--drop-extra</c> names. A bare <c>--drop-extra</c> (followed by another option or nothing) is a line from
    /// before the list was written, when every extra search was dropped together.
    /// </summary>
    private static IReadOnlyList<RouteKind> ReadDropped(IReadOnlyList<string> args)
    {
        for (var i = 7; i < args.Count; i++)
        {
            if (args[i] != "--drop-extra") continue;
            if (i + 1 >= args.Count || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                return ExtraNames.Select(e => e.Kind).Where(k => k != RouteKind.Flight).ToList(); // riding out came after the list
            var kinds = new List<RouteKind>();
            foreach (var part in args[i + 1].Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var known = Array.FindIndex(ExtraNames, e => e.Name == part);
                if (known < 0) throw new FormatException($"--drop-extra: \"{part}\" is none of {string.Join(", ", ExtraNames.Select(e => e.Name))}.");
                if (!kinds.Contains(ExtraNames[known].Kind)) kinds.Add(ExtraNames[known].Kind);
            }
            return kinds;
        }
        return Array.Empty<RouteKind>();
    }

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

    /// <summary>
    /// The options <see cref="Read"/> knows (with or without a value); the lab tool adds its own. <c>--landing</c>, <c>--raise</c> and
    /// <c>--raised-by</c> are in logs from when a flight's landing and height were drawn by chance: they are passed over.
    /// </summary>
    public static readonly IReadOnlySet<string> Options = new HashSet<string>
    {
        "--range", "--seed", "--exact", "--air", "--dive", "--unmounted", "--no-mount", "--no-fly", "--precise", "--no-walk-off",
        "--floor", "--links", "--walk", "--around", "--keep", "--times", "--best", "--no-shortcuts", "--drop-extra", "--bow-side", "--raise",
        "--varied-end", "--end-spot", "--raised-by", "--landing", "--exact-landing", "--land-on-goal", "--land-in", "--end-range", "--blocked-end", "--blocked-landing",
        "--refused-landing", "--refused-before", "--refused-known", "--occupied", "--ride-follows", "--through", "--rise", "--floor-hint", "--search",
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
    /// <param name="dropped">The extra searches the plan dropped for time (known once it is made; <see cref="DropOption"/>).</param>
    /// <param name="search">Which search the maps are asked with.</param>
    public static string Arguments(uint zone, TripRequest r, TripVariation variation, IReadOnlyList<NavLink>? links, TripTimeModel? times = null,
        IReadOnlyCollection<RouteKind>? dropped = null, WaySearch? search = null)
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
        if (variation.TakeBest) parts.Add("--best");
        if (variation.SkipShortcuts) parts.Add("--no-shortcuts");
        if (variation.BowSide is { } side)
        {
            parts.Add("--bow-side");
            parts.Add(side > 0 ? "left" : "right");
        }
        if (variation.EndSpot is { } spot)
        {
            parts.Add("--end-spot");
            parts.Add(string.Join("/", Number(spot.X), Number(spot.Y), Number(spot.Z)));
        }
        if (variation.BlockedEnd is { } blocked)
        {
            parts.Add("--blocked-end");
            parts.Add(string.Join("/", Number(blocked.X), Number(blocked.Y), Number(blocked.Z)));
        }
        if (variation.BlockedLanding is { } stuckLanding)
        {
            parts.Add("--blocked-landing");
            parts.Add(string.Join("/", Number(stuckLanding.X), Number(stuckLanding.Y), Number(stuckLanding.Z)));
        }
        if (variation.RefusedLanding is { } refused)
        {
            parts.Add("--refused-landing");
            parts.Add(string.Join("/", Number(refused.X), Number(refused.Y), Number(refused.Z)));
        }
        if (variation.RefusedBefore is { } earlier)
        {
            parts.Add("--refused-before");
            parts.Add(string.Join("/", Number(earlier.X), Number(earlier.Y), Number(earlier.Z)));
        }
        foreach (var known in variation.RefusedKnown ?? [])
        {
            parts.Add("--refused-known");
            parts.Add(string.Join("/", Number(known.X), Number(known.Y), Number(known.Z)));
        }
        if (variation.Through is { } through)
        {
            parts.Add("--through");
            parts.Add(string.Join("/", Number(through.X), Number(through.Y), Number(through.Z)));
        }
        if (r.Flying) parts.Add("--air");
        if (r.Diving) parts.Add("--dive");
        if (!r.Mounted) parts.Add("--unmounted");
        if (!r.MayMount) parts.Add("--no-mount");
        if (!r.MayFly) parts.Add("--no-fly");
        if (r.PreciseEnd) parts.Add("--precise");
        if (r.VariedEnd) parts.Add("--varied-end");
        if (r.EndRange > 0)
        {
            parts.Add("--end-range");
            parts.Add(Number(r.EndRange));
        }
        foreach (var other in r.Occupied)
        {
            parts.Add("--occupied");
            parts.Add(string.Join("/", Number(other.X), Number(other.Y), Number(other.Z)));
        }
        if (r.Rise > TripPlanner.BesideRise)
        {
            parts.Add("--rise");
            parts.Add(Number(r.Rise));
        }
        if (r.ExactLanding) parts.Add("--exact-landing");
        if (r.LandOnGoal) parts.Add("--land-on-goal");
        if (r.LandIn is { } area)
        {
            parts.Add("--land-in");
            float[] numbers = [area.Centre.X, area.Centre.Y, area.Centre.Z, area.Half.X, area.Half.Y, area.Half.Z, area.Yaw];
            parts.Add(string.Join(",", numbers.Select(Number)) + (area.Cylinder ? ",cylinder" : ",box"));
        }
        if (r.RideFollows) parts.Add("--ride-follows");
        if (!r.WalkOff) parts.Add("--no-walk-off");
        parts.Add("--floor");
        parts.Add(r.Floor.ToString().ToLowerInvariant());
        // The goal as asked, before the floor search moved it onto the ground: a varied end measures from it (EndSpot.OffGround).
        if (r.FloorHint is { } hint)
        {
            parts.Add("--floor-hint");
            parts.Add(string.Join("/", Number(hint.X), Number(hint.Y), Number(hint.Z)));
        }
        parts.Add("--links");
        var ids = links?.Select(l => l.Id).Distinct().ToList();
        parts.Add(ids is { Count: > 0 } ? string.Join(",", ids.Select(i => i.ToString(CultureInfo.InvariantCulture))) : "none");
        parts.Add("--around");
        parts.Add(Number(Around(r.From, r.To)));
        if (times != null && TimesText(times) is { Length: > 0 } measured)
        {
            parts.Add("--times");
            parts.Add(measured);
        }
        if (search is { } ground)
        {
            parts.Add("--search");
            parts.Add(ground.ToString().ToLowerInvariant());
        }
        if (DropOption(dropped) is { Length: > 0 } drop) parts.Add(drop);
        return string.Join(" ", parts);
    }

    /// <summary>The time model's values, by the name <c>--times</c> gives them (a link's time as <c>link.</c> and its kind).</summary>
    private static readonly (string Name, Func<TripTimeModel, float> Get, Func<TripTimeModel, float, TripTimeModel> Set)[] TimeValues =
    [
        ("run", m => m.RunSpeed, (m, v) => m with { RunSpeed = v }),
        ("sprint", m => m.SprintSpeed, (m, v) => m with { SprintSpeed = v }),
        ("ride", m => m.RideSpeed, (m, v) => m with { RideSpeed = v }),
        ("fly", m => m.FlySpeed, (m, v) => m with { FlySpeed = v }),
        ("mount", m => m.MountSeconds, (m, v) => m with { MountSeconds = v }),
        ("takeoff", m => m.TakeOffSeconds, (m, v) => m with { TakeOffSeconds = v }),
        ("takeoff.moving", m => m.TakeOffMovingSeconds, (m, v) => m with { TakeOffMovingSeconds = v }),
        ("takeoff.yalms", m => m.TakeOffYalms, (m, v) => m with { TakeOffYalms = v }),
        ("land", m => m.LandSeconds, (m, v) => m with { LandSeconds = v }),
        ("teleport", m => m.TeleportSeconds, (m, v) => m with { TeleportSeconds = v }),
        ("teleport.inzone", m => m.InZoneTeleportSeconds, (m, v) => m with { InZoneTeleportSeconds = v }),
        ("jump", m => m.JumpSeconds, (m, v) => m with { JumpSeconds = v }),
        ("drop", m => m.DropSeconds, (m, v) => m with { DropSeconds = v }),
        ("gate", m => m.GateSeconds, (m, v) => m with { GateSeconds = v }),
        ("climb", m => m.ClimbDegrees, (m, v) => m with { ClimbDegrees = v }),
        ("sprint.seconds", m => m.SprintSeconds, (m, v) => m with { SprintSeconds = v }),
        ("jog", m => m.JogSpeed, (m, v) => m with { JogSpeed = v }),
        ("jog.on", m => m.Jogging ? 1 : 0, (m, v) => m with { Jogging = v != 0 }),
    ];

    /// <summary>The values that differ from the starting ones, as <c>name=value</c> joined by commas ("" when none do).</summary>
    internal static string TimesText(TripTimeModel times)
    {
        var parts = new List<string>();
        foreach (var (name, get, _) in TimeValues)
            if (get(times) is var value && !value.Equals(get(TripTimeModel.Starting))) parts.Add($"{name}={Number(value)}");
        if (times.LinkSeconds != null)
            foreach (var (kind, seconds) in times.LinkSeconds.OrderBy(l => l.Key))
                parts.Add($"link.{kind.ToString().ToLowerInvariant()}={Number(seconds)}");
        return string.Join(",", parts);
    }

    private static TripTimeModel ReadTimes(string? text)
    {
        var times = TripTimeModel.Starting;
        if (text == null) return times;
        Dictionary<LinkKind, float>? links = null;
        foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split('=');
            if (pair.Length != 2) throw new FormatException($"--times: \"{part}\" is no name=value.");
            var value = ReadFloat(pair[1], "--times " + pair[0]);
            if (pair[0].StartsWith("link.", StringComparison.Ordinal))
            {
                if (!Enum.TryParse<LinkKind>(pair[0][5..], ignoreCase: true, out var kind) || !Enum.IsDefined(kind))
                    throw new FormatException($"--times: \"{pair[0]}\" is no kind of link.");
                (links ??= new())[kind] = value;
                continue;
            }
            var known = Array.FindIndex(TimeValues, t => t.Name == pair[0]);
            if (known < 0) throw new FormatException($"--times: \"{pair[0]}\" is none of {string.Join(", ", TimeValues.Select(t => t.Name))} or link.<kind>.");
            times = TimeValues[known].Set(times, value);
        }
        return links == null ? times : times with { LinkSeconds = links };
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
        IEnumerable<string> Values(string option)
        {
            for (var i = 7; i < args.Count; i++)
                if (args[i] == option)
                    yield return i + 1 < args.Count ? args[i + 1] : throw new FormatException($"{option} needs a value.");
        }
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
            VariedEnd = Has("--varied-end"),
            EndRange = Value("--end-range") is { } endRangeText ? ReadFloat(endRangeText, "--end-range") : 0,
            Occupied = Values("--occupied").Select(text => ReadSpot(text, "--occupied")).ToArray(),
            ExactLanding = Has("--exact-landing"),
            LandOnGoal = Has("--land-on-goal"),
            LandIn = Value("--land-in") is { } areaText ? ReadArea(areaText) : null,
            RideFollows = Has("--ride-follows"),
            Rise = Value("--rise") is { } riseText ? ReadFloat(riseText, "--rise") : TripPlanner.BesideRise,
            Floor = floor,
            FloorHint = Value("--floor-hint") is { } hintText ? ReadSpot(hintText, "--floor-hint") : null,
        };
        RouteKind? keep = Value("--keep") is { } keepText
            ? Enum.TryParse<RouteKind>(keepText, ignoreCase: true, out var k) && Enum.IsDefined(k) ? k : throw new FormatException($"--keep: \"{keepText}\" is none of {string.Join(", ", Enum.GetNames<RouteKind>()).ToLowerInvariant()}.")
            : null;
        WaySearch? search = Value("--search") is { } searchText
            ? Enum.TryParse<WaySearch>(searchText, ignoreCase: true, out var w) && Enum.IsDefined(w) ? w : throw new FormatException($"--search: \"{searchText}\" is none of {string.Join(", ", Enum.GetNames<WaySearch>()).ToLowerInvariant()}.")
            : null;
        int? bowSide = Value("--bow-side") switch
        {
            null => null,
            "left" => 1,
            "right" => -1,
            var other => throw new FormatException($"--bow-side: \"{other}\" is neither left nor right."),
        };
        Vector3? endSpot = Value("--end-spot") is { } spotText ? ReadSpot(spotText, "--end-spot") : null;
        Vector3? through = Value("--through") is { } throughText ? ReadSpot(throughText, "--through") : null;
        Vector3? blockedEnd = Value("--blocked-end") is { } blockedText ? ReadSpot(blockedText, "--blocked-end") : null;
        Vector3? blockedLanding = Value("--blocked-landing") is { } stuckText ? ReadSpot(stuckText, "--blocked-landing") : null;
        Vector3? refusedLanding = Value("--refused-landing") is { } refusedText ? ReadSpot(refusedText, "--refused-landing") : null;
        Vector3? refusedBefore = Value("--refused-before") is { } beforeText ? ReadSpot(beforeText, "--refused-before") : null;
        return new TripReplay(args[0], request, new TripVariation(seed, Has("--exact"))
            {
                Keep = keep, Through = through, TakeBest = Has("--best"), SkipShortcuts = Has("--no-shortcuts"),
                BowSide = bowSide, EndSpot = endSpot,
                BlockedEnd = blockedEnd, BlockedLanding = blockedLanding, RefusedLanding = refusedLanding, RefusedBefore = refusedBefore,
                RefusedKnown = Values("--refused-known").Select(text => ReadSpot(text, "--refused-known")).ToArray() is { Length: > 0 } known ? known : null,
            },
            ReadLinks(Value("--links")),
            ReadTimes(Value("--times"))) { Dropped = ReadDropped(args), Search = search };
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

    /// <summary>A point written as <c>x/y/z</c> (one argument: <c>--end-spot</c>, <c>--landing</c>, <c>--blocked-end</c>, <c>--blocked-landing</c>, <c>--refused-landing</c>, <c>--refused-before</c>; no commas, which read as decimal ones).</summary>
    private static Vector3 ReadSpot(string text, string option)
    {
        var parts = text.Split('/');
        if (parts.Length != 3) throw new FormatException($"{option}: \"{text}\" is no x/y/z.");
        return new Vector3(ReadFloat(parts[0], option), ReadFloat(parts[1], option), ReadFloat(parts[2], option));
    }

    /// <summary>The area a trip lands in, as <c>x,y,z,hx,hy,hz,yaw,box|cylinder</c>: its middle, its half sizes and how it is turned.</summary>
    private static LandingArea ReadArea(string text)
    {
        var parts = text.Split(',');
        if (parts.Length != 8 || parts[7] is not ("box" or "cylinder")) throw new FormatException($"--land-in: \"{text}\" is no x,y,z,hx,hy,hz,yaw,box|cylinder.");
        var n = parts.Take(7).Select(p => ReadFloat(p, "--land-in")).ToArray();
        return new LandingArea(new Vector3(n[0], n[1], n[2]), new Vector3(n[3], n[4], n[5]), n[6], parts[7] == "cylinder");
    }

    private static Vector3 ReadPoint(IReadOnlyList<string> args, int at)
        => new(ReadFloat(args[at], "a point"), ReadFloat(args[at + 1], "a point"), ReadFloat(args[at + 2], "a point"));

    private static float ReadFloat(string text, string what)
        => float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : throw new FormatException($"{what}: \"{text}\" is no number.");
}
