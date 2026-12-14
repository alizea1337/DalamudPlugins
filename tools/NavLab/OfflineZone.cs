using System.Diagnostics;
using System.Numerics;
using Lumina;
using Lumina.Excel.Sheets;
using Provenance.Core.Logic.Nav;

namespace NavLab;

/// <summary>
/// What of a zone's files goes into the scene. The defaults give the zone as a player finds it on an ordinary day,
/// as far as the files can tell: no seasonal decoration, nothing the game switches on only at times, and of a zone
/// that is built up in stages only what all stages share.
/// </summary>
public sealed record ZoneOptions
{
    /// <summary>Also the layers of seasonal events (all of them at once, which the game never shows).</summary>
    public bool Festivals { get; init; }

    /// <summary>
    /// Also the invisible colliders the game switches on and off as it runs: those that start switched off, and
    /// those whose material marks them as switched (<see cref="Surfaces.Switched"/>) without being a zone wall.
    /// </summary>
    public bool Conditional { get; init; }

    /// <summary>Also the layers meant for other territories or duties that show the same background.</summary>
    public bool AllVariants { get; init; }

    /// <summary>
    /// Also the collision of the zone's event objects (their prefab from the EObj sheet). The game shows most of them only
    /// at some stage of a quest or at some time, so they are left out unless asked for; in game the live colliders hold
    /// the ones that are there.
    /// </summary>
    public bool EventObjects { get; init; }

    /// <summary>
    /// The active stage key from <c>navlab layout</c>. A key belonging to this territory selects its variant
    /// (as in Elysion). A stage with no territory adds layers to the territory's base (as in Cosmic Exploration).
    /// </summary>
    public uint? Stage { get; init; }

    /// <summary>Use the first stage named by the layout when no stage was requested.</summary>
    public bool FirstStage { get; init; }

    /// <summary>The order the three turns of a placement are applied in; only <c>navlab layout --check</c> tries others.</summary>
    public string TurnOrder { get; init; } = LayoutTransform.Order;
}

/// <summary>What the loader read and what it left out, for the report of <c>navlab scene</c>.</summary>
public sealed class ZoneCounts
{
    public int LayoutFiles, Layers, LayoutInstances;
    public int TerrainPieces;
    public long TerrainTriangles;
    public int PartMeshes, PartMeshesNested, PartShapes, PartShapesNested;
    public int Invisible, InvisibleNested;
    public int Prefabs, PrefabsNested, PrefabFiles;
    public int FestivalLayers, FestivalColliders, VariantLayers, VariantColliders, SwitchedOff, Switched, OtherLayer;
    public int Mirrored;
    public int EventObjects, EventObjectPrefabs;
    public long CollisionBytes, LayoutBytes;
    public readonly SortedDictionary<LayoutShape, int> InvisibleByShape = new();
    public readonly SortedDictionary<LayoutShape, int> PartsByShape = new();
    /// <summary>The materials of the invisible colliders that are marked as switched, and how many carry each.</summary>
    public readonly SortedDictionary<ulong, int> SwitchedMaterials = new();
}

/// <summary>
/// A zone put together from the game's files alone, for the bench: the ground (<c>list.pcb</c> and its
/// <c>trNNNN.pcb</c> pieces) and everything the zone's layout files place that has collision (visible parts with a
/// mesh or a simple shape, invisible colliders of every shape, prefabs inside prefabs to any depth). The plugin
/// itself will take the list of objects from the running game instead; this reader exists so that maps can be built
/// and measured for any zone without going there.
/// </summary>
public sealed class OfflineZone
{
    /// <summary>The game nests prefabs four deep at most; this only stops a file that names itself.</summary>
    private const int DeepestPrefab = 16;

