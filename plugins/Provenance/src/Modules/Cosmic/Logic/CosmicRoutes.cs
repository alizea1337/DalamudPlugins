using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;

namespace Provenance.Modules.Cosmic.Logic;

/// <summary>A gathering point in a stellar mission area.</summary>
/// <param name="Id">Its GatheringPoint row, which is also the game object's data id.</param>
/// <param name="Landing">Where to land to reach it (the point itself when the table has nothing better).</param>
public sealed record RouteNode(uint Id, Vector3 Position, Vector3 Landing);

/// <summary>The gathering points of one mission area (a WKSMissionMapMarker row), for miners or botanists.</summary>
/// <param name="ClassJob">16 Miner, 17 Botanist.</param>
public sealed record CosmicRoute(uint Marker, uint Territory, uint ClassJob, IReadOnlyList<RouteNode> Nodes);

/// <summary>A spot a fisher casts from: where to stand, and a point to face.</summary>
public sealed record FishingStand(Vector3 Position, Vector3 Facing);

/// <summary>Fishing spots around one area's middle (x, z in world coordinates), with the fisher map markers there.</summary>
public sealed record FishingArea(uint Territory, float X, float Z, IReadOnlyList<uint> Markers, IReadOnlyList<FishingStand> Stands);

/// <summary>
/// The shipped cosmicroutes.json (built by <c>tools/CosmicRoutes</c>): gathering points per mission area, keyed by the
/// map marker row of the missions' objective, and fishers' spots. Pure: the plugin reads it from its resources, the
/// tests from the file.
/// </summary>
public sealed class CosmicRouteTable
{
    public static readonly CosmicRouteTable Empty = new(new Dictionary<uint, CosmicRoute>(), Array.Empty<FishingArea>(), Array.Empty<uint>(), "");

    private readonly Dictionary<uint, CosmicRoute> routes;
    private readonly Dictionary<uint, FishingArea> fishingByMarker = new();

    private CosmicRouteTable(Dictionary<uint, CosmicRoute> routes, IReadOnlyList<FishingArea> fishing, IReadOnlyList<uint> missing, string generated)
    {
        this.routes = routes;
        Fishing = fishing;
        Missing = missing;
        Generated = generated;
        foreach (var area in fishing)
            foreach (var m in area.Markers)
                fishingByMarker.TryAdd(m, area);
    }

    /// <summary>Every route, by map marker row.</summary>
    public IReadOnlyCollection<CosmicRoute> Routes => routes.Values;

    public IReadOnlyList<FishingArea> Fishing { get; }

    /// <summary>Map markers of supported miner and botanist missions the table has no route for (the run searches the area there).</summary>
    public IReadOnlyList<uint> Missing { get; }

    /// <summary>When the table was built (yyyy-mm-dd).</summary>
    public string Generated { get; }

    /// <summary>The route of a mission area by its map marker row, or null.</summary>
    public CosmicRoute? Route(uint marker) => routes.GetValueOrDefault(marker);

    /// <summary>The fishing spots of a fisher's map marker, or null.</summary>
    public FishingArea? FishingAt(uint marker) => fishingByMarker.GetValueOrDefault(marker);

    public static CosmicRouteTable Parse(Stream json)
    {
        using var doc = JsonDocument.Parse(json);
        return Parse(doc.RootElement);
    }

    public static CosmicRouteTable Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return Parse(doc.RootElement);
    }

    private static CosmicRouteTable Parse(JsonElement root)
    {
        static Vector3 V(JsonElement a, int at) => new(a[at].GetSingle(), a[at + 1].GetSingle(), a[at + 2].GetSingle());

        var routes = new Dictionary<uint, CosmicRoute>();
        if (root.TryGetProperty("routes", out var rs))
            foreach (var r in rs.EnumerateObject())
            {
                if (!uint.TryParse(r.Name, out var marker)) continue;
                var nodes = new List<RouteNode>();
                foreach (var n in r.Value.GetProperty("nodes").EnumerateArray())
                    nodes.Add(new RouteNode(n[0].GetUInt32(), V(n, 1), n.GetArrayLength() >= 7 ? V(n, 4) : V(n, 1)));
                if (nodes.Count == 0) continue;
                routes[marker] = new CosmicRoute(marker, r.Value.GetProperty("territory").GetUInt32(), r.Value.GetProperty("job").GetUInt32(), nodes);
            }

        var fishing = new List<FishingArea>();
        if (root.TryGetProperty("fishing", out var fs))
            foreach (var f in fs.EnumerateArray())
            {
                var at = f.GetProperty("at");
                var stands = f.GetProperty("stands").EnumerateArray().Select(s => new FishingStand(V(s, 0), V(s, 3))).ToList();
                var markers = f.GetProperty("markers").EnumerateArray().Select(m => m.GetUInt32()).ToList();
                if (stands.Count > 0) fishing.Add(new FishingArea(f.GetProperty("territory").GetUInt32(), at[0].GetSingle(), at[1].GetSingle(), markers, stands));
            }

        var missing = root.TryGetProperty("missing", out var ms) ? ms.EnumerateArray().Select(m => m.GetUInt32()).ToList() : new List<uint>();
        var generated = root.TryGetProperty("generated", out var g) ? g.GetString() ?? "" : "";
        return new CosmicRouteTable(routes, fishing, missing, generated);
    }
}
