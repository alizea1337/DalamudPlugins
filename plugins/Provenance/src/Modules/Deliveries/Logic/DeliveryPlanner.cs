using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Deliveries.Logic;

/// <summary>What the week's deliveries aim for.</summary>
public enum DeliveryGoal
{
    /// <summary>Clients below the top level first, lowest level first; the lowest tier does (satisfaction is the same at every tier).</summary>
    RankUp,
    /// <summary>The most scrips per delivery, at the best tier the gear reliably reaches.</summary>
    Scrips,
    /// <summary>The most gil per delivery, at the best tier the gear reliably reaches.</summary>
    Gil,
    /// <summary>Finish the closest selected delivery title, counting one per accepted collectable.</summary>
    Achievements,
}

/// <summary>Whether a request can be made and delivered, by which class, and the best tier it reliably reaches (0-2).</summary>
/// <param name="Why">Why not, when it can't.</param>
public sealed record DeliveryAbility(bool Possible, int BestTier, uint ClassJob, string? Why = null)
{
    public bool EarnsSecondCurrency { get; init; }
    public IReadOnlyList<int> BagCollectabilities { get; init; } = Array.Empty<int>();
    public bool BagsOnly { get; init; }
    public static DeliveryAbility No(string why) => new(false, 0, 0, why);
}

/// <summary>Deliveries of one request to one client: how many, at which tier, by which class, and what each pays.</summary>
public sealed record PlannedDelivery(ClientWeek Week, DeliveryRequest Request, int Count, int Tier, uint ClassJob, int ScripsEach, byte ScripCurrency, int GilEach)
{
    public DeliveryClient Client => Week.Client;
    public DeliveryKind Kind => Request.Item.Kind;
    /// <summary>First-currency scrips that fit across this client's planned hand-ins.</summary>
    public int ScripsKept { get; init; }
    /// <summary>The collectability the item needs for the tier.</summary>
    public int Collectability => Tier switch { 2 => Request.Item.High, 1 => Request.Item.Mid, _ => Request.Item.Low };
}

/// <summary>The week's plan: the deliveries, and why the other clients get none.</summary>
public sealed record DeliveryPlan(IReadOnlyList<PlannedDelivery> Deliveries, IReadOnlyList<(DeliveryClient Client, string Why)> Skipped)
{
    public int Count => Deliveries.Sum(d => d.Count);
    /// <summary>Crafted requests the planner is still checking with the gear solver.</summary>
    public int Pending { get; init; }
    public string? EmptyReason { get; init; }
    public static readonly DeliveryPlan Empty = new(Array.Empty<PlannedDelivery>(), Array.Empty<(DeliveryClient, string)>());
}

/// <summary>Settings the plan goes by.</summary>
/// <param name="Clients">Clients ticked on the page.</param>
/// <param name="Kinds">Kinds of request this version can make.</param>
/// <param name="PreferCraftGather">Fish only when neither the crafted nor the gathered request can be done.</param>
/// <param name="DeliverAnywayWhileRanking">Under "Rank up", deliver to clients below the top level even when the scrips would go over the cap.</param>
/// <param name="HandInLosingScrips">Allow any included client to receive deliveries that lose scrips, under every goal.</param>
public sealed record DeliveryOptions(DeliveryGoal Goal, IReadOnlySet<uint> Clients, IReadOnlySet<DeliveryKind> Kinds, bool PreferCraftGather,
    bool DeliverAnywayWhileRanking, int ScripCap = 4000, bool HandInLosingScrips = false);

/// <summary>
/// Plans the week's deliveries: one request per client, delivered as often as the goal wants, within the 12 a week
/// (and 6 per client). Ranking up serves lower ranks first. Scrips and gil favour bonus rewards.
/// Delivery titles favour the closest unfinished client.
/// </summary>
public static class DeliveryPlanner
{
    public static bool AllowsScripLoss(DeliveryGoal goal, int rank, bool handInLosingScrips, bool whileRanking)
        => handInLosingScrips || whileRanking && goal == DeliveryGoal.RankUp && rank is > 0 and < DeliveryClient.TopLevel;

    private const string TitleEarned = "title already earned";
    private sealed record Offer(PlannedDelivery Delivery, int FromBags, byte SecondCurrency, int SecondTotal);

