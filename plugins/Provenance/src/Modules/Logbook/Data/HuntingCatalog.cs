using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Lumina.Excel.Sheets;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Text;
using Provenance.Modules.Logbook.Logic;

namespace Provenance.Modules.Logbook.Data;

/// <summary>Localised names and counts come from the client. A shipped pin must still match both live place IDs.</summary>
internal sealed class HuntingCatalog
{
    private sealed record Pin(uint Zone, uint Location, string Place, uint Territory, float X, float Z, int Level, float? Height = null);
    private readonly Dictionary<uint, Pin[]> pins;
    private readonly Dictionary<uint, IReadOnlyList<HuntingTarget>> ranks = [];

    public HuntingCatalog()
    {
        try
        {
            using var stream = typeof(HuntingCatalog).Assembly.GetManifestResourceStream("Provenance.Resources.hunting.json");
            pins = stream == null ? [] : JsonSerializer.Deserialize<Dictionary<uint, Pin[]>>(stream) ?? [];
        }
        catch (Exception ex)
        {
            Services.Log.Error(ex, "Unable to load Hunting Log locations");
            pins = [];
        }
    }

    public bool HasLocations => pins.Count > 0;

    public static IReadOnlyList<HuntingBook> Books(uint company)
    {
        var books = new List<HuntingBook>();
        var classes = Services.Data.GetExcelSheet<ClassJob>();
        foreach (var id in new uint[] { 1, 2, 3, 4, 5, 6, 7, 26, 29 })
        {
            if (classes.GetRowOrDefault(id) is not { } job) continue;
            var book = new HuntingBook((int)job.MonsterNote.RowId, ClassJobs.DisplayName(job.Name.ExtractText(), job.RowId));
            if (book.Class == id) books.Add(book);
        }
        if (company is >= 1 and <= 3 &&
            Services.Data.GetExcelSheet<Lumina.Excel.Sheets.GrandCompany>().GetRowOrDefault(company) is { } gc &&
            gc.MonsterNote.RowId == 7 + company)
            books.Add(new((int)gc.MonsterNote.RowId, gc.Name.ExtractText()));
        return books;
    }

    public IReadOnlyList<HuntingTarget> Targets(HuntingSlot slot)
    {
        if (slot.Rank == slot.Book.Ranks) return [];
        var first = slot.Book.First(slot.Rank);
        if (ranks.TryGetValue(first, out var cached)) return cached;
        var notes = Services.Data.GetExcelSheet<MonsterNote>();
        var targets = new List<HuntingTarget>();
        for (var row = first; row < first + 10; row++)
        {
            if (notes.GetRowOrDefault(row) is not { } note) return [];
            for (var index = 0; index < 4; index++)
            {
                if (note.Count[index] == 0) continue;
                if (note.MonsterNoteTarget[index].ValueNullable is not { } target ||
                    target.BNpcName.ValueNullable is not { } npc || npc.RowId == 0) return [];
                targets.Add(new(row, index, npc.RowId, note.Name.ExtractText(), MonsterName(npc.Singular.ExtractText()),
                    note.Count[index], Areas(target)));
            }
        }
        return ranks[first] = targets;
    }

    private IReadOnlyList<HuntingArea> Areas(MonsterNoteTarget target)
    {
        var areas = new List<HuntingArea>();
        var locations = pins.GetValueOrDefault(target.BNpcName.RowId);
        for (var i = 0; i < 3; i++)
        {
            if (target.PlaceNameZone[i].RowId == 0 || target.PlaceNameZone[i].ValueNullable is not { } zone) continue;
            var local = target.PlaceNameLocation[i];
            var name = zone.Name.ExtractText();
            if (local.RowId > 0 && local.ValueNullable is { } place) name += " · " + place.Name.ExtractText();
            var pin = locations?.FirstOrDefault(p => p.Zone == zone.RowId && p.Location == local.RowId);
            if (pin == null || !Enum.TryParse<HuntingPlace>(pin.Place, out var kind) ||
                kind is HuntingPlace.Field or HuntingPlace.Flag &&
                (Services.Data.GetExcelSheet<TerritoryType>().GetRowOrDefault(pin.Territory) is not { } territory ||
                 territory.PlaceName.RowId != zone.RowId || territory.TerritoryIntendedUse.RowId != 1))
                areas.Add(new(name, HuntingPlace.Unknown));
            else areas.Add(new(name, kind, pin.Territory, new(pin.X, pin.Z), pin.Level, pin.Height));
        }
        return areas;
    }

    /// <summary>The English sheet writes monster names in lower case; the Hunting Log shows each word capitalised.
    /// Other languages keep their own casing apart from the first letter.</summary>
    private static string MonsterName(string name) => Services.ClientState.ClientLanguage == Dalamud.Game.ClientLanguage.English
        ? TextCase.TitleWords(name) : TextCase.FirstCapital(name);
}
