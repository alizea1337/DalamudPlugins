using System;
using System.Collections.Generic;
using System.Linq;
using Lumina.Excel.Sheets;
using Provenance.Core.Data;
using Provenance.Core.Logic.Fishing;
using Provenance.Modules.Diadem.Game;
using Provenance.Modules.Diadem.Logic;

namespace Provenance.Modules.Diadem.Data;

/// <summary>Raw items and landing positions for the current Diadem. Appraised materials have different item IDs.</summary>
internal sealed record DiademResources(IReadOnlyList<DiademTarget> Targets, IReadOnlyList<DiademNode> Nodes,
    IReadOnlySet<uint> Unconfirmed, IReadOnlyList<DiademNode> RelicPoints)
{
    public static DiademResources Read(GameCatalog catalog)
    {
        var nodes = new List<DiademNode>();
        var targets = new Dictionary<uint, DiademTarget>();
        var gathering = Services.Data.GetExcelSheet<GatheringItem>();
        // Old-duty rows are never ordinary targets. Keep the six Skysteel candidates separate for relic orders.
        var relicPoints = new List<DiademNode>();
        var unconfirmed = new HashSet<uint>();
        var points = Services.Data.GetExcelSheet<GatheringPoint>()
            .Where(p => p.TerritoryType.RowId is DiademAccess.Territory or 901).ToArray();
        var pointIds = points.Select(p => p.RowId).ToHashSet();
        var extra = Services.Data.GetSubrowExcelSheet<GatheringItemPoint>()
            .SelectMany(row => row.Where(link => pointIds.Contains(link.GatheringPoint.RowId))
                .Select(link => (Point: link.GatheringPoint.RowId, Item: row.RowId))).ToLookup(link => link.Point, link => link.Item);
        foreach (var point in points)
        {
            if (point.GatheringPointBase.ValueNullable is not { } group || group.GatheringType.RowId > 3) continue;
            var job = group.GatheringType.RowId < 2 ? 16u : 17u;
            var weather = DiademNodes.CloudedWeather(group.RowId);
            var slots = new List<DiademSlot>();
            foreach (var id in group.Item.Select(i => i.RowId).Concat(extra[point.RowId]).Where(i => i != 0).Distinct())
            {
                if (gathering.GetRowOrDefault(id) is not { } gi || gi.Item.RowId == 0) continue;
                if (point.TerritoryType.RowId != DiademAccess.Territory)
                {
                    unconfirmed.Add(gi.Item.RowId);
                    if (!DiademNodes.Skysteel(point.RowId) || (gi.RowId, gi.Item.RowId) is not ((10597, 31769) or (10595, 31767)))
                        continue;
                }
                var level = Math.Max((int)group.GatheringLevel, gi.GatheringItemLevel.ValueNullable?.GatheringItemLevel ?? 0);
                slots.Add(new DiademSlot(gi.Item.RowId, level));
                if (point.TerritoryType.RowId != DiademAccess.Territory) continue;
                targets.TryAdd(gi.Item.RowId, new(gi.Item.RowId, catalog.ItemName(gi.Item.RowId), job, level, weather, 0));
            }
            if (slots.Count == 0) continue;
            var destination = point.TerritoryType.RowId == DiademAccess.Territory ? nodes : relicPoints;
            destination.Add(new(point.RowId, group.RowId, job, weather, slots, catalog.Gather.Positions(point.RowId), point.TerritoryType.RowId));
        }
        var fishLevels = Services.Data.GetExcelSheet<FishParameter>().Where(f => f.Item.RowId != 0)
            .ToLookup(f => f.Item.RowId, f => (int)(f.GatheringItemLevel.ValueNullable?.GatheringItemLevel ?? 0));
        foreach (var fish in catalog.Gather.AllFish.Where(f => !f.Spear && f.Bait != 0))
        {
            var holes = fish.Spots.Select(catalog.Gather.Spot).OfType<FishingSpotInfo>()
                .Where(h => h.TerritoryId == DiademAccess.Territory && catalog.Gather.StandsFor(h.Id).Count > 0).ToArray();
            if (holes.Length == 0 || fish.Weather.Count > 1 || fish.PreviousWeather.Count > 0 || fish.Window != null) continue;
            var level = Math.Max(fishLevels[fish.ItemId].DefaultIfEmpty().Max(), holes.Min(h => h.Level));
            targets.TryAdd(fish.ItemId, new(fish.ItemId, catalog.ItemName(fish.ItemId), FishAccess.Fisher, level, fish.Weather.FirstOrDefault(), fish.Bait));
        }
        unconfirmed.ExceptWith(targets.Keys);
        return new(targets.Values.OrderBy(t => t.Job).ThenBy(t => t.Level).ThenBy(t => t.Name).ToArray(), nodes, unconfirmed, relicPoints);
    }
}
