using Provenance.Core.Logic.Nav.Links;

namespace NavLab;

/// <summary>Builds the shipped table of the zones' own links (plugins/Provenance/Resources/links.json).</summary>
public sealed class LinkTableCommand : ICommand
{
    public string Name => "linktable";

    public string Help => "linktable [--out FILE] [--zone TERRITORY]\n"
        + "Builds links.json (by default into the plugin's Resources) from the sheets and the zones' layout files: every warp\n"
        + "within a zone a player walks in (lifts, ferries, interiors, teleporters, Oizys's elevators) with its question for the\n"
        + "Yes/No, and the towns' aethernets, the housing districts' aethernets and the cosmoliners as networks of stops.\n"
        + "Quest-only warp NPCs and festival layers are left out; warps into buildings are marked \"only when the goal is inside\".";

    public int Run(string[] args, Bench bench)
    {
        var outAt = Array.IndexOf(args, "--out");
        var path = outAt >= 0 && outAt + 1 < args.Length ? args[outAt + 1] : Path.Combine(GroundBench.Resources(), "links.json");
        var zone = GroundBench.Number(args, "--zone");
        var territories = zone is { } one ? new List<uint> { (uint)one } : LinkTableBuilder.Walkable(bench);
        var account = new LinkTableBuilder.Account();
        var table = LinkTableBuilder.Build(bench, territories, account);
        using (var file = File.Create(path)) table.Write(file, "the game's sheets (Warp, WarpCondition, ENpcBase, EObj, PreHandler, TopicSelect, ArrayEventHandler, Aetheryte, HousingAethernet, WKSAetheryte, WKSAetheryteObjectGroup, WKSWarp) and the zones' layout files, read by navlab linktable", DateTime.UtcNow.ToString("yyyy-MM-dd"));

        Console.WriteLine($"{account.Territories} territories read; wrote {path}");
        Console.WriteLine($"warps within a zone: {table.Warps.Count} in {table.Warps.Select(w => w.Territory).Distinct().Count()} territories "
            + $"({account.QuestOnly} quest-only left out, {account.NoLanding} without a landing in the zone, {account.Duplicates} duplicate placements)");
        foreach (var kind in table.Warps.GroupBy(w => w.Kind).OrderBy(g => g.Key))
            Console.WriteLine($"  {LinkTable.Name(kind.Key)}: {kind.Count()}{(kind.Key == LinkTableKind.Interior ? $" ({kind.Count(w => w.GoalInside)} only when the goal is inside)" : "")}{(kind.Any(w => w.Gil > 0) ? $" ({kind.Count(w => w.Gil > 0)} cost gil)" : "")}");
        foreach (var kind in table.Networks.GroupBy(n => n.Kind).OrderBy(g => g.Key))
            Console.WriteLine($"networks {LinkTable.Name(kind.Key)}: {kind.Count()} in {kind.Select(n => n.Territory).Distinct().Count()} territories, {kind.Sum(n => n.Stops.Count)} stops ({kind.Sum(n => n.Stops.Count(s => s.ArrivalOnly))} arrival only)");
        foreach (var note in account.Notes) Console.WriteLine("  note: " + note);
        return 0;
    }
}
