using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;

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
    /// A finished path that steps aside round something it skims (<see cref="Over"/>) is tried straight over it instead, at most this
    /// many corners on, turned across at least <see cref="OverTurn"/> on the way, raised by up to <see cref="OverLift"/> yalms in
    /// steps of <see cref="OverStep"/>. Starting values: in Garlemald the step aside was round a part a few yalms taller than what the
    /// way skimmed; how high a mount is better sent than round is for the game to confirm.
    /// </summary>
    private const int OverReach = 6;
    private const float OverTurn = 15f * MathF.PI / 180f, OverLift = 8f, OverStep = 1f;
    /// <summary>
    /// No corner of the way taken over a hook turns more than this (across and up together): clear of the 25 degrees beyond which the
    /// trip slows or holds the mount to turn (<c>Trip.FlightFacing</c>), so the way over is flown at full speed. A starting value.
    /// </summary>
    private const float OverKink = 20f * MathF.PI / 180f;
    /// <summary>
    /// A corner that turns more than this (across and up together) is one the trip holds the mount at (<c>Trip.FlightFacing</c>): a
    /// finished path is tried over such a corner on smooth ramps (<see cref="Ease"/>).
    /// </summary>
    private const float HoldTurn = 25f * MathF.PI / 180f;
    /// <summary>
    /// The way over a held corner climbs up to this far above the highest corner it replaces (the owner's highest cruise raise), on ramps
    /// cut into pieces this long, none steeper than <see cref="SteepestRamp"/>, and is taken when it is no more than
    /// <see cref="EaseLonger"/> longer than the corners it replaces (the owner, 2026-12-13: a way may get longer when it gets smoother,
    /// moderately). A hold costs the mount a second or more of turning on the spot, some twenty yalms of flight.
    /// </summary>
    private const float EaseLift = 15f, RampStep = 4f, SteepestRamp = 45f * MathF.PI / 180f, EaseLonger = 0.15f;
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
    /// <summary>Where this search may use the map's small columns, and the steps into and out of them from the place it is at.</summary>
    private FineUse use;
    private readonly List<AirMap.FineStep> fineSteps = new();

    // The places still to settle, the most promising first.
    private int waiting;
    private float[] heapTotal = new float[1 << 10], heapCost = new float[1 << 10];
    private int[] heapSlot = new int[1 << 10];

    public AirSearch(AirMap map) => this.map = map;

    /// <param name="cancel">Looked at every so many places settled: a search no longer wanted stops there with no path.</param>
    public AirPath Find(Vector3 from, Vector3 to, AirMode mode, CancellationToken cancel = default)
    {
        int start = map.Locate(from, mode), goal = map.Locate(to, mode);
        if (start < 0) return AirPath.None(AirReason.StartNotFree);
        if (goal < 0) return AirPath.None(AirReason.GoalNotFree);
        if (!map.Joined(map.RegionOf(start), map.RegionOf(goal), mode)) return AirPath.None(AirReason.DifferentRegions);

        // The small columns first only near the two ends: a long way is then found as quickly as on the map alone, and keeps the map's
        // wider distance from walls where it is flown at full speed. Everywhere only where the map alone is shut between the two.
        use = map.Fine != null ? FineUse.Near(from, to) : default;
        var path = Find(start, goal, from, to, mode, cancel);
        if (path.Complete || map.Fine == null || cancel.IsCancellationRequested) return path;
        use = FineUse.All;
        return Find(start, goal, from, to, mode, cancel);
    }

    private AirPath Find(int start, int goal, Vector3 from, Vector3 to, AirMode mode, CancellationToken cancel)
    {
        if (map.IsWater(start) == map.IsWater(goal) && Sight(from, to, map.IsWater(start)))
        {
            var straight = new List<AirPoint> { new(from, Medium(start)), new(to, Medium(goal)) };
            return new AirPath(AirEnd.Complete, AirReason.None, straight, Vector3.Distance(from, to), 0);
        }

        Plan(goal, to, mode);
        if (!use.Everywhere && map.Fine != null && float.IsPositiveInfinity(planCost[map.PartAtPlace(start)])) return AirPath.None(AirReason.DifferentRegions);
        stamp++;
        slots = 0;
        corners = 0;
        waiting = 0;
        var first = Slot(start, map.ColumnOf(start, from));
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
            if (settled >= map.Settings.SearchLimit || (settled & 1023) == 0 && cancel.IsCancellationRequested) break;
            Expand(at, goal, to, mode);
        }
        return AirPath.None(AirReason.SearchLimit, settled);
    }

    private bool Sight(in Vector3 from, in Vector3 to, bool water) => map.Sight(from, to, water, use);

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
        if (Sight(cornerAt[anchor[at]], position[at], water)) return true;

        int here = place[at], col = column[at], cx = col % map.Width, cz = col / map.Width;
        var wish = position[at];
        var best = float.PositiveInfinity;
        var bestSlot = -1;
        float bestHeight = 0;
        for (var d = 0; d < 8 && !map.IsFine(here); d++)
        {
            int nx = cx + StepX[d], nz = cz + StepZ[d];
            if ((uint)nx >= (uint)map.Width || (uint)nz >= (uint)map.Depth) continue;
            var beside = nz * map.Width + nx;
            for (var i = map.FirstOf(beside); i < map.EndOf(beside); i++)
            {
                if (!map.Share(here, i, out var shareLow, out var shareHigh)) continue;
                var other = Lookup(i);
                if (other < 0 || (state[other] & Closed) == 0) continue;
                var y = Math.Clamp(wish.Y, shareLow, shareHigh);
                if (d >= 4 && !map.CornerFree(cx, cz, nx, nz, y, water)) continue;
                Better(other, y);
            }
        }
        if (FineSteps(here, col))
            foreach (var step in fineSteps)
            {
                if (Lookup(step.Place) is var other && (other < 0 || (state[other] & Closed) == 0)) continue;
                var y = Math.Clamp(wish.Y, step.Low, step.High);
                // Between columns of two sizes the straight step across may brush a third.
                if (Sight(position[other] with { Y = y }, wish with { Y = y }, water)) Better(other, y);
            }

        void Better(int other, float y)
        {
            float dx = wish.X - position[other].X, dz = wish.Z - position[other].Z;
            var total = cost[other] + MathF.Abs(position[other].Y - y) + MathF.Sqrt(dx * dx + dz * dz);
            if (total >= best) return;
            best = total;
            bestSlot = other;
            bestHeight = y;
        }
        if (bestSlot < 0) return false;

        var from = position[bestSlot];
        var target = new Vector3(wish.X, bestHeight, wish.Z);
        var up = new Vector3(from.X, bestHeight, from.Z);
        int turn;
        var seenFrom = anchor[bestSlot];
        if (up != from && Sight(cornerAt[seenFrom], up, water))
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
        var water = map.IsWater(here);
        var from = position[at];
        var seenFrom = anchor[at];
        var seenAt = cornerAt[seenFrom];
        var seenCost = cornerCost[seenFrom];
        var goalAt = to;
        for (var d = 0; d < 8 && !map.IsFine(here); d++)
        {
            int nx = cx + StepX[d], nz = cz + StepZ[d];
            if ((uint)nx >= (uint)map.Width || (uint)nz >= (uint)map.Depth) continue;
            var beside = nz * map.Width + nx;
            for (var i = map.FirstOf(beside); i < map.EndOf(beside); i++)
            {
                if (!map.Share(here, i, out var shareLow, out var shareHigh)) continue;
                Offer(i, beside, map.CentreX(nx), map.CentreZ(nz), shareLow, shareHigh, d >= 4);
            }
        }
        if (FineSteps(here, col))
            foreach (var step in fineSteps)
            {
                var centre = map.CentreOf(step.Place, step.Column);
                Offer(step.Place, step.Column, centre.X, centre.Y, step.Low, step.High, false);
            }

        void Offer(int i, int beside, float tx, float tz, float shareLow, float shareHigh, bool corner)
        {
            if (i == goal) (tx, tz) = (goalAt.X, goalAt.Z);
            // The height of the straight line from the last corner to the goal over this spot, as far as the two
            // places allow it; where the rough plan has to pass at another height than the goal's (over a ridge
            // that shuts the goal in, say), the line leads to that height over the goal instead, so that the
            // climb is spread over the whole way and not left to the foot of the ridge.
            float behind = MathF.Sqrt((tx - seenAt.X) * (tx - seenAt.X) + (tz - seenAt.Z) * (tz - seenAt.Z));
            float ahead = MathF.Sqrt((goalAt.X - tx) * (goalAt.X - tx) + (goalAt.Z - tz) * (goalAt.Z - tz));
            var part = map.PartAtPlace(i);
            var wanted = part == goalPart || float.IsPositiveInfinity(planCost[part]) ? goalAt.Y : planHeight[part];
            var aim = i != goal && behind + ahead > 1e-3f ? seenAt.Y + (wanted - seenAt.Y) * (behind / (behind + ahead)) : goalAt.Y;
            var y = Math.Clamp(aim, shareLow, shareHigh);
            if (corner && !map.CornerFree(cx, cz, beside % map.Width, beside / map.Width, y, water)) return;
            var next = Slot(i, beside);
            if ((state[next] & Closed) != 0) return;
            var target = new Vector3(tx, y, tz);
            var total = seenCost + Vector3.Distance(seenAt, target);
            if (!(total + 1e-5f < cost[next])) return;
            cost[next] = total;
            position[next] = target;
            anchor[next] = seenFrom;
            cameFrom[next] = at;
            state[next] = 0;
            Push(total + Greed * Remaining(i, target, goalAt), total, next);
        }

        if (mode != AirMode.Either || map.IsFine(here)) return;
        var through = map.Through(here, col);
        if (through < 0) return;
        var height = water ? map.LowOf(through) : map.HighOf(through);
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
        goalPart = map.PartAtPlace(goal);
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
                if (beside < 0)
                {
                    if (!use.Everywhere) continue;
                    beside = (int)((uint)beside & ~AirMap.FineEdge);
                }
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
        var first = Slot(goal, map.ColumnOf(goal, to));
        cost[first] = 0;
        position[first] = to;
        Push(0, 0, first);
        while (waiting > 0)
        {
            var (reached, at) = Pop();
            if (reached != cost[at]) continue;
            int here = place[at], col = column[at], cx = col % map.Width, cz = col / map.Width;
            var y = position[at].Y;
            var water = map.IsWater(here);
            void Offer(int other, int inColumn, float height, float total)
            {
                var part = map.PartAtPlace(other);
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
            if (FineSteps(here, col))
                foreach (var step in fineSteps)
                {
                    var height = Math.Clamp(y, step.Low, step.High);
                    Offer(step.Place, step.Column, height, reached + Vector2.Distance(map.CentreOf(here, col), map.CentreOf(step.Place, step.Column)) + MathF.Abs(height - y));
                }
            if (map.IsFine(here)) continue;
            for (var d = 0; d < 4; d++)
            {
                int nx = cx + StepX[d], nz = cz + StepZ[d];
                if ((uint)nx >= (uint)map.Width || (uint)nz >= (uint)map.Depth) continue;
                var beside = nz * map.Width + nx;
                for (var i = map.FirstOf(beside); i < map.EndOf(beside); i++)
                {
                    if (!map.Share(here, i, out var shareLow, out var shareHigh)) continue;
                    var height = Math.Clamp(y, shareLow, shareHigh);
                    Offer(i, beside, height, reached + map.CellSize + MathF.Abs(height - y));
                }
            }
            if (mode != AirMode.Either) continue;
            var across = map.Through(here, col);
            if (across >= 0)
            {
                var surface = water ? map.LowOf(across) : map.HighOf(across);
                Offer(across, col, surface, reached + MathF.Abs(surface - y));
            }
        }
        foreach (var part in found) Push(planCost[part], planCost[part], part);
    }

    /// <summary>Puts the steps from a place into small columns, or out of one, into <see cref="fineSteps"/>, those this search may use; false when there are none.</summary>
    private bool FineSteps(int placeInMap, int inColumn)
    {
        if (!use.Everywhere && !use.AtEnds) return false;
        map.FineSteps(placeInMap, inColumn, fineSteps);
        if (!use.Everywhere) fineSteps.RemoveAll(step => !map.Allows(use, step.Place, step.Column));
        return fineSteps.Count > 0;
    }

    private static float Flat(in Vector3 a, in Vector3 b) => MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z));

    /// <summary>
    /// A guess at how far it still is from a place to the goal: straight to the goal from the goal's own part and
    /// from the parts beside it, else to the middle of the next part of the rough plan, at the height the plan
    /// passes through it, and on from there as planned.
    /// </summary>
    private float Remaining(int placeInMap, in Vector3 at, in Vector3 to)
    {
        var part = map.PartAtPlace(placeInMap);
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
        Over(points);
        Unique(points);
        Shorten(points);
        Ease(points);
        Unique(points);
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
            if (points[i - 1].Medium == points[i].Medium && !Sight(points[i - 1].Position, points[i].Position, points[i].Medium == AirMedium.Water)) return false;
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
                if (!Sight(points[i].Position, points[j].Position, points[i].Medium == AirMedium.Water)) continue;
                next = j;
                break;
            }
            points[kept++] = points[next];
            i = next;
        }
        points.RemoveRange(kept, points.Count - kept);
    }

    /// <summary>
    /// Takes a path straight over what it steps aside round. The search keeps to the map's free space, which keeps its margin round
    /// everything solid in whole cells: a way skimming the top of something, with a part of it a little taller, goes round that part,
    /// a hook of corners turning one way and back that the mount slows or stops at each turn of. Where the corners between two corners turn across
    /// (<see cref="OverTurn"/>), the straight way across between those two is tried at the hook's height and a little higher (two
    /// corners on it, level), lowest first. It is taken only when every leg of it is free, it is shorter than the hook, and no corner
    /// of it turns more than <see cref="OverKink"/> (the two it rejoins no more than they turned before, or <see cref="OverTurn"/>): so a hook goes, a real turn
    /// round something stays as it was, and no corner the mount would slow or stop at is made. The path's first and last points stay where they
    /// are (a take-off and a landing are joined there). Each hook is raised once: the search goes on after the corners it put in.
    /// </summary>
    private void Over(List<AirPoint> points)
    {
        for (var i = 0; i < points.Count - 2; i++)
        {
            for (var j = Math.Min(points.Count - 1, i + OverReach); j > i + 1; j--)
            {
                if (!SameMedium(points, Math.Max(0, i - 1), j) || points[i].Medium == AirMedium.Water || !TurnsAcross(points, i, j)) continue;
                if (OverHook(points, i, j) is not { } over) continue;
                points.RemoveRange(i + 1, j - i - 1);
                points.InsertRange(i + 1, over);
                i += over.Length - 1;
                break;
            }
        }
    }

    /// <summary>Whether a corner between <paramref name="from"/> and <paramref name="to"/> turns across by <see cref="OverTurn"/> or more.</summary>
    private static bool TurnsAcross(List<AirPoint> points, int from, int to)
    {
        for (var k = from + 1; k < to; k++)
        {
            var a = Across(points[k].Position - points[k - 1].Position);
            var b = Across(points[k + 1].Position - points[k].Position);
            if (a.LengthSquared() < 0.01f || b.LengthSquared() < 0.01f) continue;
            if (MathF.Abs(MathF.Atan2(a.X * b.Y - a.Y * b.X, Vector2.Dot(a, b))) >= OverTurn) return true;
        }
        return false;
    }

    private static Vector2 Across(Vector3 v) => new(v.X, v.Z);

    /// <summary>The turn at a corner from one leg to the next, in radians (0 where a leg has no length).</summary>
    private static float Turn(Vector3 into, Vector3 outOf)
    {
        if (into.LengthSquared() < 1e-4f || outOf.LengthSquared() < 1e-4f) return 0;
        return MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(into), Vector3.Normalize(outOf)), -1f, 1f));
    }

    /// <summary>
    /// The corners of the straight way across from corner <paramref name="from"/> to corner <paramref name="to"/>, as high as the highest
    /// corner between them or a little higher, free, shorter than those corners and turning nowhere more than <see cref="OverKink"/>
    /// (at the two corners it rejoins, no more than they turned before or <see cref="OverTurn"/>); null where none is.
    /// </summary>
    private AirPoint[]? OverHook(List<AirPoint> points, int from, int to)
    {
        Vector3 a = points[from].Position, b = points[to].Position;
        var line = Across(b - a);
        var lineSquared = line.LengthSquared();
        if (lineSquared < 1f) return null;
        float first = 1, last = 0, top = float.MinValue;
        for (var k = from + 1; k < to; k++)
        {
            var t = Math.Clamp(Vector2.Dot(Across(points[k].Position - a), line) / lineSquared, 0f, 1f);
            first = MathF.Min(first, t);
            last = MathF.Max(last, t);
            top = MathF.Max(top, points[k].Position.Y);
        }
        var hook = 0f;
        for (var k = from + 1; k <= to; k++) hook += Vector3.Distance(points[k - 1].Position, points[k].Position);
        // The path's first corner has no leg before it (a take-off joins there, straight up or along its ramp): nothing to keep at it.
        Vector3? before = from > 0 ? points[from - 1].Position : null;
        Vector3? after = to + 1 < points.Count ? points[to + 1].Position : null;
        var turnedAtA = before is { } prior ? MathF.Max(OverTurn, Turn(a - prior, points[from + 1].Position - a)) : float.MaxValue;
        var turnedAtB = after is { } next ? MathF.Max(OverTurn, Turn(b - points[to - 1].Position, next - b)) : float.MaxValue;
        // Across, the straight way; up, from the hook's own highest corner (the straight way between the two ends can lie far below
        // it, where the way climbed over something before the hook).
        for (var lift = 0f; lift <= OverLift; lift += OverStep)
        {
            Vector3 p = Vector3.Lerp(a, b, first), q = Vector3.Lerp(a, b, last);
            p.Y = q.Y = top + lift;
            var length = Vector3.Distance(a, p) + Vector3.Distance(p, q) + Vector3.Distance(q, b);
            if (length >= hook) continue;
            var single = Vector3.DistanceSquared(p, q) < 0.01f;
            var corners = single ? new[] { a, p, b } : new[] { a, p, q, b };
            if (before is { } previous && Turn(a - previous, corners[1] - a) > turnedAtA) continue;
            if (after is { } beyond && Turn(b - corners[^2], beyond - b) > turnedAtB) continue;
            var sharp = false;
            for (var k = 1; k < corners.Length - 1; k++) sharp |= Turn(corners[k] - corners[k - 1], corners[k + 1] - corners[k]) > OverKink;
            if (sharp) continue;
            if (Sight(a, p, false) && (single || Sight(p, q, false)) && Sight(single ? p : q, b, false))
                return single ? [new AirPoint(p, AirMedium.Air)] : [new AirPoint(p, AirMedium.Air), new AirPoint(q, AirMedium.Air)];
        }
        return null;
    }

    /// <summary>
    /// Takes a path over every corner the trip would hold the mount at (<see cref="HoldTurn"/>) that a few corners either side of it can
    /// be flown over instead (a weave between two posts too tall for <see cref="Over"/>, a climb straight up a step): the straight way across
    /// from a corner before to a corner after, on smooth ramps up to a level over the corners between and down again (<see cref="Ramped"/>).
    /// The fewest corners are replaced, lowest level first. The path's first and last points stay where they are.
    /// </summary>
    private void Ease(List<AirPoint> points)
    {
        // Corners put in by an ease are never part of another (its extra length would count again): a later window starts at the
        // corner it rejoined or after.
        var fresh = 0;
        for (var k = 1; k < points.Count - 1; k++)
        {
            if (points[k].Medium == AirMedium.Water
                || Turn(points[k].Position - points[k - 1].Position, points[k + 1].Position - points[k].Position) <= HoldTurn) continue;
            AirPoint[]? way = null;
            var (from, to) = (0, 0);
            for (var span = 2; span <= OverReach && way == null; span++)
                for (var i = Math.Max(fresh, k - span + 1); i < k && way == null; i++)
                {
                    var j = i + span;
                    if (j <= k || j >= points.Count || !SameMedium(points, Math.Max(0, i - 1), j) || points[i].Medium == AirMedium.Water) continue;
                    if (Ramped(points, i, j) is { } found) (way, from, to) = (found, i, j);
                }
            if (way == null) continue;
            points.RemoveRange(from + 1, to - from - 1);
            points.InsertRange(from + 1, way);
            k = from + way.Length;
            fresh = k + 1;
        }
    }

    /// <summary>
    /// The corners of the straight way across from corner <paramref name="from"/> to corner <paramref name="to"/> on smooth ramps (eased
    /// in and out, in pieces of <see cref="RampStep"/>) up to a level as high as the highest corner between them or up to
    /// <see cref="EaseLift"/> higher, held over a stretch between two of those corners, and down again: free, no piece steeper than
    /// <see cref="SteepestRamp"/>, no corner turning more than <see cref="OverKink"/> (at the two it rejoins, no more than they turned
    /// before or <see cref="OverTurn"/>), and at most <see cref="EaseLonger"/> longer than those corners; null where none is.
    /// </summary>
    private AirPoint[]? Ramped(List<AirPoint> points, int from, int to)
    {
        Vector3 a = points[from].Position, b = points[to].Position;
        var line = Across(b - a);
        var lineSquared = line.LengthSquared();
        if (lineSquared < 1f) return null;
        // Where each corner between lies along the line: the climb ends and the descent starts at one of them (the latest first going up
        // and the earliest first coming down: the gentlest ramps; what lies under a ramp is for the map to clear).
        var along = new List<float>();
        var top = float.MinValue;
        for (var k = from + 1; k < to; k++)
        {
            along.Add(Math.Clamp(Vector2.Dot(Across(points[k].Position - a), line) / lineSquared, 0f, 1f));
            top = MathF.Max(top, points[k].Position.Y);
        }
        var run = MathF.Sqrt(lineSquared);
        var ups = along.Where(t => t * run >= RampStep).OrderByDescending(t => t).ToList();
        var downs = along.Where(t => (1 - t) * run >= RampStep).OrderBy(t => t).ToList();
        if (ups.Count == 0 || downs.Count == 0) return null;
        var hook = 0f;
        for (var k = from + 1; k <= to; k++) hook += Vector3.Distance(points[k - 1].Position, points[k].Position);
        Vector3? before = from > 0 ? points[from - 1].Position : null;
        Vector3? after = to + 1 < points.Count ? points[to + 1].Position : null;
        var turnedAtA = before is { } prior ? MathF.Max(OverTurn, Turn(a - prior, points[from + 1].Position - a)) : float.MaxValue;
        var turnedAtB = after is { } next ? MathF.Max(OverTurn, Turn(b - points[to - 1].Position, next - b)) : float.MaxValue;
        var steepest = MathF.Tan(SteepestRamp);
        var way = new List<Vector3>();
        for (var lift = 0f; lift <= EaseLift; lift += OverStep)
        foreach (var first in ups)
        foreach (var last in downs)
        {
            if (last < first) continue;
            var level = top + lift;
            way.Clear();
            way.Add(a);
            Ramp(way, a, b, 0, first, a.Y, level, run);
            // Where the climb ends right where the descent starts, the top is one corner (a sliver of level there would hide its turn).
            if ((last - first) * run >= 0.1f) way.Add(Vector3.Lerp(a, b, last) with { Y = level });
            Ramp(way, a, b, last, 1, level, b.Y, run);
            var length = 0f;
            var fits = true;
            for (var k = 1; k < way.Count && fits; k++)
            {
                var piece = way[k] - way[k - 1];
                length += piece.Length();
                var flat = Across(piece).Length();
                fits = MathF.Abs(piece.Y) <= steepest * flat + 1e-4f;
            }
            if (!fits || length > hook * (1 + EaseLonger)) continue;
            if (before is { } previous && Turn(a - previous, way[1] - a) > turnedAtA) continue;
            if (after is { } beyond && Turn(b - way[^2], beyond - b) > turnedAtB) continue;
            var sharp = false;
            for (var k = 1; k < way.Count - 1 && !sharp; k++) sharp = Turn(way[k] - way[k - 1], way[k + 1] - way[k]) > OverKink;
            if (sharp) continue;
            var free = true;
            for (var k = 1; k < way.Count && free; k++) free = Sight(way[k - 1], way[k], false);
            if (!free) continue;
            var corners = new AirPoint[way.Count - 2];
            for (var k = 1; k < way.Count - 1; k++) corners[k - 1] = new AirPoint(way[k], AirMedium.Air);
            return corners;
        }
        return null;
    }

    /// <summary>
    /// Adds the points of a ramp along the line from <paramref name="a"/> to <paramref name="b"/> between the fractions
    /// <paramref name="t0"/> and <paramref name="t1"/> of it, from height <paramref name="y0"/> to <paramref name="y1"/>, eased in and out,
    /// in pieces of about <see cref="RampStep"/> across; its last point at <paramref name="t1"/> when that isn't the line's end.
    /// </summary>
    private static void Ramp(List<Vector3> way, Vector3 a, Vector3 b, float t0, float t1, float y0, float y1, float run)
    {
        var pieces = Math.Max(1, (int)MathF.Ceiling((t1 - t0) * run / RampStep - 1e-4f));
        for (var s = 1; s <= pieces; s++)
        {
            var u = (float)s / pieces;
            var eased = u * u * (3 - 2 * u);
            var at = Vector3.Lerp(a, b, t0 + (t1 - t0) * u);
            way.Add(at with { Y = y0 + (y1 - y0) * eased });
        }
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
            if (Sight(before, probe, water) && Sight(probe, after, water))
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
