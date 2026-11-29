using System;
using System.Collections.Generic;
using System.Numerics;

namespace Provenance.Core.Logic.Nav.Air;

/// <summary>
/// Finds paths on a flight map. The places it steps over are the map's stretches of free space, column by column.
/// Each is given a height as the search reaches it: the height of the straight line from the last corner to the
/// goal, moved up or down only as far as the place demands. A place's cost is counted from the last corner it can
/// be seen from, not from its neighbour (the any-angle search known as Lazy Theta*), so paths run straight across
/// open space; where a place can't be seen from that corner, the path turns at a neighbour, and where the height
/// has to change there, it changes straight up or down in the neighbour's column. So that it does not wander, the
/// search first plans the way in the rough, over the map's parts (some thirty yalms each), and then heads for the
/// next part of that plan instead of straight for the goal, which may lie behind a mountain. The corners are then
/// pulled tight. Nothing is left to chance: the same request gives the same path.
/// One search works for one caller at a time; <see cref="AirMap.Find"/> hands them out.
/// </summary>
internal sealed class AirSearch
{
    private const byte Closed = 1, Crossed = 2;
    /// <summary>How many corners ahead the tightening of a finished path looks.</summary>
    private const int Ahead = 48;
    /// <summary>
    /// How much more the way still to go counts than the way already made. Above 1 the search goes for the goal
    /// rather than weighing every other way round first: far fewer places settled, a path a little less than the
    /// shortest (and pulled tight afterwards anyway).
    /// </summary>
    private const float Greed = 1.5f;

    private static readonly int[] StepX = { 1, -1, 0, 0, 1, 1, -1, -1 };
    private static readonly int[] StepZ = { 0, 0, 1, -1, 1, -1, 1, -1 };

    private readonly AirMap map;

    // The places reached in this search, found by their number in the map through a table that is never cleared:
    // an entry counts only when it carries the number of the search under way.
    private int[] tableKey = new int[1 << 12], tableSlot = new int[1 << 12], tableStamp = new int[1 << 12];
    private int stamp;
    private int slots;
    private int[] place = new int[1 << 11], column = new int[1 << 11], anchor = new int[1 << 11], cameFrom = new int[1 << 11];
    private float[] cost = new float[1 << 11];
    private Vector3[] position = new Vector3[1 << 11];
    private byte[] state = new byte[1 << 11];

    // The corners found so far: each knows the corner before it, so a path is read back from its last one.
    private int corners;
    private Vector3[] cornerAt = new Vector3[1 << 10];
    private float[] cornerCost = new float[1 << 10];
    private int[] cornerBefore = new int[1 << 10];
    private bool[] cornerWater = new bool[1 << 10];

    // The rough plan: per part of the map how far it is from the goal, going from part to part, at what height, and which part comes next.
    private float[] planCost = Array.Empty<float>(), planHeight = Array.Empty<float>();
    private int[] planNext = Array.Empty<int>();
    private int goalPart;

    // The places still to settle, the most promising first.
    private int waiting;
    private float[] heapTotal = new float[1 << 10], heapCost = new float[1 << 10];
    private int[] heapSlot = new int[1 << 10];

    public AirSearch(AirMap map) => this.map = map;

