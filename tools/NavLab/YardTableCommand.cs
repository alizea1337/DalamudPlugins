using System.Numerics;
using Lumina.Excel.Sheets;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Maps;

namespace NavLab;

/// <summary>Extracts each furnishing's solids offline, including child transforms and material overrides.</summary>
public sealed class YardTableCommand : ICommand
{
    public string Name => "yardtable";
    public string Help => "yardtable build|check [--out FILE]\nBuild or verify the shipped outdoor furnishing table against the installed sheets, prefabs and collision files.";

    public int Run(string[] args, Bench bench)
    {
        if (args.Length == 0 || args[0] is not ("build" or "check") ||
            !(args.Length == 1 || args is [_, "--out", _])) throw new BenchException(Help);
        var destination = args.Length == 3 ? args[2] : Path.Combine(GroundBench.Resources(), "yard-colliders.json");
        var table = new YardTable();
        var checkedMeshes = new HashSet<string>(StringComparer.Ordinal);
        var groups = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in bench.Game.GetExcelSheet<HousingYardObject>()!)
        {
            if (row.ModelKey == 0) continue;
            table.Rows.Add(row.RowId & 0xffff, row.ModelKey);
            if (table.Models.ContainsKey(row.ModelKey)) continue;
            var parts = new List<YardPart>();
            ReadGroup($"bgcommon/hou/outdoor/general/{row.ModelKey:D4}/asset/gar_b0_m{row.ModelKey:D4}.sgb",
                Matrix4x4.Identity, parts, YardTable.IsGardenGate(row.ModelKey));
            table.Models.Add(row.ModelKey, parts.ToArray());
        }

        using var output = new MemoryStream();
        table.Write(output);
        var bytes = output.ToArray();
        if (args[0] == "build") File.WriteAllBytes(destination, bytes);
        else if (!File.Exists(destination) || !bytes.AsSpan().SequenceEqual(File.ReadAllBytes(destination)))
            throw new BenchException($"The shipped table differs from the installed game. Rebuild it with navlab yardtable build. File: {destination}");
        var partsByModel = table.Models.Values.ToList();
        var withCollision = table.Rows.Count(r => table.Models[r.Value].Length != 0);
        Console.WriteLine($"{args[0]}: {withCollision} of {table.Rows.Count} yard rows have collision; {table.Models.Count} distinct models, "
            + $"{partsByModel.Count(parts => parts.Any(p => p.Shape == PieceShape.Mesh))} with collision meshes, "
            + $"{partsByModel.Count(parts => parts.Any(p => p.Shape != PieceShape.Mesh))} with simple shapes, "
            + $"{partsByModel.Count(parts => parts.Length == 0)} without collision; {checkedMeshes.Count} collision files checked.");
        return 0;

        void ReadGroup(string path, Matrix4x4 parent, List<YardPart> parts, bool gardenGateRoot)
        {
            if (groups.Count >= 24 || !groups.Add(path)) throw new BenchException($"Nested or cyclic furnishing group: {path}");
            var data = bench.Game.GetFile(path)?.Data ?? throw new BenchException($"Missing furnishing group: {path}");
            foreach (var layer in LayoutReader.Sgb(data, path))
            foreach (var item in layer.Items)
            {
                if (item.Type == LayoutReader.SharedGroup)
                {
                    ReadGroup(item.Path, item.Transform.Matrix * parent, parts, gardenGateRoot: false);
                    continue;
                }
                if (item.Shape == LayoutShape.None || !item.ActiveByDefault || item.OtherLayer) continue;
                // In the gate's root group, collider 5 is the switchable panel across the opening.
                // The separate mesh supplies the fixed posts for the furnished map.
                if (gardenGateRoot && item.Type == LayoutReader.CollisionBox && item.Key == 5 &&
                    item.Shape == LayoutShape.Box && Surfaces.IsSwitched(item.MaterialId)) continue;
                var mesh = item.Shape == LayoutShape.Mesh;
                if (mesh && checkedMeshes.Add(item.Path))
                {
                    var bytes = bench.Game.GetFile(item.Path)?.Data ?? throw new BenchException($"Missing furnishing collision: {item.Path}");
                    PcbReader.Read(bytes);
                }
                var local = OfflineZone.LocalCollider(item, LayoutTransform.Order) * parent;
                parts.Add(YardPart.Create(OfflineZone.Piece(item.Shape), mesh ? item.Path : "", local,
                    item.MaterialId, mesh ? item.MaterialMask : ulong.MaxValue));
            }
            groups.Remove(path);
        }
    }
}
