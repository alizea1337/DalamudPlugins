using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Relics.Logic;

/// <summary>Plan backwards from 60, crediting actual payouts. Exchange ready copies first, then re-read.</summary>
internal sealed record ResplendentWork(int Crafts, int MaterialA, RelicComponent? Next, bool Buy, IReadOnlyList<RelicHold> Holds)
{
    internal const int Batch = 5;

    internal static ResplendentWork Plan(RelicStage stage, IReadOnlyDictionary<uint, int> held, IReadOnlyList<RatedItem> copies,
        RelicRunState? run = null)
    {
        var holds = new List<RelicHold>();
        var wanted = stage.Components.Single().Quantity;
        void Hold(uint item, int count, bool collectable = false)
        {
            if (count > 0) holds.Add(new(item, count, collectable));
        }
        var crafts = 0;
        RelicComponent? trade = null, make = null;
        for (var i = 2; i >= 0 && wanted > 0; --i)
        {
            var tier = stage.Conversions[i];
            var source = tier.Sources.Single();
            var have = held.GetValueOrDefault(tier.Item);
            var missing = Math.Max(0, wanted - have);
            Hold(tier.Item, Math.Min(wanted, have));
            var payable = 0;
            var saved = 0;
            foreach (var copy in copies.Where(r => r.Item == source.Item).OrderByDescending(r => r.Rating))
            {
                if (payable == missing) break;
                var reward = source.Rating.Payout(copy.Rating);
                if (reward <= 0 || RelicQuality.Review(source.Item, copy.Rating, source.Rating) is { } low
                    && run?.Keeping(low) == true) continue;
                var take = Math.Min(copy.Count, (missing - payable + reward - 1) / reward);
                payable = Math.Min(missing, payable + take * reward);
                saved += take;
            }
            Hold(source.Item, saved, collectable: true);
            if (payable > 0) trade ??= tier with { Quantity = have + payable };
            var best = source.Rating.Payout(int.MaxValue);
            var count = (missing - payable + best - 1) / best;
            crafts += count;
            var input = source.Recipe!.Ingredients.Single(a => a.ItemId > 19);
            var available = held.GetValueOrDefault(input.ItemId);
            var batch = Math.Min(count, Math.Min(Batch, available / input.Amount));
            if (batch > 0) make ??= tier with { Quantity = have + Math.Min(missing, batch * best) };
            wanted = count * input.Amount;
            if (i == 0)
            {
                Hold(input.ItemId, Math.Min(available, wanted));
                wanted = Math.Max(0, wanted - available);
            }
        }
        return new(crafts, wanted, trade ?? make, trade == null && make == null && wanted > 0, holds);
    }
}