    public AirPath Find(Vector3 from, Vector3 to, AirMode mode)
    {
        int start = map.Locate(from, mode), goal = map.Locate(to, mode);
        if (start < 0) return AirPath.None(AirReason.StartNotFree);
        if (goal < 0) return AirPath.None(AirReason.GoalNotFree);
        if (!map.Joined(map.RegionOf(start), map.RegionOf(goal), mode)) return AirPath.None(AirReason.DifferentRegions);

        if (map.IsWater(start) == map.IsWater(goal) && map.Sight(from, to, map.IsWater(start)))
        {
            var straight = new List<AirPoint> { new(from, Medium(start)), new(to, Medium(goal)) };
            return new AirPath(AirEnd.Complete, AirReason.None, straight, Vector3.Distance(from, to), 0);
        }

        Plan(goal, to, mode);
        stamp++;
        slots = 0;
        corners = 0;
        waiting = 0;
        var first = Slot(start, map.ColumnAt(from.X, from.Z));
        position[first] = from;
        cost[first] = 0;
        anchor[first] = Corner(from, 0, -1, map.IsWater(start));
        Push(Greed * Remaining(start, from, to), 0, first);

        var settled = 0;
        while (waiting > 0)
        {
            var (reached, at) = Pop();
            if ((state[at] & Closed) != 0 || reached != cost[at]) continue;
            if (at != first && !Settle(at, goal))
            {
                // Nothing settled beside it after all: forget what was believed, a later step may reach it properly.
                cost[at] = float.PositiveInfinity;
                continue;
            }
            state[at] |= Closed;
            settled++;
            if (place[at] == goal) return Finish(at, to, settled);
            if (settled >= map.Settings.SearchLimit) break;
            Expand(at, goal, to, mode);
        }
        return AirPath.None(AirReason.SearchLimit, settled);
    }

    private AirMedium Medium(int placeInMap) => map.IsWater(placeInMap) ? AirMedium.Water : AirMedium.Air;

    /// <summary>
    /// A place comes off the list believing it can be seen from the corner it was costed from. Now that is checked;
    /// where it is not so, the place is reached from the best neighbour already settled instead: straight up or
    /// down in that neighbour's column to the height the two share, then across.
    /// </summary>
    private bool Settle(int at, int goal)
    {
        var water = map.IsWater(place[at]);
        if ((state[at] & Crossed) != 0)
        {
            // Through the top of water, straight up or down from where the place before it was.
            var before = cameFrom[at];
            var leave = CornerAt(position[before], cost[before], anchor[before], !water);
            anchor[at] = Corner(position[at], cost[at], leave, water);
            return true;
        }
        if (map.Sight(cornerAt[anchor[at]], position[at], water)) return true;

        int here = place[at], col = column[at], cx = col % map.Width, cz = col / map.Width;
        float low = map.LowOf(here), high = map.HighOf(here);
        var wish = position[at];
        var best = float.PositiveInfinity;
        var bestSlot = -1;
        float bestHeight = 0;
        for (var d = 0; d < 8; d++)
        {
            int nx = cx + StepX[d], nz = cz + StepZ[d];
            if ((uint)nx >= (uint)map.Width || (uint)nz >= (uint)map.Depth) continue;
            var beside = nz * map.Width + nx;
            for (var i = map.First[beside]; i < map.First[beside + 1]; i++)
            {
                if (map.IsWater(i) != water) continue;
                float shareLow = MathF.Max(low, map.LowOf(i)), shareHigh = MathF.Min(high, map.HighOf(i));
                if (shareLow > shareHigh) continue;
                var other = Lookup(i);
                if (other < 0 || (state[other] & Closed) == 0) continue;
                var y = Math.Clamp(wish.Y, shareLow, shareHigh);
                if (d >= 4 && (!map.Covers(cz * map.Width + nx, y, y, water) || !map.Covers(nz * map.Width + cx, y, y, water))) continue;
                float dx = wish.X - position[other].X, dz = wish.Z - position[other].Z;
                var total = cost[other] + MathF.Abs(position[other].Y - y) + MathF.Sqrt(dx * dx + dz * dz);
                if (total >= best) continue;
                best = total;
                bestSlot = other;
                bestHeight = y;
            }
        }
        if (bestSlot < 0) return false;

        var from = position[bestSlot];
        var target = new Vector3(wish.X, bestHeight, wish.Z);
        var up = new Vector3(from.X, bestHeight, from.Z);
        int turn;
        var seenFrom = anchor[bestSlot];
        if (up != from && map.Sight(cornerAt[seenFrom], up, water))
            // The spot above (or below) the neighbour can be seen from the neighbour's own corner: straight there.
            turn = Corner(up, cornerCost[seenFrom] + Vector3.Distance(cornerAt[seenFrom], up), seenFrom, water);
        else
        {
            turn = CornerAt(from, cost[bestSlot], seenFrom, water);
            if (up != from) turn = Corner(up, cost[bestSlot] + MathF.Abs(from.Y - bestHeight), turn, water);
        }
        anchor[at] = turn;
        position[at] = target;
        cost[at] = cornerCost[turn] + Vector3.Distance(up, target);
        return true;
    }

