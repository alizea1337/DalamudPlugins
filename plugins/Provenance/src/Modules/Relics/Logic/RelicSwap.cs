using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Run;

namespace Provenance.Modules.Relics.Logic;

internal readonly record struct RelicCost(uint Item, uint Count, bool Hq = false)
{
    // AgentShop may expose the base ID even for a sheet cost marked HQ. The source and receipt
    // are always checked against that exact quality, independently of the displayed ID.
    public bool Is(uint? id) => id == Item || Hq && id == Item + 1_000_000;
}

/// <summary>The parent lists costs per purchase. Its confirmation must show the exact batch totals.</summary>
internal sealed record RelicSwap(uint Shop, int Row, uint Item, int Quantity, IReadOnlyList<RelicCost> Costs)
{
    public static RelicSwap Upgrade(RelicStage stage) => new(stage.Shop, stage.Row, stage.Tool, 1,
        [.. stage.Previous == 0 ? System.Array.Empty<RelicCost>() : new[] { new RelicCost(stage.Previous, 1) },
         .. stage.Components.Select(c => new RelicCost(c.Item, (uint)c.Quantity, c.Hq || c.EitherQuality))]);

    public static RelicSwap Components(RelicBatch batch) => new(batch.Cost.Shop, batch.Cost.Row, batch.Output,
        batch.Count, batch.Cost.Extra is { } extra
            ? [new(batch.Cost.Item, (uint)batch.Cost.PerComponent), extra]
            : [new(batch.Cost.Item, (uint)batch.Cost.PerComponent)]);

    public bool Matches(int index, uint item, uint units, IReadOnlyList<RelicCost> costs)
    {
        if (Shop == 0 || Row < 0 || index != Row || item != Item || units != 1 || Quantity is < 1 or > 99
            || Costs.Count is < 1 or > 3 || costs.Count != Costs.Count) return false;
        for (var i = 0; i < costs.Count; i++)
            if (!Costs[i].Is(costs[i].Item) || costs[i].Count != Costs[i].Count) return false;
        return true;
    }

    // The gearset warning doesn't name the item. Require a live link to our shop or its confirmed dialog.
    public bool OwnsPrompt(int selected, ushort shop, ushort dialog, uint agentShop, uint agentDialog,
        ushort parent, ushort blocked) =>
        shop != 0 && dialog != 0 && selected == Row && agentShop == shop && (agentDialog == 0 || agentDialog == dialog)
        && (parent == shop || blocked == shop || parent == dialog || blocked == dialog);

    public bool Confirms(IReadOnlyList<DialogValue> values)
    {
        if (values.Count != 35 || values[8].Number != Item || !values[9].Empty || !values[19].Empty
            || values[18].Number is not uint count || (count == 0 ? 1 : count) != Quantity) return false;
        for (var i = 0; i < 3; i++)
        {
            var cost = values[23 + i];
            var total = values[29 + i];
            if (i >= Costs.Count)
            {
                if (!cost.Empty || !total.Empty) return false;
            }
            else if (!Costs[i].Is(cost.Number) || total.Number != Costs[i].Count * Quantity) return false;
        }
        return true;
    }
}
