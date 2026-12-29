using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Sightseeing.Logic;

/// <summary>
/// The order of a tour through the log: every vista a single trip could set out for now, ready ones first (this area's before
/// the rest, so a tour teleports less), then the soonest to open within the trip limit. Each vista is tried once per tour.
/// </summary>
internal static class VistaTour
{
    public static VistaEntry? Next(IReadOnlyList<VistaEntry> entries, DateTimeOffset now, int limitMinutes, uint here,
        IReadOnlySet<uint> tried, Func<uint, bool> leftToPlayer)
        => Order(entries, now, limitMinutes, here, tried, leftToPlayer).FirstOrDefault();

    /// <summary>The tour's order from here, as far as it can be told now (for the compact card's next steps).</summary>
    public static IEnumerable<VistaEntry> Order(IReadOnlyList<VistaEntry> entries, DateTimeOffset now, int limitMinutes, uint here,
        IReadOnlySet<uint> tried, Func<uint, bool> leftToPlayer)
        => entries
            .Where(e => e.CanTravel(now, limitMinutes) && !tried.Contains(e.Spot.Id) && !leftToPlayer(e.Spot.Id))
            .OrderBy(e => e.ReadyNow ? 0 : 1)
            .ThenBy(e => e.ReadyNow ? DateTimeOffset.MinValue : e.Next)
            .ThenBy(e => e.Spot.Territory == here ? 0 : 1)
            .ThenBy(e => e.Spot.Territory)
            .ThenBy(e => e.Spot.Number);

    /// <summary>
    /// The names of the vistas no tour goes to because they are left to the player, in log order: those still missing that are open to
    /// the character, whatever their window says now.
    /// </summary>
    public static IReadOnlyList<string> LeftOut(IReadOnlyList<VistaEntry> entries, Func<uint, bool> leftToPlayer)
        => entries.Where(e => e.State is VistaState.Ready or VistaState.Later or VistaState.NoForecast && leftToPlayer(e.Spot.Id))
            .Select(e => e.Spot.Name).ToList();
}
