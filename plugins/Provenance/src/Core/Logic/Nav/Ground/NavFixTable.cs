using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Provenance.Core.Logic.Nav.Ground;

public enum FixKind { Link, Block, Floor, Cost, Suppress, Note }

public sealed record NavFix(string Id, FixKind Kind, string Why, Box3 Bounds, FixVolume? Volume = null,
    GroundLink? Link = null, float Factor = 1)
{
    internal ulong GeometryHash()
    {
        var hash = Fnv.Start();
        hash.Add((int)Kind);
        if (Volume is { } volume)
        {
            hash.Add(volume.Bounds.Min.Y);
            hash.Add(volume.Bounds.Max.Y);
            foreach (var v in volume.Corners) { hash.Add(v.X); hash.Add(v.Y); }
        }
        return hash.Value;
    }
}

public sealed class ZoneFixes : IStepCosts
{
    public static readonly ZoneFixes Empty = new([]);
    public IReadOnlyList<NavFix> Entries { get; }
    private readonly NavFix[] costs, suppressions, geometry;
    private readonly GroundLink[] links;

    internal ZoneFixes(NavFix[] entries)
    {
        Entries = Array.AsReadOnly(entries);
        costs = entries.Where(e => e.Kind == FixKind.Cost).ToArray();
        suppressions = entries.Where(e => e.Kind == FixKind.Suppress).ToArray();
        geometry = entries.Where(e => e.Kind is FixKind.Block or FixKind.Floor or FixKind.Suppress)
            .OrderBy(e => e.GeometryHash()).ToArray();
        links = entries.Where(e => e.Link.HasValue).Select(e => e.Link!.Value).ToArray();
    }

    public bool HasCosts => costs.Length != 0;
    internal NavFix[] Touching(Box3 source) => geometry.Length == 0 ? [] : geometry.Where(f => f.Bounds.Touches(source)).ToArray();

    internal List<GroundLink> Carried(IReadOnlyList<GroundLink>? generated, TileCoord tile, GroundSettings settings)
    {
        var result = GroundLink.Carried(generated, tile, settings);
        if (suppressions.Length > 0) result.RemoveAll(Suppresses);
        // An explicit replacement may deliberately cross a suppressed automatic link.
        foreach (var link in links)
            if (link.CarriedBy(tile, settings)) result.Add(link);
        if (links.Length > 0) result.Sort((a, b) => a.Hash().CompareTo(b.Hash()));
        return result;
    }

    /// <summary>
    /// The both-ways links the tile's neighbours carry that land in the tile, in a fixed order: the way back of each
    /// starts on one of the tile's polygons, so the tile keeps a link free for it (<see cref="GroundTile.MakeRoomForLinks"/>).
    /// </summary>
    /// <remarks>
    /// Asked twice for every tile of a zone (its fingerprint, its build), so the links are sorted by the tile they land in
    /// once per list and tile size, and kept while the list lives. A list is not changed once it has been handed in.
    /// </remarks>
    internal IReadOnlyList<GroundLink> Landing(IReadOnlyList<GroundLink>? generated, TileCoord tile, GroundSettings settings)
    {
        if (generated is not { Count: > 0 } && links.Length == 0) return [];
        var bySize = landingIndex.GetValue(generated ?? (object)NoLinks, static _ => new());
        var index = bySize.GetOrAdd((settings.TileSize, generated?.Count ?? 0), _ => LandingIndex(generated, settings));
        return index.TryGetValue(tile, out var landing) ? landing : [];
    }

    private static readonly GroundLink[] NoLinks = [];
    private readonly ConditionalWeakTable<object, ConcurrentDictionary<(float TileSize, int Count), Dictionary<TileCoord, GroundLink[]>>> landingIndex = new();