    private readonly GameData game;
    private readonly ZoneOptions options;
    private readonly ZoneScene.Builder builder = new();
    private readonly Dictionary<string, int> meshes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<LayoutLayer>?> prefabs = new(StringComparer.Ordinal);
    private readonly List<string> meshNames = new();
    private readonly List<int> meshTriangles = new();
    private readonly List<string> notes = new();
    private readonly List<Vector3> aetherytes = new();
    private readonly HashSet<string> missing = new(StringComparer.Ordinal);
    private uint? stage;

    private OfflineZone(GameData game, ZoneInfo zone, ZoneOptions options)
    {
        this.game = game;
        this.options = options;
        Zone = zone;
    }

    public ZoneInfo Zone { get; }
    public ZoneScene Scene { get; private set; } = null!;
    public ZoneCounts Counts { get; } = new();

    /// <summary>What each mesh of the scene is: its file, or the simple shape. In step with <see cref="ZoneScene.Meshes"/>.</summary>
    public IReadOnlyList<string> MeshNames => meshNames;

    /// <summary>The aetherytes placed in the loaded layers, including those inside prefabs.</summary>
    public IReadOnlyList<Vector3> Aetherytes => aetherytes;

    /// <summary>Things that were not as expected (a file that is named but missing, a broken file).</summary>
    public IReadOnlyList<string> Notes => notes;

    /// <summary>The variant of the background this territory shows (its layer filter key), 0 when the zone names none.</summary>
    public uint Variant { get; private set; }

    /// <summary>The zone's layout files, as its <c>.lvb</c> names them.</summary>
    public ZoneFiles Files { get; private set; } = new();

    /// <summary>Every layer of every layout file, also the ones left out of the scene.</summary>
    public List<(string File, LayoutLayer Layer)> Layers { get; } = new();

    public TimeSpan LoadTime { get; private set; }

    public static OfflineZone Load(GameData game, uint territory, ZoneOptions? options = null)
    {
        if (game.GetExcelSheet<TerritoryType>()!.GetRowOrDefault(territory) is not { } row || row.Bg.ExtractText() is not { Length: > 0 } bg)
            throw new BenchException($"Territory {territory} doesn't exist or has no background.");
        var zone = new OfflineZone(game, new ZoneInfo(row.RowId, row.PlaceName.ValueNullable?.Name.ExtractText() ?? "", row.TerritoryIntendedUse.RowId, bg), options ?? new ZoneOptions());
        var watch = Stopwatch.StartNew();
        zone.Read();
        zone.Scene = zone.builder.Build();
        zone.LoadTime = watch.Elapsed;
        return zone;
    }

    private void Read()
    {
        var bg = Zone.Bg;
        var level = bg.LastIndexOf("/level/", StringComparison.Ordinal);
        if (level < 0) throw new BenchException($"Territory {Zone.Territory} has an unusual background path ({bg}).");
        var folder = "bg/" + bg[..level];

        // The .lvb names the zone's real files; without one, fall back on the names every zone uses.
        ZoneFiles? named = null;
        if (File("bg/" + bg + ".lvb", layout: true) is { } lvb)
        {
            try
            {
                named = LayoutReader.Lvb(lvb, bg + ".lvb");
            }
            catch (InvalidDataException e)
            {
                notes.Add(e.Message);
            }
        }
        if (named != null) Files = named;
        else
        {
            Files.TerrainFolder = folder;
            foreach (var name in new[] { "bg", "planmap", "planevent", "planlive", "planner", "vfx", "sound" }) Files.Layouts.Add($"{folder}/level/{name}.lgb");
            notes.Add("no usable .lvb: the usual seven layout files were tried");
        }
        var territoryVariants = Files.Variants.Where(v => v.Territory == Zone.Territory);
        Variant = territoryVariants.OrderBy(v => v.Duty).Select(v => v.Key).FirstOrDefault();
        if (options.Stage is { } key && territoryVariants.Any(v => v.Key == key))
            Variant = key;
        else if (options.Stage is { } overlay)
            stage = overlay;
        else if (options.FirstStage)
            stage = Files.Variants.Where(v => v.Territory == 0).Select(v => (uint?)v.Key).FirstOrDefault();

        Terrain(Files.TerrainFolder.Length > 0 ? Files.TerrainFolder : folder);

        if (Files.OwnLayers.Count > 0) Add(bg + ".lvb", Files.OwnLayers);
        foreach (var path in Files.Layouts)
        {
            if (File(path, layout: true) is not { } data) continue;
            try
            {
                Add(path, LayoutReader.Lgb(data, path));
            }
            catch (InvalidDataException e)
            {
                notes.Add(e.Message);
            }
        }
    }

