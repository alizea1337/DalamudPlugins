using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Catalog;
using static Provenance.Core.Logic.Text.Loc;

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
    public bool CanHandInAs(uint currentJob, int currentLevel) => currentJob == ClassJob && currentLevel >= Client.LevelUnlock;
    /// <summary>First-currency scrips that fit across this client's planned hand-ins.</summary>
    public int ScripsKept { get; init; }
    public int SecondScripsKept { get; init; }
    internal void CreditScrips(Dictionary<byte, int> balances)
    {
        if (ScripsKept > 0) balances[ScripCurrency] = balances.GetValueOrDefault(ScripCurrency) + ScripsKept;
        if (SecondScripsKept > 0 && Request.Reward is { } reward)
            balances[reward.SecondCurrency] = balances.GetValueOrDefault(reward.SecondCurrency) + SecondScripsKept;
    }
    /// <summary>The collectability the item needs for the tier.</summary>
    public int Collectability => Tier switch { 2 => Request.Item.High, 1 => Request.Item.Mid, _ => Request.Item.Low };
}

/// <summary>The week's plan: the deliveries, and why the other clients get none.</summary>
public sealed record DeliveryPlan(IReadOnlyList<PlannedDelivery> Deliveries, IReadOnlyList<(DeliveryClient Client, string Why)> Skipped)
{
    public int Count => Deliveries.Sum(d => d.Count);
    public IReadOnlyDictionary<byte, int> ScripsKept()
    {
        var totals = new Dictionary<byte, int>();
        foreach (var delivery in Deliveries) delivery.CreditScrips(totals);
        return totals;
    }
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
/// Plans the week's requests for each client, within the 12 a week
/// (and 6 per client). Ranking up serves lower ranks first. Scrips and gil favour bonus rewards.
/// Delivery titles favour the closest unfinished client.
/// </summary>
public static class DeliveryPlanner
{
    /// <summary>How many of <paramref name="need"/> crafts the crystals cover (each: the copies free to use, how many a craft takes).</summary>
    public static int CraftsFromCrystals(int need, IEnumerable<(int Free, int PerCraft)> crystals)
        => crystals.Aggregate(need, (possible, c) => Math.Min(possible, Math.Max(0, c.Free) / Math.Max(1, c.PerCraft)));

    /// <summary>How many of an ingredient to buy for <paramref name="crafts"/> crafts, with <paramref name="free"/> free to use in the bags.</summary>
    public static int ToBuy(int perCraft, int crafts, int free) => Math.Max(0, perCraft * crafts - free);

    /// <summary>Where to walk for the vendor of a client's components: its own spot when the shipped table has it in the client's zone, else the client's.</summary>
    public static NpcPlace VendorSpot(uint clientTerritory, Vector2 client, NpcPlace? shipped)
        => shipped is { } spot && spot.Territory == clientTerritory ? spot : new(clientTerritory, client);

    public static bool AllowsScripLoss(DeliveryGoal goal, int rank, bool handInLosingScrips, bool whileRanking)
        => handInLosingScrips || whileRanking && goal == DeliveryGoal.RankUp && rank is > 0 and < DeliveryClient.TopLevel;

    public static bool PickHighestCollectability(DeliveryGoal goal) => goal is DeliveryGoal.Scrips or DeliveryGoal.Gil;

    private static string TitleEarned => L("title already earned");
    private sealed record Pick(ClientWeek Week, (DeliveryRequest Request, DeliveryAbility Ability)[] Choices, int Count, int ToTitle);
    private sealed record Offer(PlannedDelivery Delivery, int FromBags, bool LosesScrips)
    {
        public int Kept => Delivery.ScripsKept + Delivery.SecondScripsKept;

