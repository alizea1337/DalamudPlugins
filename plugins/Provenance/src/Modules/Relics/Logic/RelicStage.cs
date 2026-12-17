using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Run;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Relics.Logic;

/// <summary>Quinnana pays the highest qualifying band. Some two-band rows still have a third reward.</summary>
internal readonly record struct RelicRating(int Low, int Mid, int High, int RewardLow, int RewardMid, int RewardHigh)
{
    public int Wanted => High > 0 ? High : Mid > 0 ? Mid : Low;

    public int Payout(int rating) =>
        High > 0 && rating >= High ? RewardHigh :
        Mid > 0 && rating >= Mid ? RewardMid :
        Low > 0 && rating >= Low ? RewardLow : 0;
}

internal readonly record struct RelicGilLimits(int Current, int Security = 0, uint UnitCap = 0)
{
    internal int Effective => RelicRunState.Allowance(Current, Security);
}

internal enum BaseRow { Wait, Ready, Changed }

public sealed record RelicPurchase(uint Item, uint Shop, uint Currency, int Cost, uint RequiredQuest)
{
    public int Row { get; init; } = -1;

    public uint Company { get; init; }
    public uint Rank { get; init; }
    public int Category { get; init; }
    public uint Achievement { get; init; }
    internal bool Gil => Currency == 1;
    internal static bool EmptyReward(uint item, uint count) => item == 0 && count <= 1;
    internal static bool EmptyReward(uint item, uint count, uint first, uint expectedTool) =>
        EmptyReward(item, count) && (count == 0 || expectedTool != 0 && first == expectedTool);
    internal static bool PurpleScrips(int mode, uint cost, bool crafter) => mode == 4 && cost == (crafter ? 2u : 4u);

    internal int PrototypeIndex(int count, Func<int, (uint Item, long Cost)> read)
    {
        var match = -1;
        for (var i = 0; i < count; ++i)
        {
            if (read(i) != (Item, Cost)) continue;
            if (match >= 0) return -1;
            match = i;
        }
        return match;
    }

    internal BaseRow CheckRow(bool loaded, ExchangeRow? row) => !loaded ? BaseRow.Wait
        : row is { Units: 1 } live && live.Index == Row && live.Item == Item && live.Currency == Currency && live.Price == Cost
            ? BaseRow.Ready : BaseRow.Changed;

    internal string? Problem(int? balance, int limit, long spent, int security = 0, uint unitCap = 0)
    {
        if (Cost <= 0 || Currency == 0 || Shop == 0 || Item == 0)
            return L("Check the starting tool and its price at the exchange.");
        if (Gil)
        {
            if (balance == null) return L("Wait for your gil balance to load.");
            if (balance < Cost) return L($"You need {Cost - balance.Value:N0} more gil for this starting tool.");
            if (unitCap > 0 && Cost > unitCap)
                return L($"Vendor price {Cost:N0} gil is above your cap of {unitCap:N0} (Settings, General)");
            return RelicRunState.VendorProblem(spent + Cost, limit, security);
        }
        if (balance == null) return L("Wait for your Purple Scrip balance to load.");
        if (balance < Cost) return L($"You need {Cost - balance.Value:N0} more Purple Scrips for this starting tool.");
        if (spent + Cost > limit)
            return L($"The starting tool costs {Cost:N0} Purple Scrips. Raise \"Purple Scrips for relic bases per run\" by {spent + Cost - limit:N0} to cover it.");
        return null;
    }

    public string Instruction(string item, string vendor, string currency) => Cost <= 0
        ? L($"You need {item} for this upgrade.")
        : L($"Buy {item} from {vendor} yourself. The listed price is {Cost:N0} {currency}.");
}

internal sealed record RelicRecipe(uint Id, bool Expert, IReadOnlyList<Ingredient> Ingredients, RelicPurchase? SelectMaterial);

internal sealed record RelicCollectable(uint Item, RelicRating Rating, uint RequiredQuest = 0, RelicRecipe? Recipe = null, int Tab = 0, uint Shop = 0);

internal readonly record struct RelicCounter(uint Npc, uint Handler, uint? Target = null)
{
    public uint Shop => Target ?? Handler;
}