    /// <summary>Offers every place beside a settled one (and, where both flying and diving are allowed, the one through the water's top) a way through it.</summary>
    private void Expand(int at, int goal, in Vector3 to, AirMode mode)
    {
        int here = place[at], col = column[at], cx = col % map.Width, cz = col / map.Width;
        float low = map.LowOf(here), high = map.HighOf(here);
        var water = map.IsWater(here);
        var from = position[at];
        var seenFrom = anchor[at];
        var seenAt = cornerAt[seenFrom];
        var seenCost = cornerCost[seenFrom];
        for (var d = 0; d < 8; d++)
        {
            int nx = cx + StepX[d], nz = cz + StepZ[d];
            if ((uint)nx >= (uint)map.Width || (uint)nz >= (uint)map.Depth) continue;
            var beside = nz * map.Width + nx;
            for (var i = map.First[beside]; i < map.First[beside + 1]; i++)
            {
                if (map.IsWater(i) != water) continue;
                float shareLow = MathF.Max(low, map.LowOf(i)), shareHigh = MathF.Min(high, map.HighOf(i));
                if (shareLow > shareHigh) continue;
                float tx = i == goal ? to.X : map.CentreX(nx), tz = i == goal ? to.Z : map.CentreZ(nz);
                // The height of the straight line from the last corner to the goal over this spot, as far as the two
                // places allow it; where the rough plan has to pass at another height than the goal's (over a ridge
                // that shuts the goal in, say), the line leads to that height over the goal instead, so that the
                // climb is spread over the whole way and not left to the foot of the ridge.
                float behind = MathF.Sqrt((tx - seenAt.X) * (tx - seenAt.X) + (tz - seenAt.Z) * (tz - seenAt.Z));
                float ahead = MathF.Sqrt((to.X - tx) * (to.X - tx) + (to.Z - tz) * (to.Z - tz));
                var part = map.PartOf[i];
                var wanted = part == goalPart || float.IsPositiveInfinity(planCost[part]) ? to.Y : planHeight[part];
                var aim = i != goal && behind + ahead > 1e-3f ? seenAt.Y + (wanted - seenAt.Y) * (behind / (behind + ahead)) : to.Y;
                var y = Math.Clamp(aim, shareLow, shareHigh);
                // Across a corner of the grid only when the two columns it brushes are free there as well.
                if (d >= 4 && (!map.Covers(cz * map.Width + nx, y, y, water) || !map.Covers(nz * map.Width + cx, y, y, water))) continue;
                var next = Slot(i, beside);
                if ((state[next] & Closed) != 0) continue;
                var target = new Vector3(tx, y, tz);
                var total = seenCost + Vector3.Distance(seenAt, target);
                if (!(total + 1e-5f < cost[next])) continue;
                cost[next] = total;
                position[next] = target;
                anchor[next] = seenFrom;
                cameFrom[next] = at;
                state[next] = 0;
                Push(total + Greed * Remaining(i, target, to), total, next);
            }
        }

        if (mode != AirMode.Either) return;
        var through = -1;
        float height = 0;
        if (water && (map.Info[here] & AirMap.PairAboveBit) != 0)
        {
            through = here + 1;
            height = map.LowOf(through);
        }
        else if (!water && here > map.First[col] && (map.Info[here - 1] & AirMap.PairAboveBit) != 0)
        {
            through = here - 1;
            height = map.HighOf(through);
        }
        if (through < 0) return;
        var other = Slot(through, col);
        if ((state[other] & Closed) != 0) return;
        var crossing = cost[at] + MathF.Abs(from.Y - height);
        if (!(crossing + 1e-5f < cost[other])) return;
        cost[other] = crossing;
        position[other] = new Vector3(from.X, height, from.Z);
        cameFrom[other] = at;
        state[other] = Crossed;
        Push(crossing + Greed * Remaining(through, position[other], to), crossing, other);
    }