    private Dictionary<TileCoord, GroundLink[]> LandingIndex(IReadOnlyList<GroundLink>? generated, GroundSettings settings)
    {
        var lists = new Dictionary<TileCoord, List<GroundLink>>();
        void Consider(GroundLink link)
        {
            if (!link.BothWays) return;
            var from = settings.TileOf(link.From);
            var to = settings.TileOf(link.To);
            // Carried by the tile it starts in (Carried), and landing in another.
            if (to == from || !link.CarriedBy(from, settings)) return;
            if (!lists.TryGetValue(to, out var list)) lists[to] = list = new List<GroundLink>();
            list.Add(link);
        }
        if (generated != null)
            foreach (var link in generated)
                if (suppressions.Length == 0 || !Suppresses(link)) Consider(link);
        foreach (var link in links) Consider(link);
        var index = new Dictionary<TileCoord, GroundLink[]>(lists.Count);
        foreach (var (tile, list) in lists)
        {
            list.Sort((a, b) => a.Hash().CompareTo(b.Hash()));
            index[tile] = list.ToArray();
        }
        return index;
    }

    internal bool Suppresses(GroundLink link)
        => suppressions.Any(f => f.Volume!.Contains(link.From) || f.Volume.Contains(link.To) || f.Volume.Fraction(link.From, link.To) > 0);

    public float Extra(Vector3 from, Vector3 to)
    {
        var distance = Vector3.Distance(from, to);
        var cost = 0f;
        foreach (var fix in costs) cost += distance * fix.Volume!.Fraction(from, to) * (fix.Factor - 1);
        return cost;
    }

    /// <summary>A turn follows the floor between its endpoints, so compare its X/Z with each costly footprint.</summary>
    internal bool TurnCrossesCost(Vector3 from, Vector3 to)
    {
        foreach (var fix in costs)
        {
            var y = fix.Bounds.Min.Y;
            if (fix.Factor > 1 && fix.Volume!.Fraction(new(from.X, y, from.Z), new(to.X, y, to.Z)) > 0) return true;
        }
        return false;
    }
}

/// <summary>The versioned table produced by NavLab. Every entry is validated before any is used.</summary>
public sealed class NavFixTable
{
    public const int Format = 1;
    public static readonly NavFixTable Empty = new();
    private readonly Dictionary<uint, ZoneFixes> zones = new();
    public ZoneFixes For(uint territory) => zones.GetValueOrDefault(territory, ZoneFixes.Empty);

    public static NavFixTable Read(string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
        var root = doc.RootElement;
        if (!Field(root, "format", JsonValueKind.Number).TryGetInt32(out var version) || version != Format)
            throw new JsonException($"Unsupported navigation fix format {Field(root, "format")}.");
        if (!Field(root, "builder", JsonValueKind.Number).TryGetInt32(out var builder) || builder <= 0 || builder > TileFingerprint.BuilderVersion)
            throw new JsonException("Unsupported navigation fix builder version.");
        var result = new NavFixTable();
        foreach (var property in Field(root, "zones", JsonValueKind.Object).EnumerateObject())
        {
            if (!uint.TryParse(property.Name, NumberStyles.None, CultureInfo.InvariantCulture, out var zone) || zone == 0 || result.zones.ContainsKey(zone))
                throw new JsonException($"Invalid or duplicate territory {property.Name}.");
            var entries = Field(property.Value, "entries", JsonValueKind.Array).EnumerateArray().Select(ReadEntry).ToArray();
            if (entries.DistinctBy(e => e.Id).Count() != entries.Length ||
                entries.Where(e => e.Link.HasValue).GroupBy(e => e.Link!.Value.Id).Any(g => g.Count() > 1))
                throw new JsonException($"Duplicate navigation fix id in territory {zone}.");
            result.zones.Add(zone, new ZoneFixes(entries));
        }
        return result;
    }