        public int KeptAt(IReadOnlyDictionary<byte, int> balances, int cap)
        {
            int Fits(byte currency, int amount) => Math.Min(amount, Math.Max(0, cap - balances.GetValueOrDefault(currency)));
            return Fits(Delivery.ScripCurrency, Delivery.ScripsKept)
                + Fits(Delivery.Request.Reward?.SecondCurrency ?? 0, Delivery.SecondScripsKept);
        }
    }
    private sealed record ScripChoice(Offer Single, Offer? TwoCopies);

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
        var scripsAtCap = options.Goal == DeliveryGoal.Scrips && options.HandInLosingScrips;
        var skipped = new List<(DeliveryClient Client, string Why)>();
        var picks = new List<Pick>();
        foreach (var week in weeks)
        {
            var c = week.Client;
            if (!options.Clients.Contains(c.Id)) continue;
            var toTitle = 0;
            if (titles)
            {
                if (c.TitleGoal is not { Required: > 0 } title) { skipped.Add((c, L("no delivery title in the game data"))); continue; }
                if (week.TitleDeliveries >= title.Required) { skipped.Add((c, TitleEarned)); continue; }
                if (unavailableClients?.Contains(c.Id) == true) { skipped.Add((c, L("the visit failed during this run"))); continue; }
                if (week.TitleDeliveries is int done && done >= 0) toTitle = title.Required - done;
            }
            if (deliverable(week) is { } why) { skipped.Add((c, why)); continue; }
            if (titles && toTitle == 0)
            {
                skipped.Add((c, L("title progress is unavailable")));
                continue;
            }
            if (week.LeftThisWeek <= 0) { skipped.Add((c, L("done for this week"))); continue; }
            if (titles && remaining <= 0) { skipped.Add((c, L("no deliveries left this week"))); continue; }
            if (titles && !week.Maxed && week.ToNextLevel == 0) { skipped.Add((c, L("waiting for this client's next satisfaction level"))); continue; }

            var possible = week.Requests
                .Where(r => r != null && options.Kinds.Contains(r.Item.Kind))
                .Select(r => (Request: r!, Ability: titles && r!.Reward == null ? DeliveryAbility.No(L("reward data is unavailable")) : ability(week, r!)))
                .ToList();
            var doable = possible.Where(p => p.Ability.Possible).ToList();
            if (!titles && options.PreferCraftGather && doable.Any(p => p.Request.Item.Kind != DeliveryKind.Fish))
                doable = doable.Where(p => p.Request.Item.Kind != DeliveryKind.Fish).ToList();
            if (doable.Count == 0)
            {
                var reason = possible.Select(p => p.Ability.Why).FirstOrDefault(w => w != null)
                             ?? L("none of this week's requests can be made yet");
                skipped.Add((c, reason));
                continue;
            }

            var choices = titles || scripsAtCap ? doable.ToArray() : doable.OrderByDescending(p => p.Request.Bonus)
                .ThenByDescending(p => Value(p.Request, Tier(p.Ability, week, options), options.Goal))
                .ThenBy(p => p.Request.Item.Kind) // crafted before gathered: the components are bought next to the client
                .Take(1).ToArray();
            // The requests change at the next level. Build a fresh plan there.
            var count = (options.Goal is DeliveryGoal.RankUp or DeliveryGoal.Achievements || scripsAtCap) && !week.Maxed && week.ToNextLevel > 0
                ? Math.Min(week.LeftThisWeek, week.ToNextLevel)
                : week.LeftThisWeek;
            if (titles) count = Math.Min(count, toTitle);
            picks.Add(new Pick(week, choices, count, toTitle));
        }

