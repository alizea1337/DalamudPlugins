using System;
using System.Collections.Generic;
using System.Linq;
using static Provenance.Core.Logic.Text.Loc;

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

    /// <summary>What a tour says at its end, with the jump puzzles it left out by name.</summary>
    public static string WithPuzzles(string text, IReadOnlyList<VistaEntry> entries, Func<uint, bool> leftToPlayer)
    {
        if (LeftOut(entries, leftToPlayer) is not { Count: > 0 } puzzles) return text;
        var names = string.Join(", ", puzzles);
        return text + " " + (puzzles.Count == 1
            ? L($"This vista sits at the top of a jump puzzle, so it's left to you: {names}.")
            : L($"These vistas sit at the top of jump puzzles, so they're left to you: {names}."));
    }

    /// <summary>
    /// What is said when a tour has nothing to set out for. A puzzle left to the player can be ready all the same, so it never says that
    /// no vista is.
    /// </summary>
    public static string Nothing(IReadOnlyList<VistaEntry> entries, Func<uint, bool> leftToPlayer)
        => WithPuzzles(L("No vista the tour can visit is ready now or opens within the trip limit."), entries, leftToPlayer);
}