    /// <summary>
    /// The rough plan: from the goal outwards over the map's parts (those this way of moving may use), how far each
    /// is from the goal going from the middle of one part to the middle of the next, which part is next, and at
    /// what height the way passes through it: the goal's own height, moved up or down only as far as the heights
    /// at which two parts touch demand (a part is as tall as the free space in it; where two parts touch only high
    /// up, the way between them has to climb there, and the plan counts that climb).
    /// </summary>
    private void Plan(int goal, in Vector3 to, AirMode mode)
    {
        var parts = map.PartAt.Length;
        if (planCost.Length < parts)
        {
            planCost = new float[parts];
            planNext = new int[parts];
            planHeight = new float[parts];
        }
        Array.Fill(planCost, float.PositiveInfinity, 0, parts);
        goalPart = map.PartOf[goal];
        planCost[goalPart] = 0;
        planNext[goalPart] = -1;
        planHeight[goalPart] = to.Y;
        Leave(goal, to, mode);
        while (waiting > 0)
        {
            var (reached, part) = Pop();
            if (reached != planCost[part]) continue;
            var here = map.PartAt[part];
            for (var e = map.PartFirst[part]; e < map.PartFirst[part + 1]; e++)
            {
                var beside = map.PartBeside[e];
                if (mode != AirMode.Either && map.PartWater[beside] != (mode == AirMode.Dive)) continue;
                var height = Math.Clamp(planHeight[part], map.PartPassLow[e], MathF.Max(map.PartPassLow[e], map.PartPassHigh[e]));
                var flat = Flat(here, map.PartAt[beside]);
                var total = reached + MathF.Sqrt(flat * flat + (height - planHeight[part]) * (height - planHeight[part]));
                if (!(total < planCost[beside])) continue;
                planCost[beside] = total;
                planNext[beside] = part;
                planHeight[beside] = height;
                Push(total, total, beside);
            }
        }
    }

