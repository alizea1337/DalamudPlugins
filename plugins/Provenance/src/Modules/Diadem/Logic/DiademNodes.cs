using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Diadem.Logic;

public sealed record DiademTarget(uint ItemId, string Name, uint Job, int Level, uint Weather, uint Bait);
internal readonly record struct DiademSlot(uint Item, int Level);
internal sealed record DiademNode(uint Point, uint Base, uint Job, uint Weather, IReadOnlyList<DiademSlot> Slots,
    IReadOnlyList<Vector3> Positions, uint Territory = DiademNodes.CurrentTerritory);
/// <summary>A node to work. Rank: 0 the material in view, 1 the material at the path's known step, 2 and 3 another material
/// in view or at the known step (it advances the path), 4 and 5 the material or another at a guessed step.</summary>
internal sealed record DiademPick(DiademNode Node, uint Item, Vector3 Position, int Rank = 0)
{
    public bool Visible => Rank is 0 or 2;
    public bool Guess => Rank >= 4;
}

/// <summary>Each of the four ordinary paths has six chains sharing one active step. Harvesting advances that path only.</summary>
internal sealed class DiademNodes(IReadOnlySet<uint> unconfirmed, SkysteelRoute? relic = null)
{
    public const uint CurrentTerritory = 939;
    private readonly Dictionary<int, int> active = new(), previous = new();
    private readonly HashSet<uint> missed = [];
    private uint lastSkysteel;

    // GatheringPoint rows for the four ordinary paths in territory 939. Clouded points lie outside the rotation.
    private static int Path(uint point) => point is >= 33644 and <= 33835 ? (int)(point - 33644) / 48 : -1;
    private static int Phase(uint point) => (int)(point - 33644) % 8;
    public static bool Skysteel(uint point) => point is >= 33843 and <= 33845 or >= 33852 and <= 33854;
    public static uint CloudedWeather(uint pointBase) => pointBase switch { 798 => 133, 799 => 135, 800 => 136, 801 => 134, _ => 0 };

    public static string? Refusal(IReadOnlySet<uint> unconfirmed, uint item)
        => unconfirmed.Contains(item) ? L("This item's gathering points are not confirmed in the current Diadem.") : null;

    public void Missed(uint point) => missed.Add(point);

    public void Harvested(uint point)
    {
        if (Skysteel(point))
        {
            // These three independent points respawn as the others are worked.
            missed.RemoveWhere(Skysteel);
            if (lastSkysteel != 0) missed.Add(lastSkysteel);
            missed.Add(point);
            lastSkysteel = point;
            return;
        }
        var path = Path(point);
        if (path < 0) { missed.Add(point); return; }
        missed.RemoveWhere(p => Path(p) == path);
        previous[path] = Phase(point); // Just-harvested objects can stay targetable for several frames.
        active[path] = (Phase(point) + 1) % 8;
    }

    public DiademPick? Choose(IReadOnlyList<DiademNode> nodes, DiademTarget target, int level, uint weather,
        Vector3 from, Dictionary<uint, Vector3> live)
    {
        if (target.Level > level || target.Weather != 0 && target.Weather != weather) return null;
        if (relic != null)
        {
            if (target != relic.Target) return null;
            nodes = relic.Points;
        }
        else if (Refusal(unconfirmed, target.ItemId) != null) return null;
        foreach (var point in live.Keys)
        {
            var path = Path(point);
            if (path >= 0 && previous.GetValueOrDefault(path, -1) != Phase(point)) active[path] = Phase(point);
        }
        (int Rank, float Distance) best = (int.MaxValue, float.MaxValue);
        DiademPick? result = null;
        var skysteel = relic != null || nodes.Any(n => n.Territory == CurrentTerritory && Skysteel(n.Point) && n.Slots.Any(slot => slot.Item == target.ItemId));
        foreach (var node in nodes)
        {
            if (relic == null && (node.Territory != CurrentTerritory || Skysteel(node.Point) != skysteel)) continue;
            if (node.Job != target.Job || node.Weather != target.Weather || missed.Contains(node.Point)) continue;
            var path = Path(node.Point);
            var expected = -1;
            if (path >= 0 && active.TryGetValue(path, out expected) && expected != Phase(node.Point)) continue;
            uint item = 0;
            foreach (var slot in node.Slots)
            {
                if (slot.Level > level || relic == null && unconfirmed.Contains(slot.Item)) continue;
                if (slot.Item == target.ItemId) { item = slot.Item; break; }
                if (item == 0) item = slot.Item;
            }
            if (item == 0 || (skysteel || node.Weather != 0) && item != target.ItemId) continue;
            var visible = live.TryGetValue(node.Point, out var actual);
            var rank = Rank(node, item == target.ItemId, visible);
            if (rank > best.Rank) continue;
            if (visible) Consider(actual);
            else foreach (var pos in node.Positions) Consider(pos);

            void Consider(Vector3 pos)
            {
                var distance = Vector3.DistanceSquared(from, pos);
                if ((rank, distance).CompareTo(best) >= 0) return;
                best = (rank, distance);
                result = new DiademPick(node, item, pos, rank);
            }
        }
        return result;
    }

    private int Rank(DiademNode node, bool wanted, bool visible)
    {
        var predicted = node.Weather != 0 || Path(node.Point) is var path and >= 0 && active.ContainsKey(path);
        return visible ? (wanted ? 0 : 2) : predicted ? (wanted ? 1 : 3) : wanted ? 4 : 5;
    }

    /// <summary>
    /// On the way to a pick, what the nodes now in view say: the pick itself, a better one, or null when the pick is ruled
    /// out with nothing left. A pick is ruled out when the nodes in view show its path at another step (it was a guess, or
    /// the path moved on); it gives way to a better kind of pick (the material over a node that only advances a path, a
    /// known step over a guess), never to a nearer one of the same kind, so the trip doesn't turn back and forth.
    /// </summary>
    public DiademPick? Recheck(DiademPick current, IReadOnlyList<DiademNode> nodes, DiademTarget target, int level, uint weather,
        Vector3 from, Dictionary<uint, Vector3> live)
    {
        var fresh = Choose(nodes, target, level, weather, from, live);
        var ruledOut = missed.Contains(current.Node.Point) || Path(current.Node.Point) is var path and >= 0
            && active.TryGetValue(path, out var step) && step != Phase(current.Node.Point);
        if (fresh == null || fresh.Node.Point == current.Node.Point) return ruledOut ? fresh : current;
        // What the nodes in view say about the pick now: a guess they confirm is a pick at the known step.
        var now = Rank(current.Node, current.Item == target.ItemId, live.ContainsKey(current.Node.Point));
        return ruledOut || Kind(fresh.Rank) < Kind(now) ? fresh : current;

        static int Kind(int rank) => rank <= 1 ? 0 : rank <= 3 ? 1 : rank;
    }
}
