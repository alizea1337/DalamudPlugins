using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Relics.Logic;

/// <summary>Craft estimates assume top payouts. The base and fishing bait have separate prices.</summary>
internal sealed record RelicNeeds(RelicStage Stage, bool MissingTool, IReadOnlyList<RelicShortfall> Components,
    int CraftsAtBestRating, int MaterialScrips);

internal static class RelicProgress
{
    // The repeatable quests in order. Story quests gate the chain but never advance a class's tool.
    public static IReadOnlyList<uint> SplendorousQuests { get; } = [70267, 70268, 70304, 70305, 70339, 70340];

    /// <summary>Use the exact tools held for one class. A replica or another class's quest completion cannot count.</summary>
    public static RelicNeeds? Next(IReadOnlyList<RelicStage> stages, IReadOnlyDictionary<uint, int> held,
        IReadOnlyList<RatedItem> collectables)
    {
        var completed = stages.Where(s => held.GetValueOrDefault(s.Tool) > 0).Select(s => s.Number).DefaultIfEmpty().Max();
        var next = stages.Where(s => s.Number > completed).MinBy(s => s.Number);
        if (next == null) return null;

        var missing = next.Components.Select(c => c.Missing(held.GetValueOrDefault(c.Item), collectables)).ToArray();
        int crafts = 0, scrips = 0;
        foreach (var need in missing)
        {
            if (need.Component.Sources is not [{ Recipe: { } recipe } source]) continue;
            var best = source.Rating.Payout(int.MaxValue);
            var count = (need.ToProduce + best - 1) / best;
            crafts += count;
            var material = recipe.SelectMaterial;
            var perCraft = recipe.Ingredients.Single(i => i.ItemId == material.Item).Amount;
            scrips += Math.Max(0, count * perCraft - held.GetValueOrDefault(material.Item)) * material.Cost;
        }
        return new(next, held.GetValueOrDefault(next.Previous) <= 0, missing, crafts, scrips);
    }
}
