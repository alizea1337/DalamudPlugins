using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Lumina.Excel.Sheets;
using Provenance.Modules.Sightseeing.Logic;

namespace Provenance.Modules.Sightseeing.Data;

/// <param name="Unlocks">The quests that unlock the vistas (each spot's <see cref="Vista.QuestId"/>), as their sheet rows have them.</param>
internal sealed record VistaData(IReadOnlyList<Vista> Spots, int Unavailable, (string Name, string Place)? Guide,
    IReadOnlyDictionary<uint, UnlockQuest> Unlocks)
{
    public const uint FirstQuest = 65698;

    // Game sheets, checked against all 340 rows in December 2026. AdventureExPhase starts at Stormblood.
    // The earlier unlocks are Quest SubCts817_00162 and HeaVny807_02107. See also
    // https://ffxiv.consolegameswiki.com/wiki/Sightseeing_Log#Unlock
    /// <summary>The trigger volumes NavLab's vistatable read from the layout files (never read in game).</summary>
    internal static Dictionary<uint, VistaVolume> ShippedVolumes()
    {
        try
        {
            using var stream = typeof(VistaData).Assembly.GetManifestResourceStream("Provenance.Resources.vista-spots.json");
            if (stream == null) return new();
            using var reader = new StreamReader(stream);
            return VistaVolumes.Parse(reader.ReadToEnd());
        }
        catch (Exception e)
        {
            Services.Log.Warning(e, "Sightseeing: couldn't read vista-spots.json");
            return new();
        }
    }

    /// <summary>
    /// The unlock quest's class level, the classes that may take it (its ClassJobCategory, read by the English
    /// abbreviations its columns are named after) and the quests it wants done first.
    /// </summary>
    private static UnlockQuest ReadUnlock(Quest q)
    {
        var jobs = new List<uint>();
        if (q.ClassJobCategory0.ValueNullable is { } category)
            foreach (var job in Services.Data.GetExcelSheet<ClassJob>(Dalamud.Game.ClientLanguage.English))
                if (job.RowId != 0 && !job.IsLimitedJob && typeof(ClassJobCategory).GetProperty(job.Abbreviation.ExtractText())?.GetValue(category) is true)
                    jobs.Add(job.RowId);
        var previous = q.PreviousQuest.Where(p => p.RowId != 0)
            .Select(p => (p.RowId, p.ValueNullable?.Name.ExtractText() ?? "")).ToList();
        return new UnlockQuest(q.RowId, q.Name.ExtractText(), q.ClassJobLevel[0], jobs, previous, q.PreviousQuestJoin == 2);
    }

    public static VistaData Read()
    {
        var adventures = Services.Data.GetExcelSheet<Adventure>();
        var phases = Services.Data.GetExcelSheet<AdventureExPhase>().ToArray();
        var quests = Services.Data.GetExcelSheet<Quest>();
        var categories = Services.Data.GetExcelSheet<WeatherCategory>();
        var skies = Services.Data.GetExcelSheet<Weather>();
        var spots = new List<Vista>();
        var first = phases.GroupBy(p => p.Expansion.RowId).ToDictionary(g => g.Key, g => g.Min(p => p.AdventureBegin.RowId));
        var name = Services.Data.GetExcelSheet<ENpcResident>().GetRowOrDefault(1009297)?.Singular.ExtractText();
        var place = Services.Data.GetExcelSheet<PlaceName>().GetRowOrDefault(53)?.Name.ExtractText();
        var missing = 0;
        var volumes = ShippedVolumes();
        foreach (var row in adventures)
        {
            if (ReadSpot(row) is { } spot) spots.Add(spot);
            else missing++;
        }
        var unlocks = spots.Select(v => v.QuestId).Distinct().Select(id => ReadUnlock(quests.GetRow(id))).ToDictionary(u => u.QuestId);
        return new(spots, missing, string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(place) ? null : (name, place), unlocks);

        Vista? ReadSpot(Adventure row)
        {
            if (row.Level.ValueNullable is not { } level || level.Territory.ValueNullable is not { } zone
                || zone.ExVersion.ValueNullable is not { } expansion
                || Vista.NumberInExpansion(row.RowId, expansion.RowId, first) is not { } number) return null;
            var questId = expansion.RowId switch
            {
                0 => FirstQuest,
                1 => 67643u,
                _ => phases.Where(p => p.Expansion.RowId == expansion.RowId
                        && p.AdventureBegin.RowId <= row.RowId && row.RowId <= p.AdventureEnd.RowId)
                    .Select(p => p.Quest.RowId).FirstOrDefault(),
            };
            var position = new Vector3(level.X, level.Y, level.Z);
            var zoneName = zone.PlaceName.ValueNullable?.Name.ExtractText();
            var command = row.Emote.ValueNullable?.TextCommand.ValueNullable?.Command.ExtractText();
            if (questId == 0 || quests.GetRowOrDefault(questId) is not { } quest || quest.Name.IsEmpty
                || level.Map.ValueNullable is not { } map || map.RowId == 0 || map.TerritoryType.RowId != zone.RowId
                || !float.IsFinite(position.LengthSquared()) || position == Vector3.Zero
                || row.Name.IsEmpty || string.IsNullOrWhiteSpace(command) || string.IsNullOrWhiteSpace(zoneName)) return null;

            // The installed schema labels the WeatherCategory byte IsInitial, the specific Weather byte
            // Unknown0 and the flag for the original twenty Unknown1. Check both relations before using them.
            if (row.Unknown1 != (expansion.RowId == 0 && number <= 20)) return null;
            uint[] members = row.IsInitial != 0 && categories.GetRowOrDefault(row.IsInitial) is { } c
                ? [(uint)c.Unknown0, (uint)c.Unknown1, (uint)c.Unknown2, (uint)c.Unknown3, (uint)c.Unknown4] : [];
            var window = VistaWindow.FromSheet(row.MinTime, row.MaxTime, row.Unknown0, row.IsInitial, members);
            if (window == null || expansion.RowId == 0 && window.Skies.Count == 0) return null;
            var weather = window.Skies.Select(id => skies.GetRowOrDefault(id)?.Name.ExtractText()).ToArray();
            if (weather.Any(string.IsNullOrWhiteSpace)) return null;
            return new(row.RowId, number, expansion.Name.ExtractText(), row.Name.ExtractText(), zoneName,
                zone.RowId, map.RowId, position, questId, quest.Name.ExtractText(), expansion.RowId == 0 && !row.Unknown1,
                command, row.MinTime, row.MaxTime, window, string.Join(" / ", weather), (ushort)row.Emote.RowId,
                volumes.TryGetValue(row.RowId, out var volume) ? volume : VistaVolume.FromLevel(position, level.Radius));
        }
    }
}