    private void Terrain(string folder)
    {
        if (File(folder + "/collision/list.pcb", layout: false) is not { } list) return;
        TerrainList pieces;
        try
        {
            pieces = PcbReader.ReadList(list);
        }
        catch (PcbFormatException e)
        {
            notes.Add($"{folder}/collision/list.pcb: {e.Message}");
            return;
        }
        foreach (var piece in pieces.Pieces)
        {
            if (Mesh($"{folder}/collision/{piece.FileName}") is not { } mesh) continue;
            builder.Place(mesh, Matrix4x4.Identity, origin: ColliderOrigin.Terrain);
            Counts.TerrainPieces++;
            Counts.TerrainTriangles += meshTriangles[mesh];
        }
    }

    /// <summary>Why a layer is not part of the ordinary zone.</summary>
    private enum Apart : byte { No, Festival, Variant }

    private void Add(string file, List<LayoutLayer> layers)
    {
        Counts.LayoutFiles++;
        foreach (var layer in layers)
        {
            Layers.Add((file, layer));
            Counts.Layers++;
            Counts.LayoutInstances += layer.Instances;
            Walk(layer, Matrix4x4.Identity, 0, 0, 0, Apart.No, null);
        }
    }

    /// <summary>
    /// Places what a layer holds. <paramref name="root"/> and <paramref name="sub"/> name the prefab the layer is
    /// inside (0 at the top): the key of the top prefab and the sub-number of the prefab itself.
    /// <paramref name="above"/> is set when a layer further up already stands apart.
    /// </summary>
    private void Walk(LayoutLayer layer, in Matrix4x4 parent, int depth, uint root, uint sub, Apart above, HashSet<string>? chain)
    {
        var apart = above;
        if (apart == Apart.No)
        {
            apart = layer.Festival != 0 ? Apart.Festival : Shown(layer) ? Apart.No : Apart.Variant;
            if (depth == 0 && apart == Apart.Festival) Counts.FestivalLayers++;
            if (depth == 0 && apart == Apart.Variant) Counts.VariantLayers++;
        }

        if (Included(apart))
        {
            foreach (var marker in layer.Markers)
            {
                if (marker.Type != LayoutReader.Aetheryte) continue;
                var at = Vector3.Transform(marker.Transform.Translation, parent);
                if (float.IsFinite(at.X + at.Y + at.Z) && !aetherytes.Contains(at)) aetherytes.Add(at);
            }
        }

        foreach (var item in layer.Items)
        {
            // The game names an instance inside a prefab by the top prefab's key and a sub-number: one byte per level
            // of nesting, the highest byte for the first level (so FFXIVClientStructs notes). What the byte holds is
            // not written down; the bench takes the instance's place in its prefab, counted from 1. Unchecked against
            // the running game, so keys of nested instances may not match what the game reports.
            var ownSub = depth is 0 or > 4 ? sub : sub | (uint)Math.Min(item.Index + 1, 255) << 8 * (4 - depth);
            var key = depth == 0 ? item.Key : (ulong)ownSub << 32 | root;

            if (item.Type == LayoutReader.SharedGroup)
            {
                if (depth == 0) Counts.Prefabs++;
                else Counts.PrefabsNested++;
                if (item.Path.Length == 0 || depth >= DeepestPrefab || chain?.Contains(item.Path) == true) continue;
                if (Prefab(item.Path) is not { } inner) continue;
                var below = chain == null ? new HashSet<string>(StringComparer.Ordinal) : new HashSet<string>(chain, StringComparer.Ordinal);
                below.Add(item.Path);
                var world = item.Transform.MatrixIn(options.TurnOrder) * parent;
                foreach (var innerLayer in inner) Walk(innerLayer, world, depth + 1, depth == 0 ? item.Key : root, ownSub, apart, below);
            }
            else if (item.Shape != LayoutShape.None) Place(item, parent, key, depth, apart);
        }

        if (options.EventObjects && depth < DeepestPrefab)
            foreach (var marker in layer.Markers)
            {
                // Placed like a prefab of its own: the parts inside are keyed by the event object's instance key.
                if (marker.Type != LayoutReader.EventObject) continue;
                Counts.EventObjects++;
                if (EventObjectPrefab(marker.BaseId) is not { } path || chain?.Contains(path) == true || Prefab(path) is not { } inner) continue;
                Counts.EventObjectPrefabs++;
                var below = chain == null ? new HashSet<string>(StringComparer.Ordinal) : new HashSet<string>(chain, StringComparer.Ordinal);
                below.Add(path);
                var world = marker.Transform.MatrixIn(options.TurnOrder) * parent;
                foreach (var innerLayer in inner) Walk(innerLayer, world, depth + 1, depth == 0 ? marker.Key : root, sub, apart, below);
            }
    }

