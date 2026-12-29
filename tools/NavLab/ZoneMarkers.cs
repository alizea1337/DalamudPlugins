using System.Numerics;
using Lumina;
using Lumina.Excel.Sheets;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Links;

namespace NavLab;

/// <summary>A marker of a zone where it stands in the world (prefabs walked into, their transforms composed).</summary>
/// <param name="Key">The instance's key in its file (for a marker inside a prefab, the key within the prefab).</param>
/// <param name="Nested">Inside a prefab.</param>
/// <param name="Shown">Its layer is shown for the territory's own variant (a stage or a duty's copy may show others).</param>
/// <param name="Festival">The festival its layer belongs to (0: none; festival layers are read only when asked for).</param>
public readonly record struct PlacedMarker(byte Type, uint Key, uint BaseId, Vector3 At, bool Nested, bool Shown, string Layer, ushort Festival = 0);

/// <summary>A zone line where its box stands in the world (<paramref name="World"/>: the box's unit cube to the world).</summary>
public readonly record struct PlacedExit(LayoutExit Exit, Matrix4x4 World, bool Nested, bool Shown, string Layer, ushort Festival = 0)
{
    public Vector3 At => World.Translation;

    /// <summary>As the game's memory names it (<c>RangeReader</c>).</summary>
    public ZoneExit Live => new(Exit.Kind, Exit.To, new TriggerRange(Exit.Shape switch { 2 => PieceShape.Sphere, 3 => PieceShape.Cylinder, _ => PieceShape.Box }, World), Exit.Enabled);
}

/// <summary>
/// The markers of a territory's layout files (NPCs, event objects, aetherytes, the spots warps land on), with prefabs
/// walked into to any depth, for the links table. Festival layers are left out (a festival's NPCs come and go with
/// it); layers of other variants are kept with <see cref="PlacedMarker.Shown"/> false (a Cosmic stage's).
/// </summary>
public sealed class ZoneMarkers
{
    private const int DeepestPrefab = 16;

    private readonly GameData game;
    private readonly Dictionary<string, List<LayoutLayer>?> prefabs;
    private uint variant;
    private bool festivals;

    public List<PlacedMarker> All { get; } = new();

    /// <summary>The zone lines, where their boxes stand in the world.</summary>
    public List<PlacedExit> Exits { get; } = new();

    private ZoneMarkers(GameData game, Dictionary<string, List<LayoutLayer>?> prefabs)
    {
        this.game = game;
        this.prefabs = prefabs;
    }

    /// <param name="prefabs">Prefabs already read, shared between zones (many zones place the same ones).</param>
    /// <param name="festivals">Read festival layers too, each marker naming its festival.</param>
    public static ZoneMarkers Load(GameData game, uint territory, Dictionary<string, List<LayoutLayer>?> prefabs, bool festivals = false)
    {
        var zone = new ZoneMarkers(game, prefabs) { festivals = festivals };
        if (game.GetExcelSheet<TerritoryType>()!.GetRowOrDefault(territory) is not { } row || row.Bg.ExtractText() is not { Length: > 0 } bg) return zone;
        var level = bg.LastIndexOf("/level/", StringComparison.Ordinal);
        if (level < 0) return zone;
        ZoneFiles files;
        try
        {
            files = zone.File("bg/" + bg + ".lvb") is { } lvb ? LayoutReader.Lvb(lvb, bg) : Fallback("bg/" + bg[..level]);
        }
        catch (InvalidDataException)
        {
            files = Fallback("bg/" + bg[..level]);
        }
        zone.variant = files.Variants.Where(v => v.Territory == territory).OrderBy(v => v.Duty).Select(v => v.Key).FirstOrDefault();
        foreach (var layer in files.OwnLayers) zone.Walk(layer, Matrix4x4.Identity, 0, true, null);
        foreach (var path in files.Layouts)
        {
            if (zone.File(path) is not { } data) continue;
            List<LayoutLayer> layers;
            try { layers = LayoutReader.Lgb(data, path); }
            catch (InvalidDataException) { continue; }
            foreach (var layer in layers) zone.Walk(layer, Matrix4x4.Identity, 0, true, null);
        }
        return zone;
    }

    /// <summary>The zone's exits as a trip in it is given them: those shown outside of festivals, compared with the shipped table of zone lines.</summary>
    public static List<ZoneExit> ZoneExits(GameData game, uint territory)
    {
        using var table = System.IO.File.OpenRead(Path.Combine(GroundBench.Resources(), "borders.json"));
        return ZoneExit.Compared(Load(game, territory, new(StringComparer.Ordinal)).Exits.Where(e => e.Shown && e.Festival == 0).Select(e => e.Live), territory, ZoneBorders.Read(table));
    }

    private static ZoneFiles Fallback(string folder)
    {
        var files = new ZoneFiles { TerrainFolder = folder };
        foreach (var name in new[] { "bg", "planmap", "planevent", "planlive", "planner" }) files.Layouts.Add($"{folder}/level/{name}.lgb");
        return files;
    }

    private void Walk(LayoutLayer layer, in Matrix4x4 parent, int depth, bool shownAbove, HashSet<string>? chain, ushort festivalAbove = 0)
    {
        if (layer.Festival != 0 && !festivals) return;
        var festival = layer.Festival != 0 ? layer.Festival : festivalAbove;
        var shown = shownAbove && layer.ShownFor(variant);
        foreach (var e in layer.ExitRanges)
            Exits.Add(new PlacedExit(e, e.Transform.Matrix * parent, depth > 0, shown, layer.Name, festival));
        foreach (var m in layer.Markers)
            All.Add(new PlacedMarker(m.Type, m.Key, m.BaseId, Vector3.Transform(m.Transform.Translation, parent), depth > 0, shown, layer.Name, festival));
        foreach (var item in layer.Items)
        {
            if (item.Type != LayoutReader.SharedGroup || item.Path.Length == 0 || depth >= DeepestPrefab || chain?.Contains(item.Path) == true) continue;
            if (Prefab(item.Path) is not { } inner) continue;
            var below = chain == null ? new HashSet<string>(StringComparer.Ordinal) : new HashSet<string>(chain, StringComparer.Ordinal);
            below.Add(item.Path);
            var world = item.Transform.Matrix * parent;
            foreach (var innerLayer in inner) Walk(innerLayer, world, depth + 1, shown, below, festival);
        }
    }

    private List<LayoutLayer>? Prefab(string path)
    {
        if (prefabs.TryGetValue(path, out var known)) return known;
        List<LayoutLayer>? layers = null;
        if (File(path) is { } data)
        {
            try { layers = LayoutReader.Sgb(data, path); }
            catch (InvalidDataException) { }
        }
        return prefabs[path] = layers;
    }

    private byte[]? File(string path) => game.FileExists(path) ? game.GetFile(path)?.Data : null;
}
