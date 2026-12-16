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

internal enum BaseRow { Wait, Ready, Changed }

public sealed record RelicPurchase(uint Item, uint Shop, uint Currency, int Cost, uint RequiredQuest)
{
    public int Row { get; init; } = -1;

    internal static bool PurpleScrips(int mode, uint cost, bool crafter) => mode == 4 && cost == (crafter ? 2u : 4u);

    internal BaseRow CheckRow(bool loaded, ExchangeRow? row) => !loaded ? BaseRow.Wait
        : row is { Units: 1 } live && live.Index == Row && live.Item == Item && live.Currency == Currency && live.Price == Cost
            ? BaseRow.Ready : BaseRow.Changed;

    internal string? Problem(int? balance, int limit, long spent)
    {
        if (Cost <= 0 || Currency == 0 || Shop == 0 || Item == 0)
            return L("Check the starting tool and its price at the exchange.");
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

internal sealed record RelicCollectable(uint Item, RelicRating Rating, uint RequiredQuest = 0, RelicRecipe? Recipe = null, int Tab = 0);

internal sealed record RelicStage(int Number, uint Quest, uint Npc, uint Previous, uint Tool, uint ItemLevel,
    IReadOnlyList<uint> StoryGates, IReadOnlyList<RelicComponent> Components);

internal sealed record RelicLine(uint ClassJob, RelicPurchase Base, IReadOnlyList<RelicStage> Stages, RelicPurchase? Bait);

internal readonly record struct RatedItem(uint Item, int Rating, int Count = 1);

/// <summary>Both counts are in component units. Held collectables still need exchanging before delivery.</summary>
internal sealed record RelicShortfall(RelicComponent Component, int ToHandIn, int ToProduce);

/// <summary>One required item. No sources means direct gathering. Multiple sources share this one quota.</summary>
internal sealed record RelicComponent(uint Item, int Quantity, IReadOnlyList<RelicCollectable> Sources)
{
    public RelicShortfall Missing(int held, IReadOnlyList<RatedItem> collectables)
    {
        var shortfall = Math.Max(0, Quantity - Math.Max(0, held));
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
