using System.Numerics;
using Lumina.Excel.Sheets;
using Provenance.Modules.Sightseeing.Logic;

namespace NavLab;

/// <summary>
/// Reads each vista's trigger volume offline: the Adventure row's Level row id is the key of an event range in the zone's
/// layout files. The plugin never reads layout files in game, so it ships this table.
/// </summary>
public sealed class VistaTableCommand : ICommand
{
    public string Name => "vistatable";
    public string Help => "vistatable build|check [--out FILE]\nBuild or verify the shipped Sightseeing volume table (vista-spots.json) against the installed game.";

    public int Run(string[] args, Bench bench)
    {
        if (args.Length == 0 || args[0] is not ("build" or "check") || !(args.Length == 1 || args is [_, "--out", _])) throw new BenchException(Help);
        var destination = args.Length == 3 ? args[2] : Path.Combine(GroundBench.Resources(), "vista-spots.json");
        var levels = bench.Game.GetExcelSheet<Level>()!;
        var zones = bench.Game.GetExcelSheet<TerritoryType>()!;
        var wanted = new Dictionary<uint, List<(uint Adventure, uint Level)>>();
        var total = 0;
        foreach (var row in bench.Game.GetExcelSheet<Adventure>()!)
        {
            if (row.Level.RowId == 0 || levels.GetRowOrDefault(row.Level.RowId) is not { } level || level.Territory.RowId == 0) continue;
            total++;
            if (!wanted.TryGetValue(level.Territory.RowId, out var list)) wanted[level.Territory.RowId] = list = new();
            list.Add((row.RowId, row.Level.RowId));
        }

        var table = new Dictionary<uint, VistaVolume>();
        var shapes = new Dictionary<int, int>();
        var missing = new List<string>();
        var outside = new List<string>();
        var turned = 0;
        foreach (var (territory, vistas) in wanted.OrderBy(w => w.Key))
        {
            var ranges = new Dictionary<uint, (int Shape, LayoutTransform Transform)>();
            if (zones.GetRowOrDefault(territory)?.Bg.ExtractText() is { Length: > 0 } bg && bg.LastIndexOf("/level/", StringComparison.Ordinal) is var at and > 0)
            {
                foreach (var name in new[] { "planlive", "planevent", "planner", "planmap", "bg" })
                {
                    var path = $"bg/{bg[..at]}/level/{name}.lgb";
                    if (!bench.Game.FileExists(path) || bench.Game.GetFile(path)?.Data is not { } data) continue;
                    List<LayoutLayer> layers;
                    try { layers = LayoutReader.Lgb(data, path); }
                    catch (InvalidDataException) { continue; }
                    foreach (var layer in layers)
                    foreach (var r in layer.EventRanges)
                        ranges.TryAdd(r.Key, (r.Shape, r.Transform));
                }
            }
            foreach (var (adventure, levelId) in vistas)
            {
                if (!ranges.TryGetValue(levelId, out var r) || r.Shape is not (1 or 3))
                {
                    missing.Add($"{adventure} (level {levelId}, zone {territory}{(ranges.ContainsKey(levelId) ? $", shape {r.Shape}" : "")})");
                    continue;
                }
                shapes[r.Shape] = shapes.GetValueOrDefault(r.Shape) + 1;
                var t = r.Transform;
                // The plugin turns a volume about the vertical only: read the yaw from the whole rotation (a yaw may be stored as
                // X = Z = pi), and refuse a tilted one rather than ship it wrong.
                var m = t.MatrixIn(LayoutTransform.Order);
                var up = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, m));
                if (MathF.Abs(up.Y) < 0.999f) throw new BenchException($"Vista {adventure}: its volume is tilted ({t.Rotation}); the plugin can't use it.");
                var side = Vector3.TransformNormal(Vector3.UnitX, m);
                var yaw = MathF.Atan2(-side.Z, side.X);
                var volume = new VistaVolume(t.Translation, new Vector3(MathF.Abs(t.Scale.X), MathF.Abs(t.Scale.Y), MathF.Abs(t.Scale.Z)), yaw, r.Shape == 3);
                if (MathF.Abs(MathF.IEEERemainder(yaw - t.Rotation.Y, 2 * MathF.PI)) > 0.001f) turned++;
                table[adventure] = volume;
                if (levels.GetRowOrDefault(levelId) is { } lv && !volume.Contains(new Vector3(lv.X, lv.Y, lv.Z)))
                    outside.Add($"{adventure} (level point {volume.HorizontalMargin(new Vector3(lv.X, lv.Y, lv.Z)):0.00} across, {volume.VerticalMargin(new Vector3(lv.X, lv.Y, lv.Z)):0.00} up)");
            }
        }

        var text = VistaVolumes.Write(table);
        if (args[0] == "build") File.WriteAllText(destination, text);
        else if (!File.Exists(destination) || File.ReadAllText(destination).ReplaceLineEndings("\n") != text)
            throw new BenchException($"The shipped table differs from the installed game. Rebuild it with navlab vistatable build. File: {destination}");
        Console.WriteLine($"{args[0]}: {table.Count} of {total} vistas have a volume ({shapes.GetValueOrDefault(1)} boxes, {shapes.GetValueOrDefault(3)} cylinders).");
        foreach (var m in missing) Console.WriteLine("  no volume: " + m);
        Console.WriteLine($"{outside.Count} Level points lie outside their volume; {turned} yaws were read from a rotation stored about X and Z.");
        foreach (var o in outside) Console.WriteLine("  outside: " + o);
        return 0;
    }
}