    /// <summary>The layer belongs to the zone as loaded: to the territory's own variant or to the stage that was asked for.</summary>
    public bool Shown(LayoutLayer layer) => stage is { } selected ? layer.ShownFor(Variant, selected) : layer.ShownFor(Variant);

    private bool Included(Apart apart) => apart switch
    {
        Apart.Festival => options.Festivals,
        Apart.Variant => options.AllVariants,
        _ => true,
    };

    private void Place(LayoutItem item, in Matrix4x4 parent, ulong key, int depth, Apart apart)
    {
        var invisible = item.Type == LayoutReader.CollisionBox;
        if (apart == Apart.Festival) Counts.FestivalColliders++;
        if (apart == Apart.Variant) Counts.VariantColliders++;
        if (!Included(apart)) return;
        if (invisible)
        {
            if (item.OtherLayer) Counts.OtherLayer++;
            if (!item.ActiveByDefault)
            {
                Counts.SwitchedOff++;
                if (!options.Conditional) return;
            }
            else if (Surfaces.IsSwitched(item.MaterialId))
            {
                Counts.Switched++;
                Counts.SwitchedMaterials[item.MaterialId] = Counts.SwitchedMaterials.GetValueOrDefault(item.MaterialId) + 1;
                if (!options.Conditional) return;
            }
        }

        int mesh;
        ulong mask;
        if (item.Shape == LayoutShape.Mesh)
        {
            if (item.Path.Length == 0 || Mesh(item.Path) is not { } found) return;
            mesh = found;
            mask = item.MaterialMask;
        }
        else
        {
            mesh = Shape(item.Shape);
            // A simple shape has no materials of its own: the game uses the placement's and ignores the mask.
            mask = ulong.MaxValue;
        }

        var place = LocalCollider(item, options.TurnOrder) * parent;
        builder.Place(mesh, place, key, item.MaterialId, mask, invisible ? ColliderOrigin.Invisible : ColliderOrigin.Part);
        if (place.GetDeterminant() < 0) Counts.Mirrored++;
        if (invisible)
        {
            if (depth == 0) Counts.Invisible++;
            else Counts.InvisibleNested++;
            Counts.InvisibleByShape[item.Shape] = Counts.InvisibleByShape.GetValueOrDefault(item.Shape) + 1;
        }
        else
        {
            if (item.Shape == LayoutShape.Mesh)
            {
                if (depth == 0) Counts.PartMeshes++;
                else Counts.PartMeshesNested++;
            }
            else if (depth == 0) Counts.PartShapes++;
            else Counts.PartShapesNested++;
            Counts.PartsByShape[item.Shape] = Counts.PartsByShape.GetValueOrDefault(item.Shape) + 1;
        }
    }