    /// <summary>
    /// The first step of the rough plan, done place by place: from the goal through its own part to every part
    /// beside it, how far that is and at what height one arrives. A goal often lies shut in (a ledge behind a
    /// ridge, a yard between roofs), and the way out of its part is then up and over; only the places themselves
    /// tell. The parts found are put on the list for the plan to go on from.
    /// </summary>
    private void Leave(int goal, in Vector3 to, AirMode mode)
    {
        stamp++;
        slots = 0;
        waiting = 0;
        var found = new List<int>();
        var first = Slot(goal, map.ColumnAt(to.X, to.Z));
        cost[first] = 0;
        position[first] = to;
        Push(0, 0, first);
        while (waiting > 0)
        {
            var (reached, at) = Pop();
            if (reached != cost[at]) continue;
            int here = place[at], col = column[at], cx = col % map.Width, cz = col / map.Width;
            float low = map.LowOf(here), high = map.HighOf(here), y = position[at].Y;
            var water = map.IsWater(here);
            void Offer(int other, int inColumn, float height, float total)
            {
                var part = map.PartOf[other];
                if (part != goalPart)
                {
                    if (!(total < planCost[part])) return;
                    if (float.IsPositiveInfinity(planCost[part])) found.Add(part);
                    planCost[part] = total;
                    planNext[part] = goalPart;
                    planHeight[part] = height;
                    return;
                }
                var next = Slot(other, inColumn);
                if (!(total < cost[next])) return;
                cost[next] = total;
                position[next] = new Vector3(0, height, 0);
                Push(total, total, next);
            }
            for (var d = 0; d < 4; d++)
            {
                int nx = cx + StepX[d], nz = cz + StepZ[d];
                if ((uint)nx >= (uint)map.Width || (uint)nz >= (uint)map.Depth) continue;
                var beside = nz * map.Width + nx;
                for (var i = map.First[beside]; i < map.First[beside + 1]; i++)
                {
                    if (map.IsWater(i) != water) continue;
                    float shareLow = MathF.Max(low, map.LowOf(i)), shareHigh = MathF.Min(high, map.HighOf(i));
                    if (shareLow > shareHigh) continue;
                    var height = Math.Clamp(y, shareLow, shareHigh);
                    Offer(i, beside, height, reached + map.CellSize + MathF.Abs(height - y));
                }
            }
            if (mode != AirMode.Either) continue;
            if (water && (map.Info[here] & AirMap.PairAboveBit) != 0) Offer(here + 1, col, map.LowOf(here + 1), reached + MathF.Abs(map.LowOf(here + 1) - y));
            else if (!water && here > map.First[col] && (map.Info[here - 1] & AirMap.PairAboveBit) != 0) Offer(here - 1, col, map.HighOf(here - 1), reached + MathF.Abs(map.HighOf(here - 1) - y));
        }
        foreach (var part in found) Push(planCost[part], planCost[part], part);
    }

