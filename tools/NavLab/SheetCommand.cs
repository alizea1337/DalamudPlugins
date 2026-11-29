using System.Globalization;
using Lumina.Data;
using Lumina.Excel;

namespace NavLab;

/// <summary>
/// Prints the game's own navigation settings (the <c>RecastNavimesh</c> sheet): the numbers the game's tools used to
/// build the meshes its own monsters and companions walk on, which the ground map starts from.
/// </summary>
public sealed class SheetCommand : ICommand
{
    public string Name => "sheet";

    public string Help => "sheet [NAME]\n"
        + "Prints every row and column of a game sheet, raw: RecastNavimesh unless another is named. Lumina's names\n"
        + "do not line up with the columns, so RecastNavimesh gets our own reading of what its first columns hold.";

    public int Run(string[] args, Bench bench)
    {
        var name = args.Length > 0 ? args[0] : "RecastNavimesh";
        var sheet = bench.Game.GetExcelSheet<RawRow>(Language.None, name) ?? bench.Game.GetExcelSheet<RawRow>(Language.English, name)
            ?? throw new BenchException($"No sheet \"{name}\".");
        var names = ColumnNames(name);
        Console.WriteLine($"{name}: {sheet.Count} rows, {sheet.Columns.Count} columns");
        for (var c = 0; c < sheet.Columns.Count; c++)
            Console.WriteLine($"  column {c,2}: {sheet.Columns[c].Type,-12} at offset {sheet.Columns[c].Offset,3}{(names.TryGetValue(c, out var n) ? "  " + n : "")}");
        foreach (var row in sheet)
        {
            var cells = new List<string>();
            for (var c = 0; c < sheet.Columns.Count; c++)
            {
                var value = row.ReadColumn(c);
                cells.Add(value switch
                {
                    float f => f.ToString("0.###", CultureInfo.InvariantCulture),
                    null => "-",
                    _ => value.ToString() ?? "",
                });
            }
            Console.WriteLine($"  row {row.RowId,4}: {string.Join(" | ", cells)}");
        }
        return 0;
    }

    /// <summary>
    /// What the columns of RecastNavimesh mean, as far as the values and their order say: Recast's own settings in
    /// the order its build tools list them. Lumina's names are left out on purpose: it lists them in the order of
    /// its properties, which the packed booleans shift, so most would sit on the wrong column.
    /// </summary>
    private static Dictionary<int, string> ColumnNames(string sheet) => sheet != "RecastNavimesh" ? new() : new()
    {
        [0] = "name (the background it is for)", [1] = "tile size (cells)", [2] = "cell size (yalms)", [3] = "cell height (yalms)",
        [4] = "agent height", [5] = "agent radius", [6] = "agent max climb", [7] = "agent max slope (degrees)",
        [9] = "region min size (cells, square root)", [10] = "region merge size", [12] = "max edge length", [13] = "max edge error",
        [14] = "verts per poly", [15] = "detail sample distance", [16] = "detail max sample error",
    };
}
