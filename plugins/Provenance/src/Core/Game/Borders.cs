using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav.Links;

namespace Provenance.Core.Game;

/// <summary>
/// The way into a zone no unlocked aetheryte or shard leads to, across its zone lines (<see cref="BorderRoutes"/>): from the zone the
/// character stands in, or one it teleports to, over the shipped table of lines (<c>borders.json</c>, built by <c>navlab borders</c> from
/// the zones' layout files). The one rule Travel walks by and every "can the trip get there" check asks. Read on the framework thread.
/// </summary>
internal static class Borders
{
    private static ZoneBorders? table;

    /// <summary>The shipped zone lines (read once; a table that can't be read gives none, logged).</summary>
    public static ZoneBorders Table => table ??= Load();

    private static ZoneBorders Load()
    {
        try
        {
            using var stream = typeof(Borders).Assembly.GetManifestResourceStream("Provenance.Resources.borders.json")
                               ?? throw new System.IO.InvalidDataException("borders.json isn't in the plugin");
            return ZoneBorders.Read(stream);
        }
        catch (Exception e)
        {
            Services.Log.Warning(e, "The zone lines (borders.json) couldn't be read; trips don't walk across zone borders");
            return ZoneBorders.Empty;
        }
    }

    /// <summary>The border walk's starts by the reach rule (<see cref="ZoneReach.Starts"/>), from the character's own teleport list and shards.</summary>
    /// <param name="unlocked">The teleport list, when the caller has it already (<see cref="Teleporter.Unlocked"/>).</param>
    public static List<BorderStart> Starts(bool useAethernet = true, List<Teleporter.Destination>? unlocked = null, bool fromHere = false)
        => ZoneReach.Starts((uint)Services.ClientState.TerritoryType, Services.Objects.LocalPlayer?.Position, fromHere,
            (unlocked ?? Teleporter.Unlocked()).Select(d => new TeleportPlace(d.TerritoryId, Teleporter.Position(d.AetheryteId))),
            useAethernet ? AethernetStarts() : Array.Empty<ShardPlace>(), useAethernet);

    private static List<ShardPlace> aethernetStarts = new();
    private static DateTime aethernetStartsAt = DateTime.MinValue;
    private static ulong aethernetStartsFor;

    /// <summary>
    /// The zones with lines out of them that only an attuned shard reaches, with the shard and the main aetheryte's zone: read at most every
    /// few seconds (each look reads the whole Aetheryte sheet; the checks that ask run every second).
    /// </summary>
    private static List<ShardPlace> AethernetStarts()
    {
        // Each character has its own shards.
        var character = Services.PlayerState.IsLoaded ? Services.PlayerState.ContentId : 0;
        if (character == aethernetStartsFor && DateTime.UtcNow - aethernetStartsAt < TimeSpan.FromSeconds(5)) return aethernetStarts;
        aethernetStartsFor = character;
        var found = new List<ShardPlace>();
        var direct = Teleporter.Unlocked().Select(d => d.TerritoryId).ToHashSet();
        foreach (var zone in Table.All.Select(b => b.Territory).Distinct())
            if (!direct.Contains(zone) && Teleporter.AethernetRoute(zone) is { } r) found.Add(new ShardPlace(zone, Teleporter.Position(r.Shard), r.Main.TerritoryId));
        aethernetStartsAt = DateTime.UtcNow;
        return aethernetStarts = found;
    }

    /// <summary>The route's zones and lines for the debug log (ids only).</summary>
    public static string Describe(BorderRoute route)
        => string.Join(" -> ", route.Lines.Select(l => $"zone {l.Territory} (line at {l.At.X:0},{l.At.Y:0},{l.At.Z:0})").Append($"zone {route.Lines[^1].To}"));
}
