using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Maps;
using Provenance.Core.UI.Theme;

namespace Provenance.Core.Game.Nav;

/// <summary>
/// "Show the path and map": the path of the trip under way (faded out over a second once the trip ends, at once with
/// reduced motion) and, unless "Also draw the mapped ground" is off, the ground map's polygons near the character (a
/// faint fill and their outlines; water in another colour), drawn into the game world behind every window. Cheap by design: only
/// the tiles round the character, only polygons within <see cref="Reach"/>, a cap on how many, each tile's polygons
/// copied once (again only when the tile is rebuilt). Lines are cut where they pass behind the camera. Hidden during
/// cutscenes and zone changes. Called from the window drawing (framework thread).
/// </summary>
internal sealed unsafe class MapOverlay
{
    /// <summary>Polygons further than this from the character (across) are not drawn.</summary>
    private const float Reach = 40f;
    private const int MostPolygons = 3000;
    /// <summary>Points closer to the camera's plane than this are cut off (in the projection's w: yalms in front).</summary>
    private const float Near = 0.1f;

    private readonly record struct Polygon(Vector3[] Corners, GroundFlags Flags, Vector3 Centre);

    private readonly Configuration config;
    private readonly NavMaps maps;
    private readonly Func<bool> tripRunning;
    private readonly PathFade fade = new();
    private readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    private readonly Dictionary<TileCoord, (GroundTile Tile, List<Polygon> Polygons)> cache = new();
    private readonly List<Vector2> clipped = new(16);
    private readonly List<(float Distance, Polygon Polygon)> candidates = new();
    private readonly List<Polygon> chosen = new();
    private Vector3 chosenAt = new(float.MaxValue);
    private uint territory;

    /// <param name="tripRunning">A trip of Provenance's own navigation is under way: its path is drawn.</param>
    public MapOverlay(Configuration config, NavMaps maps, Func<bool> tripRunning)
    {
        this.config = config;
        this.maps = maps;
        this.tripRunning = tripRunning;
    }

    public void Draw()
    {
        if (!config.Navigation.UseOwn || !config.Navigation.ShowPathAndMap) return;
        var c = Services.Condition;
        if (c[ConditionFlag.BetweenAreas] || c[ConditionFlag.BetweenAreas51] || c[ConditionFlag.WatchingCutscene] || c[ConditionFlag.OccupiedInCutSceneEvent]) return;
        if (Services.Objects.LocalPlayer is not { } me || maps.Ground is not { } ground) return;
        if (maps.Territory != territory)
        {
            cache.Clear();
            chosen.Clear();
            chosenAt = new Vector3(float.MaxValue);
            territory = maps.Territory;
        }

        var control = Control.Instance();
        var device = Device.Instance();
        if (control == null || device == null || device->Width == 0 || device->Height == 0) return;
        var view = *(Matrix4x4*)&control->ViewProjectionMatrix;
        var screen = new Vector2(device->Width, device->Height);
        var origin = ImGui.GetMainViewport().Pos;
        var draw = ImGui.GetBackgroundDrawList();

        var walkFill = Palette.U32(Palette.WithAlpha(Palette.Accent, 0.10f));
        var walkLine = Palette.U32(Palette.WithAlpha(Palette.Accent, 0.45f));
        var waterFill = Palette.U32(Palette.WithAlpha(Palette.Hex(0x7FB5FF), 0.12f));
        var waterLine = Palette.U32(Palette.WithAlpha(Palette.Hex(0x7FB5FF), 0.5f));

        if (config.Navigation.ShowMapGround)
        {
            foreach (var polygon in Chosen(ground, me.Position))
            {
                var water = (polygon.Flags & GroundFlags.Swim) != 0;
                if (Project(polygon.Corners, view, screen, origin, closed: true) < 3) continue;
                for (var i = 1; i + 1 < clipped.Count; i++) draw.AddTriangleFilled(clipped[0], clipped[i], clipped[i + 1], water ? waterFill : walkFill);
                for (var i = 0; i < clipped.Count; i++) draw.AddLine(clipped[i], clipped[(i + 1) % clipped.Count], water ? waterLine : walkLine, 1f);
            }
        }

        var alpha = fade.Alpha(tripRunning(), clock.Elapsed.TotalSeconds, config.Window.ReduceMotion);
        if (alpha > 0 && maps.LastPath is { } path && path.Points.Count > 1)
        {
            var colour = Palette.U32(Palette.WithAlpha(path.Flying ? Palette.Hex(0xF2B880) : Palette.Accent, alpha));
            var shadow = Palette.U32(new Vector4(0, 0, 0, 0.5f * alpha));
            Span<Vector3> leg = stackalloc Vector3[2];
            for (var i = 1; i < path.Points.Count; i++)
            {
                leg[0] = path.Points[i - 1] + new Vector3(0, 0.15f, 0);
                leg[1] = path.Points[i] + new Vector3(0, 0.15f, 0);
                if (Project(leg, view, screen, origin, closed: false) < 2) continue;
                draw.AddLine(clipped[0], clipped[1], shadow, 5f);
                draw.AddLine(clipped[0], clipped[1], colour, 3f);
            }
            foreach (var point in path.Points)
            {
                var clip = Vector4.Transform(new Vector4(point + new Vector3(0, 0.15f, 0), 1), view);
                if (clip.W < Near) continue;
                draw.AddCircleFilled(ToScreen(clip, screen, origin), 4f, colour);
            }
        }
    }

