using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Run;

namespace Provenance.Modules.Diadem.Logic;

/// <summary>Two raw Skysteel exchanges. The sheets still file their six central-island points under 901.
/// Only a matching relic request can use these approaches, and only in the current duty.</summary>
internal sealed class SkysteelRoute
{
    public const uint Quest = 69519;
    public DiademTarget Target { get; }
    public uint Tool { get; }
    public IReadOnlyList<DiademNode> Points { get; }

    private SkysteelRoute(DiademTarget target, uint tool, DiademNode[] points) => (Target, Tool, Points) = (target, tool, points);

    public static SkysteelRoute? For(DiademRequest? request, IReadOnlyList<DiademNode> candidates, Func<uint, string> name)
    {
        if (request is not { Inspected: false, Stay: false, Held: 0, Count: > 0 } order) return null;
        var (job, group, first) = (order.ItemId, order.MainHand) switch
        {
            (31769, 30302) => (16u, 803u, 33843u), // Oddly Delicate Raw Jade, Skysung Pickaxe
            (31767, 30301) => (17u, 806u, 33852u), // Oddly Delicate Birch Log, Skysung Hatchet
            _ => (0u, 0u, 0u),
        };
        if (job == 0) return null;
        var points = candidates.Where(n => n.Territory == 901 && n.Point >= first && n.Point < first + 3 &&
            n.Job == job && n.Base == group && n.Weather == 0 && n.Positions.Count > 0 &&
            n.Slots is [var slot] && slot.Item == order.ItemId).ToArray();
        if (points.Length != 3 || points.DistinctBy(n => n.Point).Count() != 3) return null;
        var level = points.Max(n => n.Slots[0].Level);
        return new(new(order.ItemId, name(order.ItemId), job, level, 0, 0), order.MainHand, points);
    }

    public bool CanGather(uint territory, uint job, uint acceptedAs, bool wearingTool)
        => territory == DiademNodes.CurrentTerritory && job == Target.Job && acceptedAs == job && wearingTool;
}
