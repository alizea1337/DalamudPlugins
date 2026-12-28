using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Planning;

namespace Provenance.Core.Logic.Combat;

internal sealed record DropRoute<T>(uint Item, HuntGoal Goal, IReadOnlyList<T> Spots);

/// <summary>
/// Shared spawns go first in the queue, ahead of any ungrouped plan lines, and drops hunted in one zone follow each other.
/// Keep each bag target separate and never raise the highest starting level in a group.
/// </summary>
internal static class SharedDrops
{
    public static IReadOnlyList<DropRoute<T>> Prefer<T>(IReadOnlyList<DropRoute<T>> routes,
        Func<T, uint> zone, Func<T, int> level) where T : notnull
    {
        if (routes.Count < 2) return routes;
        var remaining = routes.ToList();
        var result = new List<DropRoute<T>>();
        // A shared area can become less useful after another group takes some of its drops.
        while (remaining.Count > 1)
        {
            var choice = remaining.SelectMany(route => route.Spots.Distinct().Select(spot => (spot, route)))
                .GroupBy(pair => pair.spot)
                .Select(group => new
                {
                    Spot = group.Key,
                    Routes = group.Select(pair => pair.route).ToList(),
                    Items = group.Select(pair => pair.route.Item).Distinct().Count(),
                    Defaults = group.Count(pair => group.Key.Equals(pair.route.Spots[0])),
                })
                .Where(g => g.Items > 1 && level(g.Spot) <= g.Routes.Max(r => level(r.Spots[0])))
                .Where(g => g.Routes.Any(r => zone(r.Spots[0]) == zone(g.Spot))
                    || g.Routes.Select(r => zone(r.Spots[0])).Distinct().Skip(1).Any())
                .OrderByDescending(g => g.Items).ThenByDescending(g => g.Defaults).FirstOrDefault();
            if (choice == null) break;
            foreach (var route in choice.Routes)
            {
                remaining.Remove(route);
                // Keep the original level order for every fallback if the shared route fails.
                result.Add(route with { Spots = route.Spots.OrderByDescending(s => s.Equals(choice.Spot)).ToList() });
            }
        }
        result.AddRange(remaining);
        return StopOrder.ByZone(result, route => zone(route.Spots[0]));
    }
}
