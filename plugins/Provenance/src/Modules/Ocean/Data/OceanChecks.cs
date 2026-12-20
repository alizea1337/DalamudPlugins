using System.Collections.Generic;
using System.Linq;
using Lumina.Excel.Sheets;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Logic.Diagnostics;

namespace Provenance.Modules.Ocean.Data;

/// <summary>
/// Ocean Fishing's fragile point for <c>/prov selfcheck</c>: the community table (oceanfish.json) against the game's items,
/// its fish and the baits of their bite windows. A patch with new voyage fish needs it rebuilt from the newer sheet.
/// </summary>
internal sealed class OceanChecks : ISelfCheckPart
{
    public const string FactsFix = "cd tools/OceanFishData; dotnet run -- <sqpack> <indigo-EN.csv> <ruby-EN.csv> ../../plugins/Provenance/Resources/oceanfish.json <yyyy-MM-dd> "
                                   + "(the CSVs: https://ffxiv.oceanfishing.boats/fishdata/indigo-EN.csv and ruby-EN.csv)";

    public string Feature => "Ocean Fishing";

    public IEnumerable<CheckItem> Check()
    {
        const string consequence = "those fish are caught with the older bite windows";
        yield return TableCheck.Ids(Feature, "oceanfish.json", "fish", ShippedTables.Ids("oceanfish.json", r => ShippedTables.Keys(r, "fish")),
            ShippedTables.In<Item>(), consequence, FactsFix);
        yield return TableCheck.Ids(Feature, "oceanfish.json", "baits", ShippedTables.Ids("oceanfish.json", r => r.GetProperty("fish").EnumerateObject()
            .SelectMany(f => ShippedTables.Keys(f.Value, "bites"))), ShippedTables.In<Item>(), consequence, FactsFix);
    }
}