    private static JsonElement Field(JsonElement value, string key, JsonValueKind? kind = null)
    {
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(key, out var field) || (kind.HasValue && field.ValueKind != kind))
            throw new JsonException($"Missing or invalid navigation fix field '{key}'.");
        return field;
    }

    private static string String(JsonElement obj, string key)
    {
        var value = Field(obj, key, JsonValueKind.String).GetString();
        return !string.IsNullOrWhiteSpace(value) ? value : throw new JsonException($"Empty navigation fix field '{key}'.");
    }

    private static float[] Numbers(JsonElement array, int length)
    {
        if (array.ValueKind != JsonValueKind.Array || array.GetArrayLength() != length) throw new JsonException($"Expected {length} coordinates.");
        return array.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.Number && e.TryGetSingle(out var n) && MathF.Abs(n) <= ZoneScene.WorldLimit
            ? n : throw new JsonException("Coordinate outside the game world.")).ToArray();
    }

    private static Vector3 Point(JsonElement obj, string key)
    {
        var v = Numbers(Field(obj, key), 3);
        return new(v[0], v[1], v[2]);
    }

    private static FixVolume Volume(JsonElement entry)
    {
        if (entry.TryGetProperty("box", out var box))
        {
            var a = Point(box, "min");
            var b = Point(box, "max");
            if (entry.TryGetProperty("poly", out _) || b.X <= a.X || b.Z <= a.Z || b.Y < a.Y) throw new JsonException("Invalid fix box.");
            return new([new(a.X, a.Z), new(b.X, a.Z), new(b.X, b.Z), new(a.X, b.Z)], a.Y, b.Y);
        }
        var poly = Field(entry, "poly");
        var y = Numbers(Field(poly, "y"), 2);
        var xz = Field(poly, "xz", JsonValueKind.Array).EnumerateArray().Select(e => Numbers(e, 2)).Select(v => new Vector2(v[0], v[1])).ToArray();
        return new(xz, y[0], y[1]);
    }

    internal static bool ValidDropHeight(Vector3 from, Vector3 to) => from.Y - to.Y is > 0f and <= 6f;

    private static NavFix ReadEntry(JsonElement entry)
    {
        var id = String(entry, "id");
        if (id.Length > 80 || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_'))) throw new JsonException($"Invalid fix id '{id}'.");
        var why = String(entry, "why");
        var kind = String(entry, "kind") switch
        {
            "link" => FixKind.Link, "block" => FixKind.Block, "floor" => FixKind.Floor, "cost" => FixKind.Cost,
            "suppress" => FixKind.Suppress, "note" => FixKind.Note, var k => throw new JsonException($"Unknown fix kind '{k}'.")
        };
        if (kind == FixKind.Link)
        {
            var type = String(entry, "type") switch
            {
                "drop" => LinkKind.Drop, "jump" => LinkKind.Jump, "walk-over" => LinkKind.WalkOver,
                var k => throw new JsonException($"Unknown correction link '{k}'.")
            };
            var from = Point(entry, "from");
            var to = Point(entry, "to");
            var both = Field(entry, "both");
            if (both.ValueKind is not (JsonValueKind.True or JsonValueKind.False) || from == to) throw new JsonException("Invalid link endpoints or direction.");
            if (type == LinkKind.Drop && (both.GetBoolean() || !ValidDropHeight(from, to)))
                throw new JsonException("A drop must be one-way and descend at most six yalms.");
            var hash = Fnv.Start();
            hash.Add(id);
            var link = new GroundLink(from, to, type, both.GetBoolean(), (uint)hash.Value | 0x80000000u);
            return new(id, kind, why, Box3.Empty.With(from).With(to), Link: link);
        }
        if (kind == FixKind.Note) return new(id, kind, why, Box3.Empty.With(Point(entry, "at")));
        var volume = Volume(entry);
        var factor = 1f;
        if (kind == FixKind.Cost && (!Field(entry, "factor", JsonValueKind.Number).TryGetSingle(out factor) || !(factor >= 1 && factor <= 10)))
            throw new JsonException("A cost factor must be between 1 and 10.");
        if (kind == FixKind.Suppress && String(entry, "what") != "link") throw new JsonException("Only links can be suppressed.");
        var bounds = volume.Bounds;
        if (kind == FixKind.Floor) bounds = new(new(bounds.Min.X, bounds.Max.Y, bounds.Min.Z), bounds.Max);
        return new(id, kind, why, bounds, volume, Factor: factor);
    }
}
