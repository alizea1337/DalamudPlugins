using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Lumina.Excel.Sheets;
using Provenance.Core.Data;
using Provenance.Core.Logic.Fishing;
using Provenance.Modules.Ocean.Logic;

namespace Provenance.Modules.Ocean.Data;

/// <summary>Reads both timetables, the water at each stop and every voyage entry in the localised Fish Guide.</summary>
internal static class OceanData
{
    public static OceanCatalog Read(GatherData gather)
    {
        var routes = new List<OceanRoute>();
        foreach (var row in Services.Data.GetExcelSheet<IKDRoute>())
        {
            if (row.RowId == 0 || row.Instance.RowId == 0 || row.Spot.Count != 3 || row.Time.Count != 3) continue;
            var stops = new List<OceanStop>(3);
            for (var i = 0; i < row.Spot.Count; i++)
            {
                if (row.Spot[i].ValueNullable is not { } spot || spot.SpotMain.RowId == 0 || spot.SpotSub.RowId == 0) break;
                var time = row.Time[i].ValueNullable?.TimeOfDay switch
                {
                    1 => VoyageTime.Night, 2 => VoyageTime.Day, 3 => VoyageTime.Sunset, _ => VoyageTime.Unknown,
                };
                stops.Add(new OceanStop(spot.RowId, spot.SpotMain.RowId, spot.SpotSub.RowId,
                    spot.PlaceName.ValueNullable?.Name.ExtractText() ?? "", time));
            }
            if (stops.Count == 3)
                routes.Add(new OceanRoute(row.RowId, row.Instance.RowId, row.Unknown2, row.Name.ExtractText(), stops));
        }

        var holes = Services.Data.GetExcelSheet<FishingSpot>();
        var places = routes.SelectMany(r => r.Stops).SelectMany(s => new[] { s.NormalSpotId, s.SpectralSpotId }).Distinct()
            .SelectMany(id => holes.GetRowOrDefault(id) is { } hole
                ? hole.Item.Where(item => item.RowId > 0).Select(item => (Item: item.RowId, Spot: id))
                : []).ToLookup(p => p.Item, p => p.Spot);
        var bonuses = Services.Data.GetExcelSheet<IKDFishParam>().Where(p => p.Fish.RowId > 0)
            .ToDictionary(p => p.Fish.RowId, p => p.IKDContentBonus.Select(b => b.RowId).Where(id => id > 0).ToArray());
        var items = Services.Data.GetExcelSheet<Item>();
        var facts = LoadFacts();
        var fish = Services.Data.GetExcelSheet<FishParameter>()
            .Where(f => f.RowId is > 0 and < 20_000 && f.IsInLog && f.OceanStars > 0 && f.Item.RowId is > 0 and < 1_000_000)
            .Select(f => new OceanFish(f.RowId, f.Item.RowId, items.GetRowOrDefault(f.Item.RowId)?.Name.ExtractText() ?? "",
                f.OceanStars, places[f.Item.RowId].Distinct().ToArray(), gather.Fish(f.Item.RowId),
                bonuses.GetValueOrDefault(f.RowId) ?? []) { Facts = facts.GetValueOrDefault(f.Item.RowId) }).ToArray();
        var missions = Services.Data.GetExcelSheet<IKDPlayerMissionCondition>().Where(m => m.RowId > 0)
            .Select(m => new OceanMission(m.RowId, m.Unknown0.ExtractText(), m.Unknown1)).ToArray();
        // Row 0 is a real sailing. An empty row in either column keeps its position in the cycle.
        var timetable = Services.Data.GetExcelSheet<IKDRouteTable>().OrderBy(t => t.RowId)
            .Select(t => (t.Route.RowId, t.Unknown0)).ToArray();
        return new OceanCatalog(routes, fish, missions, timetable);
    }

    /// <summary>The community table (per-bait bite windows, multi-hook yields); empty when it can't be read (the older rules apply then).</summary>
    private static IReadOnlyDictionary<uint, OceanFishFacts> LoadFacts()
    {
        try
        {
            using var stream = typeof(OceanData).Assembly.GetManifestResourceStream("Provenance.Resources.oceanfish.json");
            if (stream == null)
            {
                Services.Log.Warning("oceanfish.json is missing from the plugin; Ocean Fishing uses the older bite windows");
                return new Dictionary<uint, OceanFishFacts>();
            }
            using var doc = JsonDocument.Parse(stream);
            return OceanFacts.Read(doc.RootElement);
        }
        catch (Exception e)
        {
            Services.Log.Warning(e, "Couldn't read oceanfish.json");
            return new Dictionary<uint, OceanFishFacts>();
        }
    }
}
