using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Fishing;

/// <summary>Two ordinary, unrestricted fish can share tackle without changing the route, buffs or bait purchase.</summary>
internal readonly record struct RodMatch(uint Spot, uint Bait, bool Snag)
{
    public static RodMatch? For(FishInfo? fish, uint spot)
        => fish is { ItemId: > 0, Spear: false, Ocean: false, Voyage: null, Big: false, Restricted: false,
                Mooched: false, NeedsIntuition: false, Bait: > 0, SurfaceSlap: 0, Tug: not Tug.Unknown,
                Lure: "None" or "", HookSet: HookSet.Precise or HookSet.Powerful or HookSet.Hook }
            && spot != 0 && fish.Spots.Contains(spot) ? new(spot, fish.Bait, fish.Snag) : null;
}

/// <summary>Another open hole may supply a companion. The lead may only change to one with no extra trip cost.</summary>
internal sealed record RodOptions(RodMatch Primary, params (RodMatch Match, bool CanLead)[] Alternatives)
{
    // A territory's lowest fare cannot price the particular aetheryte a different hole would use.
    public bool Remote { get; private init; }
    public bool Offers(RodMatch match) => Primary == match || Alternatives.Any(p => p.Match == match);
    public bool CanLead(RodMatch match) => Primary == match || Alternatives.Any(p => p.CanLead && p.Match == match);

    public static RodOptions? For(FishInfo fish, SpotCandidate best, IEnumerable<SpotCandidate> places)
    {
        RodMatch? Open(SpotCandidate spot) => spot.ItemId == fish.ItemId && !spot.Restricted && !spot.Resting
            && spot.Wait == TimeSpan.Zero ? RodMatch.For(fish, spot.SpotId) : null;
        if (Open(best) is not { } primary) return null;
        var alternatives = new List<(RodMatch, bool)>();
        foreach (var spot in places)
        {
            if (spot.SpotId == best.SpotId || Open(spot) is not { } other) continue;
            var canLead = best.Here && spot.Here && spot.TeleportCost <= best.TeleportCost && spot.TravelTime <= best.TravelTime;
            alternatives.Add((other, canLead));
        }
        return new(primary, alternatives.ToArray()) { Remote = !best.Here };
    }
}

/// <summary>Extra bites on a single-target rod trip. Only the lead can start a trip, change tackle or request stock.</summary>
internal sealed class RodCompanions(RodMatch match, IEnumerable<uint> items) : ICatchStrategy
{
    private readonly HashSet<uint> wanted = items.ToHashSet();
    private readonly HashSet<uint> eligible = [], landed = [];
    private CatchPlan? remaining;
    private int planned;

    /// <summary>Checked at the stand, on a bite and before sending the action. Never called by the catch hook.</summary>
    public Predicate<uint>? MayHook { get; init; }
    public bool Contains(uint id) => wanted.Contains(id);
    public bool Caught(uint id) => landed.Contains(id);

    // Re-evaluate the actual stand selection after gear changes, bait purchase or a rest.
    public SpotCandidate Prefer(FishInfo fish, SpotCandidate best, IEnumerable<SpotCandidate> places)
    {
        if (best.SpotId == match.Spot || !wanted.Any(id => !landed.Contains(id) && MayHook?.Invoke(id) != false)) return best;
        var other = places.FirstOrDefault(c => c.SpotId == match.Spot);
        return RodOptions.For(fish, best, [other])?.CanLead(match) == true ? other : best;
    }

    public bool CanHook(CatchPlan plan, uint fish)
    {
        if (fish == plan.Target.ItemId) return true;
        if (!eligible.Contains(fish)) return false;
        if (MayHook?.Invoke(fish) != false) return true;
        eligible.Remove(fish);
        remaining = null;
        return false;
    }

    public void Landed(uint id, bool owned)
    {
        if (owned && eligible.Remove(id) && landed.Add(id)) remaining = null;
    }

    public ICatchStrategy? At(FishInfo lead, uint spot, uint bait)
    {
        eligible.Clear();
        remaining = null;
        return bait == match.Bait && RodMatch.For(lead, spot) == match && wanted.Any(id => id != lead.ItemId && !landed.Contains(id))
            ? this : null;
    }

    public CatchPlan Plan(CatchRequest request)
    {
        var plan = CatchPlanner.Plan(request);
        eligible.Clear();
        planned = 0;
        remaining = null;
        if (plan.Problem != null || plan.TargetRoute.Bait != match.Bait || RodMatch.For(plan.Target, match.Spot) != match) return plan;
        var extra = new List<HookRule>();
        foreach (var fish in request.SpotFish)
        {
            if (fish.ItemId == plan.Target.ItemId || !wanted.Contains(fish.ItemId) || landed.Contains(fish.ItemId)
                || RodMatch.For(fish, match.Spot) != match || MayHook?.Invoke(fish.ItemId) == false
                || !eligible.Add(fish.ItemId)) continue;
            extra.Add(CatchPlanner.Rule(fish, CatchRole.Target, 0, request.SpotFish));
        }
        planned = eligible.Count;
        // The lead wins a shared tug. Keep each species' own bite range in both tackle contexts.
        return extra.Count == 0 ? plan : plan with
        {
            Rules = plan.Rules.ToDictionary(p => p.Key, p => (IReadOnlyList<HookRule>)p.Value.Concat(extra).ToArray()),
        };
    }

    public RodMove Next(CatchPlan plan, RodSnapshot rod)
    {
        // A bycatch can fill the last spare slot. Remove stale rules before choosing a hook, never the lead.
        if (rod.Phase == RodPhase.Bite && MayHook != null && eligible.RemoveWhere(id => !MayHook(id)) > 0) remaining = null;
        if (eligible.Count == planned) return CatchDecider.Next(plan, rod);
        remaining ??= plan with
        {
            Rules = plan.Rules.ToDictionary(p => p.Key,
                p => (IReadOnlyList<HookRule>)p.Value.Where(r => r.FishId == plan.Target.ItemId || eligible.Contains(r.FishId)).ToArray()),
        };
        return CatchDecider.Next(remaining, rod);
    }
}
