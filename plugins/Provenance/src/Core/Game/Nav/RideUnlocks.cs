using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;
using Provenance.Core.Logic.Diagnostics;
using Provenance.Core.Logic.Nav.Move;

namespace Provenance.Core.Game.Nav;

/// <summary>
/// The riding-speed steps this character has unlocked in a zone (<see cref="RideSteps"/>), for the speed estimate before a zone's first
/// ride (<see cref="SpeedEstimate"/>): the zone's steps from the game's sheets (its speed row's quest or unlock link, its riding map's
/// unlock link, found once from the item actions), and whether each is unlocked from the game's own check
/// (<see cref="UIState.IsUnlockLinkUnlockedOrQuestCompleted"/>, named in FFXIVClientStructs). Framework thread. Whatever can't be read
/// is null (the assumed speeds stand), never an error.
/// </summary>
internal static unsafe class RideUnlocks
{
    private static readonly Dictionary<uint, IReadOnlyList<uint>> zoneLinks = new();
    /// <summary>The riding maps' unlock links by the place name they speed up (null: not read yet).</summary>
    private static Dictionary<uint, uint>? mapLinks;
    private static bool failureNoted;

    /// <summary>The steps unlocked in <paramref name="zone"/>; null where it has none known or nothing could be read.</summary>
    public static RideUnlock? Of(uint zone)
    {
        try
        {
            var links = Links(zone);
            if (links.Count == 0) return null;
            var ui = UIState.Instance();
            return ui == null ? null : RideSteps.State(links, link => ui->IsUnlockLinkUnlockedOrQuestCompleted(link));
        }
        catch (Exception e)
        {
            // Nothing may stop a trip for want of an estimate: the assumed speeds stand.
            if (!failureNoted) Services.Log.Warning(e, "Reading the zone's riding speed steps failed; the assumed speeds stand");
            failureNoted = true;
            return null;
        }
    }

    /// <summary>The zone's steps, from the sheets (kept per zone).</summary>
    private static IReadOnlyList<uint> Links(uint zone)
    {
        if (zoneLinks.TryGetValue(zone, out var known)) return known;
        var row = Services.Data.GetExcelSheet<TerritoryType>().GetRowOrDefault(zone);
        var speedRow = row?.MountSpeed.ValueNullable?.Quest.RowId ?? 0;
        var map = row is { } r && MapLinks().TryGetValue(r.PlaceName.RowId, out var link) ? link : 0;
        return zoneLinks[zone] = RideSteps.Links(speedRow, map);
    }

    /// <summary>Every riding map's unlock link by the place name it speeds up, from the item actions (read once).</summary>
    private static Dictionary<uint, uint> MapLinks()
    {
        if (mapLinks != null) return mapLinks;
        var found = new Dictionary<uint, uint>();
        foreach (var action in Services.Data.GetExcelSheet<ItemAction>())
        {
            var data = action.Data;
            if (data.Count < 3 || !RideSteps.IsRidingMap(action.Action.RowId, data[1]) || data[0] == 0) continue;
            found.TryAdd(data[2], data[0]);
        }
        return mapLinks = found;
    }

    /// <summary>
    /// For <c>/prov selfcheck</c>: whether the sheets still give the steps (speed rows naming a quest or unlock link, riding maps found
    /// among the item actions), and how the zone the character is in reads. Framework thread, only reading.
    /// </summary>
    public static IReadOnlyList<CheckItem> SelfCheck(uint zone)
    {
        const string feature = "Own navigation";
        const string effect = "the riding speed in a zone not ridden in yet is the assumed 12 yalms a second until the first ride there";
        var items = new List<CheckItem>(2);
        try
        {
            var rows = Services.Data.GetExcelSheet<MountSpeed>().Count(r => r.Quest.RowId != 0);
            var maps = MapLinks().Count;
            var what = $"riding speed steps ({rows} speed rows with a quest or unlock link, {maps} riding maps)";
            items.Add(rows == 0 || maps == 0
                ? CheckItem.Broken(feature, CheckKind.Data, what, rows == 0 ? "no speed row names a quest or unlock link" : "no riding map was found among the item actions", effect)
                : CheckItem.Ok(feature, CheckKind.Data, what));
            // Zones whose speed row names a quest but whose riding map wasn't found: their steps read as the quest alone. A long list
            // after a patch says the riding maps' item actions have changed.
            var questOnly = Services.Data.GetExcelSheet<TerritoryType>()
                .Where(t => t.MountSpeed.ValueNullable?.Quest.RowId >= 0x10000 && !MapLinks().ContainsKey(t.PlaceName.RowId))
                .Select(t => t.RowId).Order().ToList();
            const int listed = 12;
            items.Add(CheckItem.Ok(feature, CheckKind.Data, questOnly.Count == 0
                ? "riding speed steps: every zone whose speed row names a quest has a riding map"
                : $"riding speed steps: {questOnly.Count} zones whose speed row names a quest have no riding map found, read as the quest's step alone "
                    + $"({string.Join(", ", questOnly.Take(listed))}{(questOnly.Count > listed ? ", …" : "")})"));
        }
        catch (Exception e)
        {
            items.Add(CheckItem.Broken(feature, CheckKind.Data, "riding speed steps", $"the sheets couldn't be read ({e.GetType().Name})", effect));
        }
        if (zone == 0) return items;
        var where = $"riding speed steps in zone {zone}";
        try
        {
            var links = Links(zone);
            var ui = UIState.Instance();
            if (ui == null) items.Add(CheckItem.Broken(feature, CheckKind.Function, where, "the game's unlock state wasn't found", effect));
            else if (links.Count == 0) items.Add(CheckItem.Ok(feature, CheckKind.Function, $"{where}: none (the assumed speed stands)"));
            else
            {
                var steps = string.Join(", ", links.Select(l => $"{(l >= 0x10000 ? "quest" : "unlock link")} {l} {(ui->IsUnlockLinkUnlockedOrQuestCompleted(l) ? "unlocked" : "locked")}"));
                items.Add(CheckItem.Ok(feature, CheckKind.Function, $"{where}: {steps}; read as {Of(zone)}"));
            }
        }
        catch (Exception e)
        {
            items.Add(CheckItem.Broken(feature, CheckKind.Function, where, $"couldn't be read ({e.GetType().Name})", effect));
        }
        return items;
    }
}