    /// <param name="weeks">Every client this week (requests worked out).</param>
    /// <param name="deliverable">Null when the client takes deliveries now; otherwise why not (locked, a story quest first, ...).</param>
    /// <param name="ability">Whether a request can be made and delivered, and how well.</param>
    /// <param name="remaining">Deliveries left this week, all clients together.</param>
    /// <param name="scrips">Scrips held now, by reward currency (special id).</param>
    /// <param name="unavailableClients">Clients whose visit failed in the active title run.</param>
    public static DeliveryPlan Plan(IReadOnlyList<ClientWeek> weeks, Func<ClientWeek, string?> deliverable,
        Func<ClientWeek, DeliveryRequest, DeliveryAbility> ability, int remaining, DeliveryOptions options, IReadOnlyDictionary<byte, int> scrips,
        IReadOnlySet<uint>? unavailableClients = null)
    {
        var titles = options.Goal == DeliveryGoal.Achievements;
        var skipped = new List<(DeliveryClient Client, string Why)>();
        var picks = new List<(ClientWeek Week, (DeliveryRequest Request, DeliveryAbility Ability)[] Choices, int Count, int ToTitle)>();
        foreach (var week in weeks)
        {
            var c = week.Client;
            if (!options.Clients.Contains(c.Id)) continue;
            var toTitle = 0;
            if (titles)
            {
                if (c.TitleGoal is not { Required: > 0 } title) { skipped.Add((c, "no delivery title in the game data")); continue; }
                if (week.TitleDeliveries >= title.Required) { skipped.Add((c, TitleEarned)); continue; }
                if (unavailableClients?.Contains(c.Id) == true) { skipped.Add((c, "the visit failed during this run")); continue; }
                if (week.TitleDeliveries is int done && done >= 0) toTitle = title.Required - done;
            }
            if (deliverable(week) is { } why) { skipped.Add((c, why)); continue; }
            if (titles && toTitle == 0)
            {
                skipped.Add((c, "title progress is unavailable"));
                continue;
            }
            if (week.LeftThisWeek <= 0) { skipped.Add((c, "done for this week")); continue; }
            if (titles && remaining <= 0) { skipped.Add((c, "no deliveries left this week")); continue; }
            if (titles && !week.Maxed && week.ToNextLevel == 0) { skipped.Add((c, "waiting for this client's next satisfaction level")); continue; }

            var possible = week.Requests
                .Where(r => r != null && options.Kinds.Contains(r.Item.Kind))
                .Select(r => (Request: r!, Ability: titles && r!.Reward == null ? DeliveryAbility.No("reward data is unavailable") : ability(week, r!)))
                .ToList();
            var doable = possible.Where(p => p.Ability.Possible).ToList();
            if (!titles && options.PreferCraftGather && doable.Any(p => p.Request.Item.Kind != DeliveryKind.Fish))
                doable = doable.Where(p => p.Request.Item.Kind != DeliveryKind.Fish).ToList();
            if (doable.Count == 0)
            {
                var reason = possible.Select(p => p.Ability.Why).FirstOrDefault(w => w != null)
                             ?? "none of this week's requests can be made yet";
                skipped.Add((c, reason));
                continue;
            }

            var choices = titles ? doable.ToArray() : doable.OrderByDescending(p => p.Request.Bonus)
                .ThenByDescending(p => Value(p.Request, Tier(p.Ability, week, options), options.Goal))
                .ThenBy(p => p.Request.Item.Kind) // crafted before gathered: the components are bought next to the client
                .Take(1).ToArray();
            // The requests change at the next level. Build a fresh plan there.
            var count = (options.Goal is DeliveryGoal.RankUp or DeliveryGoal.Achievements) && !week.Maxed && week.ToNextLevel > 0
                ? Math.Min(week.LeftThisWeek, week.ToNextLevel)
                : week.LeftThisWeek;
            if (titles) count = Math.Min(count, toTitle);
            picks.Add((week, choices, count, toTitle));
        }

        // A title earns one point per hand-in regardless of a request's bonus or collectability.
        var ordered = titles ? picks.OrderBy(p => p.ToTitle).ThenBy(p => p.Week.Client.Id) : picks
            .OrderBy(p => options.Goal == DeliveryGoal.RankUp ? (p.Week.Maxed ? 1 : 0) : 0)
            .ThenByDescending(p => p.Choices[0].Request.Bonus)
            .ThenBy(p => options.Goal == DeliveryGoal.RankUp && !p.Week.Maxed ? p.Week.Rank : 0)
            .ThenBy(p => options.Goal == DeliveryGoal.RankUp && !p.Week.Maxed ? p.Week.Satisfaction : 0)
            .ThenByDescending(p => Value(p.Choices[0].Request, Tier(p.Choices[0].Ability, p.Week, options), options.Goal))
            .ThenBy(p => p.Week.Client.Id);

        var held = new Dictionary<byte, int>(scrips);
        var left = remaining;
        var deliveries = new List<PlannedDelivery>();
        foreach (var (week, choices, count, toTitle) in ordered)
        {
            if (left <= 0) { skipped.Add((week.Client, "no deliveries left this week")); continue; }
            var offers = choices.Select(c => WithinBudget(week, c.Request, c.Ability, Math.Min(count, left), options, held))
                .Where(o => o.Delivery.Count > 0).ToList();
            if (titles && options.PreferCraftGather && offers.Any(o => o.Delivery.Kind != DeliveryKind.Fish))
                offers.RemoveAll(o => o.Delivery.Kind == DeliveryKind.Fish);
            if (offers.Count == 0)
            {
                skipped.Add((week.Client, "its scrips would go over the cap"));
                continue;
            }
            var best = offers.OrderByDescending(o => o.Delivery.Count).ThenByDescending(o => o.FromBags).ThenBy(o => o.Delivery.Kind).First();
            var d = best.Delivery;
            if (d.ScripsKept > 0) held[d.ScripCurrency] = held.GetValueOrDefault(d.ScripCurrency) + d.ScripsKept;
            if (best.SecondTotal > 0) held[best.SecondCurrency] = held.GetValueOrDefault(best.SecondCurrency) + best.SecondTotal;
            deliveries.Add(d);
            left -= d.Count;
            if (titles && left > 0 && d.Count < Math.Min(toTitle, week.LeftThisWeek))
            {
                // Replan before giving allowances to a more distant title if this client can take a different
                // request after a rank change or a switch to an item paying another currency.
                if (d.Count == week.ToNextLevel || choices.Any(c => c.Request != d.Request
                    && WithinBudget(week, c.Request, c.Ability, 1, options, held).Delivery.Count > 0))
                    break;
            }
        }
        var plan = new DeliveryPlan(deliveries, skipped);
        if (!titles || deliveries.Count != 0) return plan;
        var emptyReason = skipped.Count == 0 ? "Choose a client and tick ‘Include in the run’ to work towards their title."
            : skipped.All(s => s.Why == TitleEarned) ? "All selected delivery titles are earned."
            : remaining <= 0 ? "No custom deliveries left this week."
            : "No title deliveries available. " + string.Join(", ", skipped.Where(s => s.Why != TitleEarned).Take(3).Select(s => $"{s.Client.Name} ({s.Why})")) + ".";
        return plan with { EmptyReason = emptyReason };
    }

