using System.Collections.Generic;

namespace Provenance.Core.Logic.Gathering;

/// <summary>
/// Items dropped at a node group for the run: every known spot of theirs was reached and empty, round after round (0.36.2
/// report: Birch Log, tied to one of its group's six points). Seeing the item's own node overrides a drop for that visit.
/// Seeing or gathering a different point in the group does not justify another blind trip to the dropped item.
/// </summary>
internal sealed class GatheringDrops
{
    private readonly HashSet<(uint Item, uint Group)> dropped = new();

    public void Drop(uint item, uint group) => dropped.Add((item, group));

    /// <summary>The item is left out at the group: dropped, and its node not in view right now.</summary>
    public bool Blocks(uint item, uint group, bool nodeInView) => !nodeInView && dropped.Contains((item, group));

    public void Clear() => dropped.Clear();
}
