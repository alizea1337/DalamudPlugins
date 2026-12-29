using System.Globalization;
using System.Numerics;
using Lumina.Excel.Sheets;
using Provenance.Core.Logic.Nav.Links;

namespace NavLab;

/// <summary>
/// Builds the shipped table of zone lines (plugins/Provenance/Resources/borders.json): the ExitRange instances of the towns' and the open
/// world's layout files, each with the zone it leads to and the PopRange the character lands on there.
/// </summary>
public sealed class BordersCommand : ICommand
{
    /// <summary>The zones a trip walks across borders in: towns and the open world (TerritoryIntendedUse 0 and 1).</summary>
    private static readonly HashSet<uint> Uses = new() { 0, 1 };

    public string Name => "borders";

    public string Help => "borders [--out FILE] [--zone TERRITORY] [--list]\n"
        + "Builds borders.json (by default into the plugin's Resources) from the zones' layout files: every zone line (ExitRange, kind 1)\n"
        + "of a town or open-world zone that leads into another such zone, with the middle of its box and where it lands (the\n"
        + "destination's PopRange). Lines on festival layers, on layers the zone doesn't show, switched off, or with no landing are left\n"
        + "out. --list prints the lines of --zone instead of writing the table, and each box as a trip is given it, compared with the shipped table.";

    public int Run(string[] args, Bench bench)
    {
        var outAt = Array.IndexOf(args, "--out");
        var path = outAt >= 0 && outAt + 1 < args.Length ? args[outAt + 1] : Path.Combine(GroundBench.Resources(), "borders.json");
        var zone = GroundBench.Number(args, "--zone");
        var list = args.Contains("--list");
        var game = bench.Game;
        var sheet = game.GetExcelSheet<TerritoryType>()!;
        var walkable = sheet.Where(t => Uses.Contains(t.TerritoryIntendedUse.RowId) && t.Bg.ExtractText().Length > 0).Select(t => t.RowId).ToHashSet();
        var prefabs = new Dictionary<string, List<LayoutLayer>?>(StringComparer.Ordinal);
        var loaded = new Dictionary<uint, ZoneMarkers>();
        ZoneMarkers Load(uint t) => loaded.TryGetValue(t, out var z) ? z : loaded[t] = ZoneMarkers.Load(game, t, prefabs);

        var borders = new List<ZoneBorder>();
        var skipped = new Dictionary<string, int>();
        void Skip(string why) => skipped[why] = skipped.GetValueOrDefault(why) + 1;
        foreach (var territory in zone is { } one ? new List<uint> { (uint)one } : walkable.OrderBy(t => t).ToList())
        {
            var seen = new HashSet<(uint, int, int)>();
            foreach (var e in Load(territory).Exits)
            {
                if (list)
                    Console.WriteLine(FormattableString.Invariant($"{territory}: key {e.Exit.Key} kind {e.Exit.Kind} on {e.Exit.Enabled} to {e.Exit.To} landing {e.Exit.Landing} at {e.At.X:0.0},{e.At.Y:0.0},{e.At.Z:0.0} scale {e.Exit.Transform.Scale} shown {e.Shown} festival {e.Festival} layer {e.Layer}"));
                if (e.Exit.Kind != 1) { Skip("not a zone line"); continue; }
                if (e.Festival != 0) { Skip("festival layer"); continue; }
                if (!e.Shown) { Skip("layer not shown"); continue; }
                if (!e.Exit.Enabled) { Skip("switched off"); continue; }
                if (e.Exit.To == territory || !walkable.Contains(e.Exit.To)) { Skip("leads out of the towns and open world"); continue; }
                if (e.Exit.Landing == 0) { Skip("no landing"); continue; }
                var landing = Load(e.Exit.To).All.Where(m => m.Type == LayoutReader.PopRange && m.Key == e.Exit.Landing).OrderBy(m => m.Nested).Select(m => (Vector3?)m.At).FirstOrDefault();
                if (landing is not { } arrival) { Skip("landing not in the destination's layout"); continue; }
                if (!seen.Add((e.Exit.To, (int)MathF.Round(e.At.X), (int)MathF.Round(e.At.Z)))) { Skip("duplicate placement"); continue; }
                borders.Add(new ZoneBorder(territory, e.Exit.To, e.At, arrival));
            }
        }
        if (list)
        {
            foreach (var t in borders.Select(b => b.Territory).Distinct())
                foreach (var e in ZoneMarkers.ZoneExits(game, t))
                    Console.WriteLine(FormattableString.Invariant($"box in {t}: to {e.To} round {e.Space.Middle.X:0.0},{e.Space.Middle.Y:0.0},{e.Space.Middle.Z:0.0}, {e.Space.Size.X:0.0} x {e.Space.Size.Y:0.0} x {e.Space.Size.Z:0.0} yalms, {(e.Active ? "on" : "off")}, {(e.Listed ? "as the shipped table has it" : "not in the shipped table")}"));
            foreach (var b in borders) Console.WriteLine(FormattableString.Invariant($"kept: {b.Territory} -> {b.To} at {b.At.X:0.0},{b.At.Y:0.0},{b.At.Z:0.0}, lands at {b.Arrival.X:0.0},{b.Arrival.Y:0.0},{b.Arrival.Z:0.0}"));
            return 0;
        }
        var table = new ZoneBorders(borders);
        using (var file = File.Create(path))
            table.Write(file, "the zones' layout files (bg/.../level/*.lgb: ExitRange instances and the PopRange each lands on), towns and open world, read by navlab borders",
                DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Console.WriteLine($"{loaded.Count} territories read; {borders.Count} zone lines in {borders.Select(b => b.Territory).Distinct().Count()} territories; wrote {path}");
        foreach (var (why, count) in skipped.OrderByDescending(s => s.Value)) Console.WriteLine($"  left out, {why}: {count}");
        return 0;
    }
}