        if (scripsAtCap) return PlanScripsAtCap(picks, skipped, remaining, options, scrips);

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
            if (left <= 0) { skipped.Add((week.Client, L("no deliveries left this week"))); continue; }
            var offers = choices.Select(c => WithinBudget(week, c.Request, c.Ability, Math.Min(count, left), options, held))
                .Where(o => o.Delivery.Count > 0).ToList();
            if (titles && options.PreferCraftGather && offers.Any(o => o.Delivery.Kind != DeliveryKind.Fish))
                offers.RemoveAll(o => o.Delivery.Kind == DeliveryKind.Fish);
            if (offers.Count == 0)
            {
                skipped.Add((week.Client, L("its scrips would go over the cap")));
                continue;
            }
            var best = offers.OrderByDescending(o => o.Delivery.Count).ThenByDescending(o => o.FromBags).ThenBy(o => o.Delivery.Kind).First();
            var d = best.Delivery;
            d.CreditScrips(held);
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
        var notDone = string.Join(", ", skipped.Where(s => s.Why != TitleEarned).Take(3).Select(s => $"{s.Client.Name} ({s.Why})"));
        var emptyReason = skipped.Count == 0 ? L("Choose a client and tick ‘Include in the run’ to work towards their title.")
            : skipped.All(s => s.Why == TitleEarned) ? L("All selected delivery titles are earned.")
            : remaining <= 0 ? L("No custom deliveries left this week.")
            : L($"No title deliveries available. {notDone}.");
        return plan with { EmptyReason = emptyReason };
    }

    // At most twelve choices. After each allowance the best paying request can move to another purse,
    // including the same client's other request. Keep the usual bonus order while the rewards fit.
    private static DeliveryPlan PlanScripsAtCap(List<Pick> picks, List<(DeliveryClient Client, string Why)> skipped,
        int remaining, DeliveryOptions options, IReadOnlyDictionary<byte, int> scrips)
    {
        var held = new Dictionary<byte, int>(scrips);
        var perClient = new Dictionary<uint, int>();
        var batches = new Dictionary<(uint Client, DeliveryKind Kind), PlannedDelivery>();
        for (var allowance = 0; allowance < remaining; allowance++)
        {
            var anotherAllowance = allowance + 1 < remaining;
            var offers = new List<ScripChoice>();
            foreach (var pick in picks)
            {
                var id = pick.Week.Client.Id;
                var clientLeft = pick.Count - perClient.GetValueOrDefault(id);
                if (clientLeft <= 0) continue;
                foreach (var (request, ability) in pick.Choices)
                {
                    var used = batches.GetValueOrDefault((id, request.Item.Kind))?.Count ?? 0;
                    var single = WithinBudget(pick.Week, request, ability, 1, options, held, used);
                    var two = anotherAllowance && clientLeft >= 2
                        ? WithinBudget(pick.Week, request, ability, 2, options, held, used) : null;
                    offers.Add(new ScripChoice(single, two));
                }
            }
            if (offers.Count == 0) break;
            var d = PickScripHandIn(offers, held, options.ScripCap, anotherAllowance);
            d.CreditScrips(held);
            var key = (d.Client.Id, d.Kind);
            var previous = batches.GetValueOrDefault(key);
            batches[key] = d with
            {
                Count = (previous?.Count ?? 0) + 1,
                ScripsKept = (previous?.ScripsKept ?? 0) + d.ScripsKept,
                SecondScripsKept = (previous?.SecondScripsKept ?? 0) + d.SecondScripsKept,
            };
            perClient[d.Client.Id] = perClient.GetValueOrDefault(d.Client.Id) + 1;
        }
        foreach (var pick in picks.Where(p => !perClient.ContainsKey(p.Week.Client.Id)))
            skipped.Add((pick.Week.Client, L("no deliveries left this week")));
        return new DeliveryPlan(batches.Values.ToList(), skipped);
    }