    private static float Flat(in Vector3 a, in Vector3 b) => MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z));

    /// <summary>
    /// A guess at how far it still is from a place to the goal: straight to the goal from the goal's own part and
    /// from the parts beside it, else to the middle of the next part of the rough plan, at the height the plan
    /// passes through it, and on from there as planned.
    /// </summary>
    private float Remaining(int placeInMap, in Vector3 at, in Vector3 to)
    {
        var part = map.PartOf[placeInMap];
        if (part == goalPart || planNext[part] == goalPart || float.IsPositiveInfinity(planCost[part])) return Vector3.Distance(at, to);
        var next = planNext[part];
        var flat = Flat(at, map.PartAt[next]);
        return MathF.Sqrt(flat * flat + (planHeight[next] - at.Y) * (planHeight[next] - at.Y)) + planCost[next];
    }

    /// <summary>Reads the path back from the goal, corner by corner, and pulls it tight.</summary>
    private AirPath Finish(int at, in Vector3 to, int settled)
    {
        var points = new List<AirPoint>();
        var goalMedium = Medium(place[at]);
        points.Add(new AirPoint(to, goalMedium));
        points.Add(new AirPoint(position[at], goalMedium));
        for (var c = anchor[at]; c >= 0; c = cornerBefore[c])
            points.Add(new AirPoint(cornerAt[c], cornerWater[c] ? AirMedium.Water : AirMedium.Air));
        points.Reverse();
        Unique(points);
        // The path as the search found it is free leg by leg. Pulling it tight asks the map about every leg it
        // makes; should one of them not be free after all, the path as found is the answer.
        var found = new List<AirPoint>(points);
        Shorten(points);
        Tighten(points);
        Tighten(points);
        Unique(points);
        Shorten(points);
        if (!Free(points)) points = found;
        var length = 0f;
        for (var i = 1; i < points.Count; i++) length += Vector3.Distance(points[i - 1].Position, points[i].Position);
        return new AirPath(AirEnd.Complete, AirReason.None, points, length, settled);
    }

    /// <summary>Drops corners that lie exactly where the corner before them lies.</summary>
    private static void Unique(List<AirPoint> points)
    {
        var kept = 1;
        for (var i = 1; i < points.Count; i++)
        {
            if (points[i] == points[kept - 1]) continue;
            points[kept++] = points[i];
        }
        points.RemoveRange(kept, points.Count - kept);
    }

    /// <summary>Whether every leg is free on the map (a leg through the top of water has nothing to cross but the water).</summary>
    private bool Free(List<AirPoint> points)
    {
        for (var i = 1; i < points.Count; i++)
            if (points[i - 1].Medium == points[i].Medium && !map.Sight(points[i - 1].Position, points[i].Position, points[i].Medium == AirMedium.Water)) return false;
        return true;
    }

    /// <summary>From every corner straight to the furthest later corner it can see.</summary>
    private void Shorten(List<AirPoint> points)
    {
        var kept = 1;
        var i = 0;
        while (i < points.Count - 1)
        {
            var next = i + 1;
            for (var j = Math.Min(points.Count - 1, i + Ahead); j > i + 1; j--)
            {
                if (!SameMedium(points, i, j)) continue;
                if (!map.Sight(points[i].Position, points[j].Position, points[i].Medium == AirMedium.Water)) continue;
                next = j;
                break;
            }
            points[kept++] = points[next];
            i = next;
        }
        points.RemoveRange(kept, points.Count - kept);
    }

    private static bool SameMedium(List<AirPoint> points, int from, int to)
    {
        for (var i = from + 1; i <= to; i++)
            if (points[i].Medium != points[from].Medium) return false;
        return true;
    }

    /// <summary>
    /// Cuts corners: each corner is slid back along the leg that leads to it, then forward along the leg that leaves
    /// it, as far as both its legs stay free. Every move is kept only when the two new legs are free (each is asked
    /// of the map as it will stand in the path), and each makes the path shorter.
    /// </summary>
    private void Tighten(List<AirPoint> points)
    {
        for (var i = 1; i < points.Count - 1; i++)
        {
            if (points[i - 1].Medium != points[i].Medium || points[i].Medium != points[i + 1].Medium) continue;
            var water = points[i].Medium == AirMedium.Water;
            Vector3 a = points[i - 1].Position, b = points[i].Position, c = points[i + 1].Position;
            b = Slide(b, a, a, c, water);
            b = Slide(b, c, a, c, water);
            points[i] = new AirPoint(b, points[i].Medium);
        }
    }

    /// <summary>
    /// The point furthest from <paramref name="corner"/> towards <paramref name="along"/> (of those tried) that the
    /// corner can be moved to with the legs from <paramref name="before"/> to it and from it to <paramref name="after"/> free.
    /// </summary>
    private Vector3 Slide(Vector3 corner, Vector3 along, Vector3 before, Vector3 after, bool water)
    {
        float good = 0, bad = 1;
        var best = corner;
        for (var round = 0; round < 7; round++)
        {
            var t = (good + bad) * 0.5f;
            var probe = Vector3.Lerp(corner, along, t);
            if (map.Sight(before, probe, water) && map.Sight(probe, after, water))
            {
                good = t;
                best = probe;
            }
            else bad = t;
        }
        return best;
    }

    private int Corner(Vector3 at, float costAt, int before, bool water)
    {
        if (corners == cornerAt.Length)
        {
            Array.Resize(ref cornerAt, corners * 2);
            Array.Resize(ref cornerCost, corners * 2);
            Array.Resize(ref cornerBefore, corners * 2);
            Array.Resize(ref cornerWater, corners * 2);
        }
        cornerAt[corners] = at;
        cornerCost[corners] = costAt;
        cornerBefore[corners] = before;
        cornerWater[corners] = water;
        return corners++;
    }

    /// <summary>A corner at this spot: the one given when it already lies there, else a new one after it.</summary>
    private int CornerAt(Vector3 at, float costAt, int before, bool water)
        => before >= 0 && cornerAt[before] == at && cornerWater[before] == water ? before : Corner(at, costAt, before, water);

    private int Lookup(int placeInMap)
    {
        var mask = tableKey.Length - 1;
        for (var i = (int)((uint)placeInMap * 0x9E3779B1u >> 7) & mask; tableStamp[i] == stamp; i = (i + 1) & mask)
            if (tableKey[i] == placeInMap) return tableSlot[i];
        return -1;
    }

    /// <summary>The search's own record of a place, made the first time it is asked for.</summary>
    private int Slot(int placeInMap, int inColumn)
    {
        var mask = tableKey.Length - 1;
        var i = (int)((uint)placeInMap * 0x9E3779B1u >> 7) & mask;
        for (; tableStamp[i] == stamp; i = (i + 1) & mask)
            if (tableKey[i] == placeInMap) return tableSlot[i];

        if (slots == place.Length)
        {
            var room = slots * 2;
            Array.Resize(ref place, room);
            Array.Resize(ref column, room);
            Array.Resize(ref anchor, room);
            Array.Resize(ref cameFrom, room);
            Array.Resize(ref cost, room);
            Array.Resize(ref position, room);
            Array.Resize(ref state, room);
        }
        var slot = slots++;
        place[slot] = placeInMap;
        column[slot] = inColumn;
        cost[slot] = float.PositiveInfinity;
        state[slot] = 0;
        anchor[slot] = -1;
        tableKey[i] = placeInMap;
        tableSlot[i] = slot;
        tableStamp[i] = stamp;

        if (slots * 2 > tableKey.Length)
        {
            // The table is half full: a new one of twice the size, filled again from the records.
            var size = tableKey.Length * 2;
            tableKey = new int[size];
            tableSlot = new int[size];
            tableStamp = new int[size];
            mask = size - 1;
            for (var s = 0; s < slots; s++)
            {
                var j = (int)((uint)place[s] * 0x9E3779B1u >> 7) & mask;
                while (tableStamp[j] == stamp) j = (j + 1) & mask;
                tableKey[j] = place[s];
                tableSlot[j] = s;
                tableStamp[j] = stamp;
            }
        }
        return slot;
    }

    private void Push(float total, float costAt, int slot)
    {
        if (waiting == heapTotal.Length)
        {
            Array.Resize(ref heapTotal, waiting * 2);
            Array.Resize(ref heapCost, waiting * 2);
            Array.Resize(ref heapSlot, waiting * 2);
        }
        var i = waiting++;
        while (i > 0)
        {
            var up = (i - 1) >> 1;
            if (!Before(total, costAt, slot, heapTotal[up], heapCost[up], heapSlot[up])) break;
            heapTotal[i] = heapTotal[up];
            heapCost[i] = heapCost[up];
            heapSlot[i] = heapSlot[up];
            i = up;
        }
        heapTotal[i] = total;
        heapCost[i] = costAt;
        heapSlot[i] = slot;
    }

    private (float Cost, int Slot) Pop()
    {
        var result = (heapCost[0], heapSlot[0]);
        waiting--;
        if (waiting > 0)
        {
            float total = heapTotal[waiting], costAt = heapCost[waiting];
            var slot = heapSlot[waiting];
            var i = 0;
            while (true)
            {
                var child = i * 2 + 1;
                if (child >= waiting) break;
                if (child + 1 < waiting && Before(heapTotal[child + 1], heapCost[child + 1], heapSlot[child + 1], heapTotal[child], heapCost[child], heapSlot[child])) child++;
                if (!Before(heapTotal[child], heapCost[child], heapSlot[child], total, costAt, slot)) break;
                heapTotal[i] = heapTotal[child];
                heapCost[i] = heapCost[child];
                heapSlot[i] = heapSlot[child];
                i = child;
            }
            heapTotal[i] = total;
            heapCost[i] = costAt;
            heapSlot[i] = slot;
        }
        return result;
    }

    /// <summary>The order of the list: the lower estimate of the whole way first; of equals the one further along; of those the one found first.</summary>
    private static bool Before(float totalA, float costA, int slotA, float totalB, float costB, int slotB)
        => totalA != totalB ? totalA < totalB : costA != costB ? costA > costB : slotA < slotB;
}