    /// <summary>Where a collider sits in its enclosing group, for a zone and for a yard object's prefab.</summary>
    internal static Matrix4x4 LocalCollider(LayoutItem item, string turnOrder)
    {
        if (item.Shape == LayoutShape.Mesh) return item.Transform.MatrixIn(turnOrder);
        if (item.Type == LayoutReader.CollisionBox)
            return (item.Transform with { Scale = LayoutShapes.Round(Piece(item.Shape), item.Transform.Scale) }).MatrixIn(turnOrder);
        var own = item.ShapeTransform;
        return LayoutShapes.OnPart(Piece(item.Shape), item.ShapeBounds, own.Scale, (own with { Scale = Vector3.One }).MatrixIn(turnOrder))
            * item.Transform.MatrixIn(turnOrder);
    }

    internal static PieceShape Piece(LayoutShape shape) => shape switch
    {
        LayoutShape.Box => PieceShape.Box,
        LayoutShape.Sphere => PieceShape.Sphere,
        LayoutShape.Cylinder => PieceShape.Cylinder,
        LayoutShape.Plane => PieceShape.Plane,
        LayoutShape.PlaneTwoSided => PieceShape.PlaneTwoSided,
        _ => PieceShape.Mesh,
    };

    /// <summary>The prefab an event object is drawn and collides with, from the EObj and ExportedSG sheets.</summary>
    private string? EventObjectPrefab(uint id)
    {
        if (game.GetExcelSheet<EObj>()?.GetRowOrDefault(id) is not { } row) return null;
        var path = row.SgbPath.ValueNullable?.SgbPath.ExtractText();
        return string.IsNullOrEmpty(path) ? null : path;
    }

    private List<LayoutLayer>? Prefab(string path)
    {
        if (prefabs.TryGetValue(path, out var known)) return known;
        List<LayoutLayer>? layers = null;
        if (File(path, layout: true) is { } data)
        {
            try
            {
                layers = LayoutReader.Sgb(data, path);
                Counts.PrefabFiles++;
            }
            catch (InvalidDataException e)
            {
                notes.Add(e.Message);
            }
        }
        return prefabs[path] = layers;
    }

    private int Shape(LayoutShape shape)
    {
        var name = "(" + shape.ToString().ToLowerInvariant() + ")";
        if (meshes.TryGetValue(name, out var known)) return known;
        return meshes[name] = Keep(name, shape switch
        {
            LayoutShape.Box => UnitShapes.Box,
            LayoutShape.Sphere => UnitShapes.Sphere,
            LayoutShape.Cylinder => UnitShapes.Cylinder,
            LayoutShape.Plane => UnitShapes.Plane,
            _ => UnitShapes.PlaneTwoSided,
        });
    }

    /// <summary>One mesh per file however often the zone places it; null when the file is missing or broken (noted once).</summary>
    private int? Mesh(string path)
    {
        if (meshes.TryGetValue(path, out var known)) return known < 0 ? null : known;
        var index = -1;
        if (File(path, layout: false) is { } data)
        {
            try
            {
                index = Keep(path, PcbReader.Read(data));
            }
            catch (PcbFormatException e)
            {
                notes.Add($"{path}: {e.Message}");
            }
        }
        meshes[path] = index;
        return index < 0 ? null : index;
    }

    private int Keep(string name, ColliderMesh mesh)
    {
        meshNames.Add(name);
        meshTriangles.Add(mesh.TriangleCount);
        return builder.Mesh(mesh);
    }

    private byte[]? File(string path, bool layout)
    {
        var file = game.FileExists(path) ? game.GetFile(path) : null;
        if (file == null)
        {
            if (missing.Add(path)) notes.Add("missing: " + path);
            return null;
        }
        if (layout) Counts.LayoutBytes += file.Data.Length;
        else Counts.CollisionBytes += file.Data.Length;
        return file.Data;
    }
}
