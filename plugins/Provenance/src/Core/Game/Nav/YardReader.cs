using System;
using System.IO;
using System.Numerics;
using System.Text.Json;
using FFXIVClientStructs.FFXIV.Client.Game;
using Provenance.Core.Logic.Nav.Maps;

namespace Provenance.Core.Game.Nav;

/// <summary>Reads the whole ward division's placements on the framework thread. No game pointer leaves this call.</summary>
internal sealed unsafe class YardReader
{
    private readonly Lazy<YardTable?> models = new(ReadTable);
    // The outdoor manager has 1,462 furniture slots. Its spawned object array only covers the nearest 200.
    private readonly YardRecord[] scratch = new YardRecord[1462];
    private YardSnapshot? last;

    public static YardVisit? Visit(uint territory)
    {
        var manager = HousingManager.Instance();
        var outdoor = manager == null ? null : manager->OutdoorTerritory;
        if (outdoor == null || manager->CurrentTerritory != (HousingTerritory*)outdoor || !outdoor->IsLoaded()) return null;
        var visit = new YardVisit(territory, manager->GetCurrentWard(), manager->GetCurrentDivision());
        return visit.Ward >= 0 && visit.Division is 1 or 2 ? visit : null;
    }

    public YardSnapshot? Read(uint territory, uint intendedUse)
    {
        if (intendedUse != 13 || territory != Services.ClientState.TerritoryType) return null;
        var manager = HousingManager.Instance();
        var outdoor = manager == null ? null : manager->OutdoorTerritory;
        if (outdoor == null || manager->CurrentTerritory != (HousingTerritory*)outdoor || !outdoor->IsLoaded()) return null;
        var visit = new YardVisit(territory, manager->GetCurrentWard(), manager->GetCurrentDivision());
        if (visit.Ward < 0 || visit.Division is not (1 or 2)) return null;
        ref var furniture = ref outdoor->FurnitureManager;
        var count = furniture.FurnitureVector.LongCount;
        if (count < 0 || count > scratch.Length || count > furniture.FurnitureMemory.Length) return null;
        for (var i = 0; i < count; i++)
        {
            var entry = furniture.FurnitureVector[i].Value;
            if (entry == null || entry->Id == 0) return null; // incomplete list, not a removed furnishing
            Vector3 where = entry->Position;
            var rotation = entry->Rotation;
            if (!float.IsFinite(where.X) || !float.IsFinite(where.Y) || !float.IsFinite(where.Z) || !float.IsFinite(rotation)) return null;
            scratch[i] = new YardRecord(entry->Id, where, rotation);
        }
        var records = scratch.AsSpan(0, (int)count);
        var hash = YardSnapshot.Fingerprint(visit, records);
        if (last != null && last.Visit == visit && last.Hash == hash) return last;
        if (models.Value is not { } table) return null;
        return last = new YardSnapshot(visit, hash, records.ToArray(), table);
    }

    private static YardTable? ReadTable()
    {
        try
        {
            using var file = typeof(YardReader).Assembly.GetManifestResourceStream("Provenance.Resources.yard-colliders.json")
                ?? throw new FileNotFoundException("The yard collision table is missing.");
            return YardTable.Read(file);
        }
        catch (Exception e) when (e is IOException or JsonException or InvalidDataException)
        {
            DebugLog.Write("map", $"The yard collision table could not be read ({e.Message}).");
            return null;
        }
    }
}
