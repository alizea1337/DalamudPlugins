using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Fishing;

/// <summary>What the mission planner works from.</summary>
/// <param name="Mission">What the mission counts and lends.</param>
/// <param name="SpotFish">Every fish living at the hole (empty when unknown): a tug no other fish there has is hooked at any time.</param>
/// <param name="FishData">The fish database (mooch chains).</param>
/// <param name="Learned">Fisher actions the character has learned.</param>
/// <param name="MaxGp">The Fisher's maximum GP.</param>
/// <param name="UseBuffs">Chum, Patience, Identical Cast and the like when they help the mission.</param>
/// <param name="UseCordials">Cordials between casts for the GP the buffs need.</param>
public sealed record MissionRequest(
    MissionCatch Mission,
    IReadOnlyList<FishInfo> SpotFish,
    Func<uint, FishInfo?> FishData,
    IReadOnlySet<uint> Learned,
    int MaxGp,
    bool UseBuffs = true,
    bool UseCordials = true);

/// <summary>
/// Builds the <see cref="CatchPlan"/> of a mission-mode session: one target route per counting fish (its bait, its mooch
/// chain from our data), every route's rules on the same cast contexts (a bite is hooked when its tug is one a counting
/// fish has; everything else is Rested, which saves limited bait), and the buffs the mission's kind can use. Stellar
/// missions' fish have no bite times, so rules go by tug alone; Fisher's Intuition, time windows and Surface Slap aren't
/// planned for. A fish that can't come (its lure isn't learned, a link of its chain isn't in the data) is left out
/// rather than failing the plan; the plan only fails when nothing is left to fish for, or Collect is needed and
/// unknown. Pure.
/// </summary>
public static class MissionPlanner
{
    public static CatchPlan Plan(MissionRequest request)
    {
        var mission = request.Mission;
        bool Has(uint action) => request.Learned.Contains(action);
        CatchProblem? problem = null;

        var routes = new List<CatchRoute>();
        if (mission.AnyFish)
        {
            if (mission.Bait != 0) routes.Add(new CatchRoute(0, MissionCatch.AnyFishInfo(mission.Bait), mission.Bait, Array.Empty<FishInfo>(), 0, false, LureKind.None));
            else problem = new CatchProblem(CatchProblemKind.NoBait);
        }
        else
            foreach (var target in mission.Targets)
            {
                if (target.Fish.Spear || target.Fish.Ocean || routes.Any(r => r.Fish.ItemId == target.Fish.ItemId)) continue;
                var broken = false;
                var route = CatchPlanner.BuildRoute(0, target.Fish, target.Bait, 0, request.FishData, _ => broken = true);
                // A chain with a link we don't know, or one we can't mooch along: the fish only bites on tackle, if at all.
                if (broken || route.Mooches && !Has(FishingIds.Mooch)) route = route with { Chain = Array.Empty<FishInfo>() };
                if (route.Snag && !Has(FishingIds.Snagging)) route = route with { Snag = false };
                var lure = CatchPlanner.LureOf(target.Fish);
                if (lure == LureKind.Ambitious && !Has(FishingIds.AmbitiousLure) || lure == LureKind.Modest && !Has(FishingIds.ModestLure)) continue;
                if (route.Bait == 0) continue;
                routes.Add(route);
            }
        if (routes.Count == 0)
        {
            problem ??= mission.Targets.Count > 0 && mission.Targets.All(t => t.Bait == 0)
                ? new CatchProblem(CatchProblemKind.NoBait, mission.Targets[0].Fish.ItemId)
                : new CatchProblem(CatchProblemKind.NoTargets);
            routes.Add(new CatchRoute(0, MissionCatch.AnyFishInfo(mission.Bait), mission.Bait, Array.Empty<FishInfo>(), 0, false, LureKind.None));
        }
        if (mission.KeepCollectables && !Has(FishingIds.Collect))
            problem ??= new CatchProblem(CatchProblemKind.MissingAction, routes[0].Fish.ItemId, FishingIds.Collect);

        var rules = BuildRules(routes, request.SpotFish);
        // Patience for size when every counting fish's hookset is known (under Patience a plain Hook often loses the fish).
        var large = mission.Large && !mission.AnyFish && routes.All(r => r.Fish.HookSet is HookSet.Precise or HookSet.Powerful);
        var buffs = CatchPlanner.BuildBuffs(request.UseBuffs, request.UseCordials, request.Learned, request.MaxGp, routes, routes,
            Array.Empty<CatchRoute>(), rules, 0, patienceOnTackle: large);
        var window = new CatchWindow(MissionCatch.AnyFishInfo(0), Array.Empty<(uint, int)>());
        return new CatchPlan(routes[0].Fish, routes[0], Array.Empty<CatchRoute>(), 0, rules, buffs, window, new Dictionary<uint, CatchWindow>(),
            TimeSpan.Zero, TimeSpan.Zero, TimeSpan.MaxValue, problem)
        {
            Mission = mission,
            TargetRoutes = routes,
            Settings = new CatchSettings(request.Learned, request.UseBuffs, request.UseCordials),
        };
    }

    /// <summary>
    /// Every route on the same cast contexts, with and without Fisher's Intuition: the tackle cast hooks each route's
    /// first fish, a mooch with a chain link hooks the next one. Each rule says which counting fish it is for.
    /// </summary>
    private static Dictionary<CastContext, IReadOnlyList<HookRule>> BuildRules(List<CatchRoute> routes, IReadOnlyList<FishInfo> spotFish)
    {
        var rules = new Dictionary<CastContext, List<HookRule>>();
        void Add(CastContext context, FishInfo fish, CatchRole role, uint routeFish)
        {
            if (!rules.TryGetValue(context, out var list)) rules[context] = list = new List<HookRule>();
            if (list.Any(r => r.FishId == fish.ItemId && r.RouteFish == routeFish)) return;
            var rule = CatchPlanner.Rule(fish, role, 0, spotFish);
            list.Add(routeFish == fish.ItemId ? rule : rule with { For = routeFish });
        }
        foreach (var intuition in new[] { false, true })
            foreach (var route in routes)
            {
                var fish = route.Fish.ItemId;
                Add(CastContext.Tackle(intuition), route.First, route.Mooches ? CatchRole.Chain : CatchRole.Target, fish);
                for (var i = 0; i < route.Chain.Count; i++)
                {
                    var last = i + 1 == route.Chain.Count;
                    Add(new CastContext(route.Chain[i].ItemId, intuition), last ? route.Fish : route.Chain[i + 1], last ? CatchRole.Target : CatchRole.Chain, fish);
                }
            }
        return rules.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<HookRule>)kv.Value);
    }
}