    /// <summary>
    /// The polygons to draw: those within <see cref="Reach"/> of the character, nearest first, at most
    /// <see cref="MostPolygons"/>. Chosen again only when the character has moved a yalm or a tile round it changed;
    /// tiles out of reach leave the cache.
    /// </summary>
    private List<Polygon> Chosen(GroundMap ground, Vector3 here)
    {
        var settings = ground.Settings;
        var centre = settings.TileOf(here);
        var reachTiles = (int)MathF.Ceiling(Reach / settings.TileSize);
        var changed = Vector3.DistanceSquared(here, chosenAt) > 1f;
        for (var z = centre.Z - reachTiles; z <= centre.Z + reachTiles; z++)
            for (var x = centre.X - reachTiles; x <= centre.X + reachTiles; x++)
                changed |= Refresh(ground, new TileCoord(x, z));
        if (!changed) return chosen;
        foreach (var far in cache.Keys.Where(k => Math.Abs(k.X - centre.X) > reachTiles || Math.Abs(k.Z - centre.Z) > reachTiles).ToList()) cache.Remove(far);

        chosenAt = here;
        candidates.Clear();
        foreach (var (_, polygons) in cache.Values)
            foreach (var polygon in polygons)
            {
                var d = polygon.Centre - here;
                var flat = d.X * d.X + d.Z * d.Z;
                if (flat <= Reach * Reach) candidates.Add((flat, polygon));
            }
        candidates.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        chosen.Clear();
        for (var i = 0; i < candidates.Count && i < MostPolygons; i++) chosen.Add(candidates[i].Polygon);
        return chosen;
    }

    /// <summary>Copies a tile's polygons once per built tile; true when what the cache holds for it changed.</summary>
    private bool Refresh(GroundMap ground, TileCoord coord)
    {
        var tile = ground.Tile(coord);
        if (tile == null || tile.IsEmpty) return cache.Remove(coord);
        if (cache.TryGetValue(coord, out var known) && ReferenceEquals(known.Tile, tile)) return false;
        var list = new List<Polygon>(tile.PolygonCount);
        tile.Polygons((corners, flags) =>
        {
            var copy = corners.ToArray();
            var sum = Vector3.Zero;
            foreach (var p in copy) sum += p;
            list.Add(new Polygon(copy, flags, sum / copy.Length));
        });
        cache[coord] = (tile, list);
        return true;
    }

    /// <summary>
    /// Puts the corners on the screen into <see cref="clipped"/>, cut at the plane just in front of the camera (a
    /// polygon by its closed outline, a leg as one segment); returns how many points there are.
    /// </summary>
    private int Project(ReadOnlySpan<Vector3> corners, in Matrix4x4 view, Vector2 screen, Vector2 origin, bool closed)
    {
        clipped.Clear();
        var n = corners.Length;
        var edges = closed ? n : n - 1;
        Span<Vector4> clip = stackalloc Vector4[n];
        for (var i = 0; i < n; i++) clip[i] = Vector4.Transform(new Vector4(corners[i], 1), view);
        if (!closed)
        {
            var a = clip[0];
            var b = clip[1];
            if (a.W < Near && b.W < Near) return 0;
            if (a.W < Near) a = Vector4.Lerp(a, b, (Near - a.W) / (b.W - a.W));
            else if (b.W < Near) b = Vector4.Lerp(b, a, (Near - b.W) / (a.W - b.W));
            clipped.Add(ToScreen(a, screen, origin));
            clipped.Add(ToScreen(b, screen, origin));
            return 2;
        }
        // Sutherland-Hodgman against the one plane w = Near.
        for (var i = 0; i < edges; i++)
        {
            var a = clip[i];
            var b = clip[(i + 1) % n];
            var aIn = a.W >= Near;
            var bIn = b.W >= Near;
            if (aIn) clipped.Add(ToScreen(a, screen, origin));
            if (aIn != bIn) clipped.Add(ToScreen(Vector4.Lerp(a, b, (Near - a.W) / (b.W - a.W)), screen, origin));
        }
        return clipped.Count;
    }

    /// <summary>As Dalamud's own world-to-screen: the projection's x and y over w, to the game's screen.</summary>
    private static Vector2 ToScreen(Vector4 clip, Vector2 screen, Vector2 origin)
        => new(0.5f * screen.X * (clip.X / clip.W + 1f) + origin.X, 0.5f * screen.Y * (1f - clip.Y / clip.W) + origin.Y);
}