internal sealed record RelicStage(int Number, uint Quest, uint Npc, uint Previous, uint Tool, uint ItemLevel,
    IReadOnlyList<uint> StoryGates, IReadOnlyList<RelicComponent> Components)
{
    public RelicSeries Series { get; init; }
    public uint Shop { get; init; }
    public int Row { get; init; } = -1;
    public uint RequiredTool { get; init; } = Previous;
    // Unlike alternative sources for one component, these quotas can fill the bags before both are met.
    public uint Book { get; init; }
    private readonly IReadOnlyList<RelicComponent>? tiers;
    public IReadOnlyList<RelicComponent> Conversions { get => tiers ?? Components; init => tiers = value; }
    internal bool SplitQuotas => Series == RelicSeries.Resplendent || Series == RelicSeries.Skysteel && Components.Count > 1
        && Components.All(c => c.Sources.Count > 0);
    public uint StartGate { get; init; }
    public uint Trader { get; init; } = RelicTrack.Quinnana;
    internal string? ExchangeProblem { get; private init; }
    internal string? MaterialProblem => Series == RelicSeries.Skysteel &&
        Components.Select(c => c.CraftingRecipe).FirstOrDefault(r => r is { SelectMaterial: null }) is { } recipe
            ? L($"Couldn’t verify the material price for recipe {recipe.Id}.") : null;

    // A stage can use both a collectables counter and a barter. Prove the host of each before travel.
    internal RelicStage AtCounters(IReadOnlyList<RelicCounter> counters)
    {
        var shops = Conversions.SelectMany(c => c.Sources).Select(s => s.Shop)
            .Concat(Components.Select(c => c.Barter).OfType<RelicBarter>().Select(b => b.Shop));
        if (Shop != 0) shops = shops.Append(Shop);
        foreach (var id in shops.Distinct())
        {
            if (id == 0)
                return this with { Trader = 0, ExchangeProblem = L($"Couldn’t find the exchange for stage {Number}.") };
            var matches = counters.Where(c => c.Shop == id).Select(c => c.Npc).Distinct().ToArray();
            if (matches.Length != 1 || matches[0] != Trader)
                return this with { Trader = 0, ExchangeProblem = L($"Couldn’t verify the vendor for shop {id} at stage {Number}.") };
        }
        return this;
    }
}

internal sealed record RelicLine(uint ClassJob, RelicPurchase Base, IReadOnlyList<RelicStage> Stages, RelicPurchase? Bait)
{
    public uint BookItem { get; init; }
    public RelicPurchase? Recovery { get; init; }
    public IReadOnlyList<RelicPurchase> Supplies { get; init; } = [];
    public RelicStage? Shortcut => Recovery is not { } sale ? null : Stages[^1] with
    {
        Previous = 0, RequiredTool = 0, Shop = sale.Shop, Row = sale.Row, Components = [], Book = 0,
    };
    public IEnumerable<RelicStage> Routes => Shortcut is { } stage ? Stages.Append(stage) : Stages;
    public RelicTrack Track => RelicTrack.For(Stages[0].Series);
}

internal readonly record struct RatedItem(uint Item, int Rating, int Count = 1);

internal sealed record RelicBarter(uint Shop, int Row, uint Item, int PerComponent, bool Diadem = false, RelicCost? Extra = null);
internal sealed record RelicBatch(RelicBarter Cost, uint Output, int Count)
{
    public int Units => checked(Count * Cost.PerComponent);
}

/// <summary>ToHandIn counts components. For a fixed-rate barter ToProduce counts missing raw units.</summary>
internal sealed record RelicShortfall(RelicComponent Component, int ToHandIn, int ToProduce);

/// <summary>Multiple collectable sources share one component quota.</summary>
internal sealed record RelicComponent(uint Item, int Quantity, IReadOnlyList<RelicCollectable> Sources,
    bool Hq = false, RelicRecipe? Recipe = null, RelicBarter? Barter = null)
{
    internal bool EitherQuality { get; init; }
    internal RelicRecipe? CraftingRecipe => Recipe ?? Sources.FirstOrDefault()?.Recipe;

    public RelicShortfall Missing(int held, IReadOnlyList<RatedItem> collectables, int raw = 0)
    {
        var shortfall = Math.Max(0, Quantity - Math.Max(0, held));
        if (Barter != null) return new(this, shortfall, Math.Max(0, shortfall * Barter.PerComponent - raw));
        var remaining = shortfall;
        foreach (var stack in collectables)
        {
            if (remaining == 0) break;
            if (stack.Count <= 0 || Sources.FirstOrDefault(s => s.Item == stack.Item) is not { } source) continue;
            remaining -= Math.Min(remaining, stack.Count * source.Rating.Payout(stack.Rating));
        }
        return new(this, shortfall, remaining);
    }
}
