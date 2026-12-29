using System.Collections.Generic;
using System.Linq;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Nav.Links;

/// <summary>An aetheryte or aethernet shard the game's data has in a zone.</summary>
/// <param name="Name">As the game shows it; empty for a housing ward's stones.</param>
/// <param name="Gate">A shard to arrive at only: there is no crystal to attune to.</param>
/// <param name="Main">A shard's city aetheryte, which the way to it starts at; null when it has none.</param>
internal readonly record struct ZoneCrystal(string Name, bool IsAetheryte, bool Attuned, bool Gate = false, string? Main = null, bool MainAttuned = false);

/// <summary>What to attune to for a zone no trip can get into.</summary>
internal static class ZoneUnlock
{
    /// <param name="city">The city or region the zone belongs to.</param>
    /// <param name="listRead">The character's aetherytes are known: until then each of them looks locked.</param>
    /// <param name="useAethernet">The trip may take the aethernet: if not, a shard would not help it.</param>
    /// <returns>The sentence without its full stop, or null when nothing can be said for certain.</returns>
    public static string? Advice(string zone, string city, IReadOnlyList<ZoneCrystal> crystals, bool listRead, bool useAethernet = true)
    {
        if (!listRead || zone.Length == 0) return null;
        var named = crystals.Where(c => c.Name.Length > 0).ToList();
        var aetherytes = named.Where(c => c.IsAetheryte).ToList();
        if (aetherytes.Count > 0)
            return aetherytes.Any(a => a.Attuned) ? null
                : L($"{zone} can't be reached yet (attune to the aetheryte {string.Join(L(" or "), aetherytes.Select(a => a.Name))} there first)");
        var shards = named.Where(c => c.Main is { Length: > 0 }).ToList();
        if (!useAethernet || shards.Count == 0) return null;
        if (!shards.Any(s => s.MainAttuned)) return L($"{zone} can't be reached yet (attune to the aetheryte {shards[0].Main} first)");
        if (shards.Any(s => s.Attuned && s.MainAttuned)) return null;
        return shards.Where(s => !s.Gate).Select(s => s.Name).FirstOrDefault() is { } shard
            ? L($"{zone} can't be reached yet (attune to an aethernet shard there first, such as {shard} in {city})") : null;
    }
}