    private static Offer WithinBudget(ClientWeek week, DeliveryRequest request,
        DeliveryAbility can, int count, DeliveryOptions options, IReadOnlyDictionary<byte, int> held)
    {
        var tier = Tier(can, week, options);
        var pay = request.Reward;
        var times = pay is { BonusMultiplier: > 0 } ? pay.BonusMultiplier / 100.0 : 1.0;
        int Reward(int[]? amounts, int at) => amounts == null ? 0 : (int)Math.Floor(amounts[at] * times);
        var first = pay?.FirstCurrency ?? 0;
        var second = pay?.SecondCurrency ?? 0;
        var titles = options.Goal == DeliveryGoal.Achievements;
        var item = request.Item;
        var bagTiers = titles ? can.BagCollectabilities.Where(c => c >= item.Low).Order()
            .Take(count).Select(c => c >= item.High ? 2 : c >= item.Mid ? 1 : 0).ToArray() : Array.Empty<int>();
        if (titles && can.BagsOnly) count = Math.Min(count, bagTiers.Length);
        var firstRoom = Math.Max(0, options.ScripCap - held.GetValueOrDefault(first));
        var secondRoom = Math.Max(0, options.ScripCap - held.GetValueOrDefault(second));
        var anyway = AllowsScripLoss(options.Goal, week.Rank, options.HandInLosingScrips, options.DeliverAnywayWhileRanking);
        int accepted = 0, firstTotal = 0, secondTotal = 0;
        for (; accepted < count; accepted++)
        {
            // The hand-over picks the lowest qualifying copy in the bags first when working towards a title.
            var actualTier = accepted < bagTiers.Length ? bagTiers[accepted] : tier;
            var primary = Reward(pay?.First, actualTier);
            var secondary = can.EarnsSecondCurrency && second != 0 ? Reward(pay?.Second, actualTier) : 0;
            if (!anyway && (primary > firstRoom - firstTotal || secondary > secondRoom - secondTotal)) break;
            firstTotal += primary;
            secondTotal += secondary;
        }
        var delivery = new PlannedDelivery(week, request, accepted, tier, can.ClassJob, Reward(pay?.First, tier), first, Reward(pay?.Gil, tier))
        { ScripsKept = Math.Min(firstTotal, firstRoom) };
        return new Offer(delivery, Math.Min(accepted, bagTiers.Length), second, Math.Min(secondTotal, secondRoom));
    }

    /// <summary>One accepted item gives the same progress at every tier for a rank or a delivery title.</summary>
    private static int Tier(DeliveryAbility can, ClientWeek week, DeliveryOptions options)
        => options.Goal == DeliveryGoal.Achievements || options.Goal == DeliveryGoal.RankUp && !week.Maxed ? 0 : Math.Clamp(can.BestTier, 0, 2);

    /// <summary>What a delivery is worth for the goal (ranking up: satisfaction, equal for every request of a client).</summary>
    private static double Value(DeliveryRequest r, int tier, DeliveryGoal goal)
    {
        if (r.Reward is not { } pay) return 0;
        var times = pay.BonusMultiplier > 0 ? pay.BonusMultiplier / 100.0 : 1.0;
        return goal switch
        {
            DeliveryGoal.Gil => pay.Gil[tier] * times,
            DeliveryGoal.Scrips => pay.First[tier] * times,
            _ => pay.First[tier] * times,
        };
    }
}
