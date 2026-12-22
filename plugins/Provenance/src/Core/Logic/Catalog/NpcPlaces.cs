using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text.Json;

namespace Provenance.Core.Logic.Catalog;

/// <summary>Where the shipped table (Resources/vendors.json) has a vendor or exchange NPC stand: zone and world X/Z.</summary>
/// <param name="Height">Its height, given only where a trip could aim at another floor without it (NavLab's <c>vendors</c> command finds those).</param>
public readonly record struct NpcPlace(uint Territory, Vector2 Position, float? Height = null);

public static class NpcPlaces
{
    /// <summary>
    /// Reads the table's entries into <paramref name="places"/>, NPC id to [zone, x, z] or [zone, x, z, height]. One that can't be read
    /// throws; those before it are in.
    /// </summary>
    public static void Read(Stream json, IDictionary<uint, NpcPlace> places)
    {
        using var doc = JsonDocument.Parse(json);
        foreach (var npc in doc.RootElement.GetProperty("vendors").EnumerateObject())
        {
            if (!uint.TryParse(npc.Name, out var id)) continue;
            var v = npc.Value;
            places[id] = new NpcPlace((uint)v[0].GetSingle(), new Vector2(v[1].GetSingle(), v[2].GetSingle()), v.GetArrayLength() > 3 ? v[3].GetSingle() : null);
        }
    }
}
