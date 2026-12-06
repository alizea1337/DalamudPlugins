using System.Collections.Generic;

namespace Provenance.Core.Logic.Gathering;

/// <summary>
/// Items dropped at a node group for the run: every known spot of theirs was reached and empty, round after round (0.36.2
/// report: Birch Log, tied to one of its group's six points). A regular node moves to another of its group's points when it is
/// gathered, so a drop holds only until then: gathering any node of the group lifts its drops, and the item's node seen in view
/// overrides the drop at once.
/// </summary>
internal sealed class GatheringDrops
{
    private readonly HashSet<(uint Item, uint Group)> dropped = new();

    public void Drop(uint item, uint group) => dropped.Add((item, group));

    /// <summary>The item is left out at the group: dropped, and its node not in view right now.</summary>
    public bool Blocks(uint item, uint group, bool nodeInView) => !nodeInView && dropped.Contains((item, group));

    /// <summary>A node of the group was gathered: it moves on, maybe to a point of a dropped item's. The items no longer dropped.</summary>
    public List<uint> GroupGathered(uint group)
    {
        var lifted = new List<uint>();
        foreach (var d in dropped)
            if (d.Group == group) lifted.Add(d.Item);
        dropped.RemoveWhere(d => d.Group == group);
        return lifted;
    }

    public void Clear() => dropped.Clear();
}
