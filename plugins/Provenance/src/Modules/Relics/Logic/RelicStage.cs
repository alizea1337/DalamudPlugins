using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;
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

internal sealed record RelicPurchase(uint Item, uint Shop, uint Currency, int Cost, uint RequiredQuest)
{
    public string Instruction(string item, string vendor, string currency) =>
        L($"Buy {item} from {vendor} yourself. The listed price is {Cost:N0} {currency}.");
}

internal sealed record RelicRecipe(uint Id, bool Expert, IReadOnlyList<Ingredient> Ingredients, RelicPurchase SelectMaterial);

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