    private static PlannedDelivery PickScripHandIn(List<ScripChoice> choices, Dictionary<byte, int> held, int cap, bool anotherAllowance)
    {
        var capped = choices.Any(c => c.Single.LosesScrips || c.TwoCopies?.LosesScrips == true);
        var scores = new List<(Offer Offer, int PairKept, int OtherPurse)>(choices.Count);
        foreach (var choice in choices)
        {
            var first = choice.Single;
            var pairKept = choice.TwoCopies?.Kept ?? first.Kept;
            var otherPurse = 0;
            if (anotherAllowance)
            {
                var after = new Dictionary<byte, int>(held);
                first.Delivery.CreditScrips(after);
                foreach (var other in choices)
                {
                    if (ReferenceEquals(choice, other)) continue;
                    var next = other.Single;
                    if (next.Delivery.Client.Id == first.Delivery.Client.Id)
                    {
                        if (next.Delivery.ScripCurrency != first.Delivery.ScripCurrency)
                            otherPurse = Math.Max(otherPurse, next.Kept);
                        if (choice.TwoCopies == null) continue; // This is the client's last allowance.
                    }
                    var nextKept = next.KeptAt(after, cap);
                    capped |= nextKept < next.Kept;
                    pairKept = Math.Max(pairKept, first.Kept + nextKept);
                }
            }
            scores.Add((first, pairKept, otherPurse));
        }
        // A flexible client's last allowance can earn more in the other purse when another client fills this one.
        return scores.OrderByDescending(s => capped ? s.PairKept : 0).ThenByDescending(s => capped ? s.Offer.Kept : 0)
            .ThenBy(s => capped ? s.OtherPurse : 0).ThenByDescending(s => s.Offer.Delivery.Request.Bonus)
            .ThenByDescending(s => s.Offer.Delivery.ScripsEach).ThenBy(s => s.Offer.Delivery.Client.Id)
            .ThenBy(s => s.Offer.Delivery.Kind).First().Offer.Delivery;
    }

    private static Offer WithinBudget(ClientWeek week, DeliveryRequest request,
        DeliveryAbility can, int count, DeliveryOptions options, IReadOnlyDictionary<byte, int> held, int copiesUsed = 0)
    {
        var tier = Tier(can, week, options);
        var pay = request.Reward;
        var times = pay is { BonusMultiplier: > 0 } ? pay.BonusMultiplier / 100.0 : 1.0;
        int Reward(int[]? amounts, int at) => amounts == null ? 0 : (int)Math.Floor(amounts[at] * times);
        var first = pay?.FirstCurrency ?? 0;
        var second = pay?.SecondCurrency ?? 0;
        var titles = options.Goal == DeliveryGoal.Achievements;
        var item = request.Item;
        int[] bagTiers = [];
        if (can.BagCollectabilities.Count > 0)
        {
            var stock = can.BagCollectabilities.Where(c => c >= item.Low);
            bagTiers = (PickHighestCollectability(options.Goal) ? stock.OrderDescending() : stock.Order())
                .Skip(copiesUsed).Take(count).Select(c => c >= item.High ? 2 : c >= item.Mid ? 1 : 0).ToArray();
        }
        if (titles && can.BagsOnly) count = Math.Min(count, bagTiers.Length);
        var firstRoom = Math.Max(0, options.ScripCap - held.GetValueOrDefault(first));
        var secondRoom = Math.Max(0, options.ScripCap - held.GetValueOrDefault(second));
        var anyway = AllowsScripLoss(options.Goal, week.Rank, options.HandInLosingScrips, options.DeliverAnywayWhileRanking);
        int accepted = 0, firstTotal = 0, secondTotal = 0;
        for (; accepted < count; accepted++)
        {
            var actualTier = accepted < bagTiers.Length ? bagTiers[accepted] : tier;
            var primary = Reward(pay?.First, actualTier);
            var secondary = can.EarnsSecondCurrency && second != 0 ? Reward(pay?.Second, actualTier) : 0;
            if (!anyway && (primary > firstRoom - firstTotal || secondary > secondRoom - secondTotal)) break;
            firstTotal += primary;
            secondTotal += secondary;
        }
        var delivery = new PlannedDelivery(week, request, accepted, tier, can.ClassJob, Reward(pay?.First, tier), first, Reward(pay?.Gil, tier))
        { ScripsKept = Math.Min(firstTotal, firstRoom), SecondScripsKept = Math.Min(secondTotal, secondRoom) };
        return new Offer(delivery, Math.Min(accepted, bagTiers.Length), firstTotal > firstRoom || secondTotal > secondRoom);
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
