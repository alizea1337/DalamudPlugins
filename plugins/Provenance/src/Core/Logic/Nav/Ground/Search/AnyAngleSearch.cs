using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using DotRecast.Core.Numerics;
using DotRecast.Detour;

namespace Provenance.Core.Logic.Nav.Ground.Search;

/// <summary>How an any-angle search ended.</summary>
internal enum SearchEnd : byte
{
    Found,
    /// <summary>Everything within reach was looked at and no goal is there.</summary>
    NoWay,
    /// <summary>The same, but the ground looked at runs into tiles the map doesn't have yet.</summary>
    NeedsTiles,
    /// <summary>Stopped at its limit of nodes, or told to stop. It says nothing about whether there is a way.</summary>
    GaveUp,
}

/// <summary>A place a search may end at: a polygon and a point on it.</summary>
internal readonly record struct Goal(long Polygon, Vector3 At);

/// <summary>
/// The shortest any-angle way over the ground map's polygons (Polyanya: Cui, Harabor and Grastien, "Compromise-free Pathfinding on a
/// Navigation Mesh", IJCAI 2017), after <c>vleue/polyanya</c>'s <c>src/instance.rs</c> (MIT, see NOTICE.md), with links, several goals and a
/// limit. It walks stretches of edges instead of polygons: a node is the last point the way turned at (its root), a stretch of an edge that
/// can be seen from there, and the polygon behind it. Taking a node on through that polygon gives the stretches seen straight on, and, where
/// an end of the stretch is an obstacle's corner, those seen after turning there. The first goal taken from the queue is the nearest.
/// </summary>
/// <remarks>
/// <para>
/// Exact: walking, at its length seen from above, and links at the filter's price. Not known here: slopes (today's price has the climb from one
/// corner to the next in it), water, learned and shipped extra costs and the line to keep away from. A way's <see cref="Cost"/> is thus the least
/// anything can cost by the filter's prices; <see cref="GroundMap"/> weighs what this search leaves out.
/// </para>
/// <para>
/// Differences from the library: corners have names of their own (tile and number), so floors over each other never cut each other off;
/// links are nodes, with the point they are taken from; a goal on the start's polygon waits in the queue, for a link may be cheaper; what is
/// behind another way all along an edge is dropped (<see cref="Overtaken(in Node)"/>), and with it all that leads on from a landing one gets to as cheaply without it.
/// </para>
/// One search at a time; the buffers stay for the next.
/// </remarks>
internal sealed class AnyAngleSearch
{
    /// <summary>A search stops after this many nodes: a little over twice what the longest one measured took (434,000, in zone 614).</summary>
    internal const int MostNodes = 1_000_000;
    /// <summary>
    /// Room for this many nodes (about 7 MB) is always kept from one search to the next; more only while the last search needed a good part of it.
    /// (It lies there until the next search either way, and one question often is several searches in a row: making it anew each time took about a tenth of the longest.)
    /// </summary>
    private const int MostKept = 1 << 16;
    /// <summary>Lengths and distances from a line under this are nothing, in yalms.</summary>
    private const double Near = 1e-7;
    /// <summary>A corner reached this much dearer than before is dropped: under it, rounding could drop the better of two equals.</summary>
    private const double Tie = 1e-9;
    /// <summary>A single way on is followed without the queue this many polygons at most.</summary>
    private const int MostStraightOn = 64;

    private enum Step : byte { Start, Walk, Landing, End }

    private struct Node
    {
        /// <summary>The last point the way turned at, and the ends of the stretch seen from it (left and right seen from the root). For a landing: where the link was taken and the corner before it.</summary>
        public Flat Root, Left, Right;
        /// <summary>The way's cost up to the root.</summary>
        public double Cost;
        /// <summary>The polygon behind the stretch, and the one it was seen through.</summary>
        public long Polygon, Before;
        /// <summary>For a landing: the link taken.</summary>
        public long Link;
        /// <summary>The names of the root (-1: the start) and of the points at the stretch's ends (-1: somewhere along an edge).</summary>
        public int RootName, LeftName, RightName;
        /// <summary>The names of the two ends of the whole piece of an edge the stretch lies on, its first and its last.</summary>
        public int First, Last;
        public int Parent;
        /// <summary>The next node that came into the same polygon.</summary>
        public int NextHere;
        public Step Step;
        /// <summary>For a landing: the way turned at <see cref="Right"/> before the link was taken at <see cref="Left"/>.</summary>
        public bool Turned;
    }

    /// <summary>A tile this search has come to: its view, and where its points and polygons start in the search's own lists.</summary>
    private readonly record struct Touched(TileView View, int Index, int Points, int Polygons);

    private readonly DtNavMesh mesh;
    private readonly TileViews views;
    private readonly TileViewBuilder builder;
    private readonly PriorityQueue<int, double> queue = new();
    private readonly List<Touched> touched = new();
    private readonly int[] place;
    private Node[] nodes = new Node[1024];
    private int count;
    /// <summary>By name (points, then the two ends of each link): the least it was reached at, and which corner it is (0 not asked yet, -1 none, else the corner's name plus 1).</summary>
    private double[] least = new double[4096];
    private int[] corner = new int[4096];
    /// <summary>By name: the least some way so far gets to the point for, whether it turns there or not (<see cref="Overtaken"/>).</summary>
    private double[] seen = new double[4096];
    private int names;
    /// <summary>By polygon: the last node that came into it, or -1.</summary>
    private int[] here = new int[2048];
    private int polygons;
    private Goal[] goals = new Goal[1];
    private Flat[] targets = new Flat[1];
    private int goalCount;
    private IDtQueryFilter filter = null!;
    private bool dry;
    private IReadOnlySet<long>? shut, open, only;
    private double most;
    /// <summary>Where the corners of the polygons to keep off lie, in twentieths of a yalm.</summary>
    private readonly HashSet<(int X, int Z)> round = new();
    private long tick;

    /// <summary>Whether some ground is kept off in this search.</summary>
    private bool Restricted => dry || shut != null || only != null;

    private int found = -1;
    /// <summary>The least a way can cost that this search passed over because it can't be told for sure (<see cref="Floor"/>).</summary>
    private double doubtful;

    public AnyAngleSearch(DtNavMesh mesh, TileViews views, Func<TileCoord, bool> has)
    {
        this.mesh = mesh;
        this.views = views;
        builder = new TileViewBuilder(mesh, has);
        place = new int[mesh.GetMaxTiles()];
    }

    /// <summary>What the way found costs: its length seen from above and its links' prices.</summary>
    public double Cost { get; private set; }

    /// <summary>
    /// No way costs less, seen from above: <see cref="Cost"/>, or less than that where a way in and out over one stretch of a border was passed over (<see cref="TurnsBack"/>)
    /// or a way led over ground at a folded polygon (<see cref="Kind.Folded"/>). Then the way found need not be the shortest.
    /// </summary>
    public double Floor => Math.Min(Cost, doubtful);

    /// <summary>Which of the goals the way ends at.</summary>
    public int GoalReached { get; private set; }

    /// <summary>How many nodes the last search made.</summary>
    public int Nodes => count;

    /// <param name="dry">Keep out of water (the start's and the goals' own polygons don't count).</param>
    /// <param name="shut">Polygons to keep off, the same way.</param>
    /// <param name="open">Polygons open all the same.</param>
    /// <param name="only">All the ground there is for this search; null: no limit.</param>
    /// <param name="most">A way that costs more than this counts as none.</param>
    /// <param name="patience">How many nodes it makes before it asks <paramref name="inVain"/>.</param>
    /// <param name="inVain">Asked once: whether there can't be a way, so that it needn't go on.</param>
    public SearchEnd Find(long from, Vector3 start, ReadOnlySpan<Goal> to, IDtQueryFilter filter, bool dry = false, IReadOnlySet<long>? shut = null,
        IReadOnlySet<long>? open = null, IReadOnlySet<long>? only = null, double most = double.PositiveInfinity, int limit = MostNodes, CancellationToken stop = default, int patience = 0, Func<bool>? inVain = null)
    {
        Begin(to, filter);
        (this.dry, this.shut, this.open, this.only, this.most) = (dry, shut, open, only, most);
        RoundShut();
        try
        {
            if (stop.IsCancellationRequested) return SearchEnd.GaveUp;
            var root = On(from, new Flat(start.X, start.Z));
            for (var g = 0; g < goalCount; g++) targets[g] = On(goals[g].Polygon, new Flat(goals[g].At.X, goals[g].At.Z));
            Add(new Node { Root = root, Polygon = from, RootName = -1, LeftName = -1, RightName = -1, Parent = -1, Step = Step.Start });
            if (Leave(0) is >= 0 and var next) Queue(next);
            while (queue.TryDequeue(out var at, out _))
            {
                if (inVain != null && count > patience)
                {
                    if (inVain()) return SearchEnd.NoWay;
                    inVain = null;
                }
                if (nodes[at].Step == Step.End) return Arrived(at);
                if (count > limit || stop.IsCancellationRequested) return SearchEnd.GaveUp;
                for (var on = 0; at >= 0 && on < MostStraightOn; on++) at = Take(at);
                if (at >= 0) Queue(at);
            }
            return RanOut() ? SearchEnd.NeedsTiles : SearchEnd.NoWay;
        }
        finally
        {
            views.Trim();
            // The search is kept for the next question: held on to, the rules of this one would keep the visit they know, and its map.
            this.filter = null!;
            this.shut = this.open = this.only = null;
        }
    }

    private void Begin(ReadOnlySpan<Goal> to, IDtQueryFilter filter)
    {
        foreach (var t in touched) place[t.Index] = 0;
        touched.Clear();
        queue.Clear();
        if (nodes.Length > MostKept && count < nodes.Length / 8) nodes = new Node[1024];
        count = names = polygons = 0;
        found = -1;
        doubtful = double.PositiveInfinity;
        this.filter = filter;
        if (goals.Length < to.Length) (goals, targets) = (new Goal[to.Length], new Flat[to.Length]);
        to.CopyTo(goals);
        goalCount = to.Length;
        tick = views.Tick();
    }

    private SearchEnd Arrived(int at)
    {
        found = at;
        Cost = nodes[at].Cost + Flat.Distance(nodes[at].Root, nodes[at].Left);
        GoalReached = nodes[at].LeftName;
        return SearchEnd.Found;
    }

    /// <summary>Whether any polygon looked at has an edge towards a tile the map doesn't have.</summary>
    private bool RanOut()
    {
        foreach (var t in touched)
            for (var p = 0; p < t.View.Polygons; p++)
                if ((t.View.Kinds[p] & Kind.Open) != 0 && here[t.Polygons + p] >= 0) return true;
        return false;
    }

    /// <summary>
    /// The polygons the way found runs through, start's to goal's, links among them, as Detour's own search would name them. 0 when the room
    /// given is too small.
    /// </summary>
    public int Corridor(Span<long> into)
    {
        var length = 0;
        for (var at = nodes[found].Parent; at >= 0; at = nodes[at].Parent) length += nodes[at].Step == Step.Landing ? 2 : 1;
        if (length > into.Length) return 0;
        var k = length;
        for (var at = nodes[found].Parent; at >= 0; at = nodes[at].Parent)
        {
            into[--k] = nodes[at].Polygon;
            if (nodes[at].Step == Step.Landing) into[--k] = nodes[at].Link;
        }
        return length;
    }

    /// <summary>The points the way turns at, start to goal without the two, each with a polygon it lies on. For a way without links.</summary>
    public List<(Flat At, long Polygon)> Turns()
    {
        var turns = new List<(Flat At, long Polygon)>();
        for (var at = found; nodes[at].Parent is >= 0 and var before; at = before)
            if (nodes[at].RootName >= 0 && nodes[at].RootName != nodes[before].RootName) turns.Add((nodes[at].Root, nodes[before].Polygon));
        turns.Reverse();
        return turns;
    }

    // ---- names ----

    /// <summary>The tile a polygon lies in, its view made and its places in the lists set aside on the first visit.</summary>
    private Touched TileAt(int index)
    {
        if (place[index] is > 0 and var known) return touched[known - 1];
        var view = views.Of(index, builder);
        view.LastUsed = tick;
        var tile = new Touched(view, index, names, polygons);
        touched.Add(tile);
        place[index] = touched.Count;
        var (n, p) = (names + view.Points.Length + 2 * view.Links, polygons + view.Polygons);
        if (n > least.Length)
        {
            Array.Resize(ref least, Math.Max(n, least.Length * 2));
            Array.Resize(ref corner, least.Length);
            Array.Resize(ref seen, least.Length);
        }
        if (p > here.Length) Array.Resize(ref here, Math.Max(p, here.Length * 2));
        least.AsSpan(names, n - names).Fill(double.PositiveInfinity);
        corner.AsSpan(names, n - names).Clear();
        seen.AsSpan(names, n - names).Fill(double.PositiveInfinity);
        here.AsSpan(polygons, p - polygons).Fill(-1);
        (names, polygons) = (n, p);
        if (dry) RoundWater(tile);
        return tile;
    }

    /// <summary>Ground kept off is an obstacle like any other: a way may turn at every point of it.</summary>
    private void RoundWater(Touched tile)
    {
        for (var p = 0; p < tile.View.Polygons; p++)
            if ((tile.View.Kinds[p] & Kind.Water) != 0)
                foreach (var piece in tile.View.Ring(p)) corner[tile.Points + piece.A] = tile.Points + piece.A + 1;
    }

    /// <summary>
    /// The same for the polygons named, by where their corners lie: so the points at the same places in the tiles beside are known too. A
    /// point too many (one on another floor, say) costs only time.
    /// </summary>
    private void RoundShut()
    {
        round.Clear();
        if (shut == null) return;
        foreach (var reference in shut)
        {
            mesh.GetTileAndPolyByRefUnsafe(reference, out var tile, out var poly);
            for (var k = 0; k < poly.vertCount; k++)
            {
                double x = tile.data.verts[poly.verts[k] * 3] * 20.0, z = tile.data.verts[poly.verts[k] * 3 + 2] * 20.0;
                for (var i = 0; i < 4; i++) round.Add(((int)Math.Floor(x + (i & 1) - 0.1), (int)Math.Floor(z + (i >> 1) - 0.1)));
                round.Add(((int)Math.Round(x), (int)Math.Round(z)));
            }
        }
    }

    private bool TurnsRoundShut(Flat at) => round.Count > 0 && round.Contains(((int)Math.Round(at.X * 20), (int)Math.Round(at.Z * 20)));

    private Touched TileOf(long reference, out int polygon)
    {
        DtDetour.DecodePolyId(reference, out _, out var index, out polygon);
        return TileAt(index);
    }

    private Flat On(long reference, Flat point) => TileOf(reference, out var polygon).View.Onto(polygon, point);

    /// <summary>The corner at a point, by the one name it has whichever tile it was seen from; -1 where a way has nothing to turn round.</summary>
    private int CornerAt(int name)
    {
        if (name < 0) return -1;
        if (corner[name] == 0)
        {
            var one = FindCorner(name); // Before the list is touched: looking into a neighbour can make it grow.
            corner[name] = one < 0 ? -1 : one + 1;
        }
        return corner[name] < 0 ? -1 : corner[name] - 1;
    }

    private int FindCorner(int name)
    {
        // The tile whose points hold the name: they were given out in the order the tiles were come to.
        int low = 0, high = touched.Count - 1;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (touched[middle].Points <= name) low = middle;
            else high = middle - 1;
        }
        var tile = touched[low];
        var point = name - tile.Points;
        if (TurnsRoundShut(tile.View.Points[point])) return name;
        if (tile.View.Turnings[point] != Turning.Border) return tile.View.Turnings[point] == Turning.Corner ? name : -1;
        var settled = views.Settle(tile.Index, tile.View, point, builder);
        if (settled < 0) return dry && settled == TileViews.Shore ? name : -1;
        return TileAt((int)((settled - 1) >> 32)).Points + (int)((settled - 1) & uint.MaxValue);
    }

    // ---- nodes ----

    private int Add(in Node node)
    {
        if (count == nodes.Length) Array.Resize(ref nodes, count * 2);
        nodes[count] = node;
        return count++;
    }

    private bool Dearer(int name, double cost) => name >= 0 && cost > least[name] + Tie;

    /// <summary>A node to look at later, unless its root was already reached for less. Its place in the list, or -1.</summary>
    private int Offer(in Node node)
    {
        if (node.RootName >= 0)
        {
            if (Dearer(node.RootName, node.Cost)) return -1;
            if (node.Cost < least[node.RootName]) least[node.RootName] = node.Cost;
        }
        return Add(node);
    }

    private void Queue(int at)
    {
        ref var node = ref nodes[at];
        if (node.Step == Step.End)
        {
            Enqueue(at, node.Cost + Flat.Distance(node.Root, node.Left));
            return;
        }
        Enqueue(at, Least(node));
    }

    /// <summary>The least a way through a node can cost.</summary>
    private double Least(in Node node)
        => node.Step == Step.Walk ? Least(node.Cost, node.Root, node.Left, node.Right) : Least(node.Cost, node.Root, node.Root, node.Root);

    private double Least(double cost, Flat root, Flat left, Flat right)
    {
        var ahead = double.PositiveInfinity;
        for (var g = 0; g < goalCount; g++) ahead = Math.Min(ahead, Ahead(root, left, right, targets[g]));
        return cost + ahead;
    }

    private void Enqueue(int at, double least)
    {
        if (least <= most) queue.Enqueue(at, least);
    }

    /// <summary>
    /// The least it can be from a root through its stretch to a goal: straight, or bent at the stretch's nearer end. A goal on the root's own
    /// side is seen in the mirror of the stretch, as a way to it has to come back.
    /// </summary>
    private static double Ahead(Flat root, Flat left, Flat right, Flat goal)
    {
        var along = right - left;
        var length = along.Length;
        if (length < Near) return Flat.Distance(root, left) + Flat.Distance(left, goal);
        along *= 1 / length;
        double rootOff = Flat.Cross(along, root - left), goalOff = Flat.Cross(along, goal - left);
        double rootAlong = Flat.Dot(root - left, along), goalAlong = Flat.Dot(goal - left, along);
        var off = Math.Abs(rootOff) + Math.Abs(goalOff);
        var at = off < 1e-12 ? rootAlong : rootAlong + (goalAlong - rootAlong) * (Math.Abs(rootOff) / off);
        at = Math.Clamp(at, 0, length);
        return Math.Sqrt(rootOff * rootOff + (rootAlong - at) * (rootAlong - at)) + Math.Sqrt(goalOff * goalOff + (goalAlong - at) * (goalAlong - at));
    }

    /// <summary>Takes a node into its polygon. Where exactly one way leads on, that node (to be taken at once), else -1 and the rest is in the queue.</summary>
    private int Take(int at)
    {
        var node = nodes[at];
        if (Dearer(node.RootName, node.Cost) || Shut(node.Polygon)) return -1;
        if (node.Step == Step.Walk && (Overtaken(node) || SeesAll(node) && WentRound(node))) return -1;
        return Leave(at);
    }

    /// <summary>
    /// Whether another way is shorter to every point of a node's stretch: one that gets to an end of the edge the stretch lies on and walks
    /// along the edge from there. Going away from that end the other way gets longer by all of each step and this one by no more than that,
    /// so where this one is still behind at the far end of the stretch it is behind all along it, and no shortest way comes through here.
    /// </summary>
    private bool Overtaken(in Node node)
    {
        var tile = TileOf(node.Before, out _);
        var points = tile.View.Points;
        return Overtaken(node.First, points[node.First - tile.Points], node.Left, node.Root, node.Cost) || Overtaken(node.Last, points[node.Last - tile.Points], node.Right, node.Root, node.Cost);
    }

    /// <summary>The same from one end of the edge, with the end of the stretch that is farther from it.</summary>
    private bool Overtaken(int end, Flat at, Flat far, Flat root, double cost)
        => seen[end] < double.PositiveInfinity && seen[end] + Flat.Distance(at, far) < cost + Flat.Distance(root, far) - Near;

    /// <summary>
    /// Whether the polygon was already looked at from the same corner of it. Most corners have an obstacle at them, which ends the way round
    /// them. Where sheets of ground lie over each other at a tile's border, and at a point only taken for a corner (<see cref="RoundShut"/>,
    /// <see cref="RoundWater"/>), there may be none, and the search would go round it for ever.
    /// </summary>
    private bool WentRound(in Node node)
    {
        var tile = TileOf(node.Polygon, out var polygon);
        for (var k = here[tile.Polygons + polygon]; k >= 0; k = nodes[k].NextHere)
            if (nodes[k].RootName == node.RootName && nodes[k].Cost <= node.Cost + Tie && SeesAll(nodes[k])) return true;
        return false;
    }

    /// <summary>
    /// Everything that leads on from a node: the goals on its polygon, the links taken there, the stretches to the next polygons. All of it
    /// goes into the queue, but where one stretch is all there is, that node is given back to be taken at once.
    /// </summary>
    private int Leave(int at)
    {
        var node = nodes[at];
        var tile = TileOf(node.Polygon, out var polygon);
        if ((tile.View.Kinds[polygon] & Kind.Folded) != 0) doubtful = Math.Min(doubtful, Least(node));
        nodes[at].NextHere = here[tile.Polygons + polygon];
        here[tile.Polygons + polygon] = at;
        var before = count;
        for (var g = 0; g < goalCount; g++)
            if (goals[g].Polygon == node.Polygon) Finish(at, node, g);
        foreach (var exit in tile.View.ExitsOf(polygon)) TakeLink(at, node, exit);
        for (var k = before; k < count; k++) Queue(k);
        var walks = count;
        Cross(at, node, tile, polygon);
        if (count == walks + 1 && walks == before) return walks;
        for (var k = walks; k < count; k++) Queue(k);
        return -1;
    }

    private void Finish(int at, in Node node, int goal)
    {
        var target = targets[goal];
        if (!See(node, target, out var root, out var name, out var cost)) return;
        Add(new Node { Root = root, Left = target, Cost = cost, RootName = name, LeftName = goal, RightName = -1, Parent = at, Step = Step.End });
    }

    /// <summary>
    /// The link's landing as a node, at the way's cost to the take-off and the filter's price for the link (its kind, its length, learned
    /// failures on it, the line to keep away from: all of them the same whoever takes it, so exact).
    /// </summary>
    private void TakeLink(int at, in Node node, in Exit exit)
    {
        if (exit.Landing == node.Polygon) return;
        mesh.GetTileAndPolyByRefUnsafe(exit.Link, out var carrier, out var over);
        if (!filter.PassFilter(exit.Link, carrier, over) || !See(node, exit.From, out var root, out var name, out var cost)) return;
        var (on, off) = (Corner(carrier.data, over.verts[exit.Entered]), Corner(carrier.data, over.verts[1 - exit.Entered]));
        cost += Flat.Distance(root, exit.From)
            + filter.GetCost(on, off, node.Polygon, null, null, exit.Link, carrier, over, exit.Landing, null, null);
        var tile = TileOf(exit.Link, out _);
        var landing = tile.Points + tile.View.Points.Length + 2 * (over.index - carrier.data.header.offMeshBase) + exit.Entered;
        Offer(new Node
        {
            Root = On(exit.Landing, exit.To), Left = exit.From, Right = root, Cost = cost, Polygon = exit.Landing, Link = exit.Link,
            RootName = landing, LeftName = -1, RightName = -1, Parent = at, Step = Step.Landing, Turned = name != node.RootName,
        });
    }

    private static RcVec3f Corner(DtMeshData data, int v) => new(data.verts[v * 3], data.verts[v * 3 + 1], data.verts[v * 3 + 2]);

    /// <summary>Whether the search was told to keep off a polygon. One with a goal on it is always open.</summary>
    private bool Shut(long reference)
    {
        if (!Restricted) return false;
        if (only?.Contains(reference) == false) return true;
        if (!(dry && (TileOf(reference, out var polygon).View.Kinds[polygon] & Kind.Water) != 0) && shut?.Contains(reference) != true) return false;
        return open?.Contains(reference) != true && !HasGoal(reference);
    }

    private bool HasGoal(long reference)
    {
        for (var g = 0; g < goalCount; g++) if (goals[g].Polygon == reference) return true;
        return false;
    }

    /// <summary>
    /// Where a node's way to a point of its polygon starts straight from: its root when the point is seen through the stretch, else the end of
    /// the stretch it bends round. False where that end is no corner (another node has the better way there).
    /// </summary>
    private bool See(in Node node, Flat point, out Flat root, out int name, out double cost)
    {
        (root, name, cost) = (node.Root, node.RootName, node.Cost);
        if (SeesAll(node)) return true;
        var (left, right) = (node.Left - root, node.Right - root);
        bool bendsLeft, bendsRight;
        if (InLine(node))
        {
            if (Math.Abs(Flat.Cross((node.Left - node.Right).Unit, point - node.Right)) < Near) return true;
            bendsLeft = left.Length < right.Length;
            bendsRight = !bendsLeft;
        }
        else
        {
            bendsLeft = Flat.Cross(left.Unit, point - root) > Near;
            bendsRight = !bendsLeft && Flat.Cross(right.Unit, point - root) < -Near;
        }
        if (!bendsLeft && !bendsRight) return true;
        name = CornerAt(bendsLeft ? node.LeftName : node.RightName);
        root = bendsLeft ? node.Left : node.Right;
        cost += Flat.Distance(node.Root, root);
        return name >= 0;
    }

    /// <summary>Whether everything in the polygon behind is seen: the root lies on it, or on the very stretch.</summary>
    private static bool SeesAll(in Node node)
        => node.Step != Step.Walk || Flat.Distance(node.Root, node.Left) < Near || Flat.Distance(node.Root, node.Right) < Near
            || InLine(node) && Flat.Dot(node.Left - node.Root, node.Right - node.Root) < 0;

    /// <summary>Whether the root lies on the line the stretch lies on, so that it sees nothing but the nearer end of it.</summary>
    private static bool InLine(in Node node) => Math.Abs(Flat.Cross(node.Left - node.Right, node.Root - node.Right)) < Near * Flat.Distance(node.Left, node.Right);

    /// <summary>
    /// The stretches of the polygon's other edges, each cut where the lines of sight past the two ends of the node's own stretch fall on it:
    /// between them seen from the same root, outside them only after turning at that end, where it is a corner.
    /// </summary>
    private void Cross(int at, in Node node, Touched tile, int polygon)
    {
        var (root, cost, name) = (node.Root, node.Cost, node.RootName);
        var all = SeesAll(node);
        if (!all && InLine(node))
        {
            // Along a wall to the nearer end of the stretch, and round it.
            var left = Flat.Distance(root, node.Left) < Flat.Distance(root, node.Right);
            name = CornerAt(left ? node.LeftName : node.RightName);
            var end = left ? node.Left : node.Right;
            cost += Flat.Distance(root, end);
            if (name < 0 || Dearer(name, cost)) return;
            (root, all) = (end, true);
        }
        Flat toLeft = default, toRight = default;
        double leftCost = 0, rightCost = 0;
        int leftCorner = -1, rightCorner = -1;
        if (!all)
        {
            (toLeft, toRight) = (node.Left - root, node.Right - root);
            double leftLength = toLeft.Length, rightLength = toRight.Length;
            (leftCost, rightCost) = (cost + leftLength, cost + rightLength);
            (toLeft, toRight) = (toLeft * (1 / leftLength), toRight * (1 / rightLength));
            leftCorner = CornerAt(node.LeftName);
            rightCorner = CornerAt(node.RightName);
            if (Dearer(leftCorner, leftCost)) leftCorner = -1;
            if (Dearer(rightCorner, rightCost)) rightCorner = -1;
        }
        var points = tile.View.Points;
        // Not asked with the root already on the stretch, though the two sheets can lie yalms apart there. Asking Apart took away only 3 in 100 of such turns
        // (7392 to 7144 in five zones) and 5 of the 278 ways through the air: they come of joins of the map that fit at one end only, and Detour's ways take them too.
        var over = all ? tile.Index : IndexOf(node.Before);
        foreach (var piece in tile.View.Ring(polygon))
        {
            if (piece.To == 0 || piece.To == node.Before || Pointless(piece.To, tile) || Shut(piece.To)) continue;
            Flat a = points[piece.A], b = points[piece.B];
            var back = over != tile.Index && IndexOf(piece.To) == over;
            if (back && TurnsBack(node, a, b)) continue;
            double fromRight = 0, toLeftAt = 1;
            if (!all)
            {
                double ra = Flat.Cross(toRight, a - root), rb = Flat.Cross(toRight, b - root);
                double la = Flat.Cross(toLeft, a - root), lb = Flat.Cross(toLeft, b - root);
                // A stretch that runs along the line of sight itself is seen, end on: the way may turn at its nearer end.
                fromRight = rb < -Near || rb <= Near && Math.Abs(ra) > Near ? 1 : ra >= -Near ? 0 : ra / (ra - rb);
                toLeftAt = la > Near || la >= -Near && Math.Abs(lb) > Near ? 0 : lb <= Near ? 1 : la / (la - lb);
            }
            var r = fromRight <= 0 ? a : fromRight >= 1 ? b : Flat.Lerp(a, b, fromRight);
            var l = toLeftAt <= 0 ? a : toLeftAt >= 1 ? b : Flat.Lerp(a, b, toLeftAt);
            int first = tile.Points + piece.A, last = tile.Points + piece.B;
            if (fromRight > 0 && rightCorner >= 0 && !(back && Apart(node, piece.To, node.Right)))
                Walk(at, node, piece.To, node.Right, rightCorner, rightCost, r, fromRight >= 1 ? last : -1, a, first, first, a, last, b);
            if (toLeftAt > fromRight && Flat.Distance(l, r) > Near)
                Walk(at, node, piece.To, root, name, cost, l, toLeftAt >= 1 ? last : -1, r, fromRight <= 0 ? first : -1, first, a, last, b);
            if (toLeftAt < 1 && leftCorner >= 0 && !(back && Apart(node, piece.To, node.Left)))
                Walk(at, node, piece.To, node.Left, leftCorner, leftCost, b, last, l, toLeftAt <= 0 ? first : -1, first, a, last, b);
        }
    }

    /// <summary>
    /// Whether a piece of an edge that leads back into the tile the node comes from lies on the node's own stretch: then a second sheet of ground hangs on that stretch
    /// of the border too, over or under the first. No line of sight goes over a line and back over it, so from one sheet to the other the way
    /// has to come to the border and turn there. Where the two really meet isn't known here (their heights can be yalms apart at one end), so such a way is
    /// left to Detour, and only the least it can cost is kept (<see cref="Floor"/>).
    /// </summary>
    private bool TurnsBack(in Node node, Flat a, Flat b)
    {
        var along = node.Right - node.Left;
        var length = along.Length;
        along *= 1 / length;
        double from = Flat.Dot(a - node.Left, along), to = Flat.Dot(b - node.Left, along);
        (from, to) = (Math.Clamp(Math.Min(from, to), 0, length), Math.Clamp(Math.Max(from, to), 0, length));
        // Two polygons side by side only touch there, to within the rounding of their corners.
        if (to - from <= Math.Min(TileViewBuilder.Same, length / 2)) return false;
        doubtful = Math.Min(doubtful, Least(node.Cost, node.Root, node.Left + along * from, node.Left + along * to));
        return true;
    }

    /// <summary>
    /// The same where the two sheets lie side by side and only touch, at the end of the node's stretch: whether one lies there too high over the other for
    /// a way to turn from it onto the other. Detour joins each of them to the polygon between all along its edge, though it may fit there at one end only.
    /// </summary>
    private bool Apart(in Node node, long beyond, Flat at)
    {
        if (HeightAt(node.Before, at, out var climb) is not { } one || HeightAt(beyond, at, out _) is not { } other || Math.Abs(one - other) <= climb) return false;
        doubtful = Math.Min(doubtful, Least(node.Cost, node.Root, at, at));
        return true;
    }

    /// <summary>How high a polygon's outline lies at a point of it; null for a point off it.</summary>
    private double? HeightAt(long reference, Flat at, out float climb)
    {
        mesh.GetTileAndPolyByRefUnsafe(reference, out var tile, out var poly);
        climb = tile.data.header.walkableClimb;
        for (var j = 0; j < poly.vertCount; j++)
        {
            RcVec3f a = Corner(tile.data, poly.verts[j]), b = Corner(tile.data, poly.verts[(j + 1) % poly.vertCount]);
            Flat from = new(a.X, a.Z), along = new Flat(b.X, b.Z) - from;
            var t = Math.Clamp(Flat.Dot(at - from, along) / Flat.Dot(along, along), 0, 1);
            if (Flat.Distance(from + along * t, at) < TileViewBuilder.Same) return a.Y + (b.Y - a.Y) * t;
        }
        return null;
    }

    private static int IndexOf(long reference)
    {
        DtDetour.DecodePolyId(reference, out _, out var index, out _);
        return index;
    }

    private void Walk(int at, in Node node, long to, Flat root, int name, double cost, Flat left, int leftName, Flat right, int rightName, int first, Flat a, int last, Flat b)
    {
        if (name >= 0)
        {
            if (cost > least[name] + Tie) return;
            if (cost < least[name]) least[name] = cost;
        }
        Reach(leftName, left, cost + Flat.Distance(root, left));
        Reach(rightName, right, cost + Flat.Distance(root, right));
        if (Overtaken(first, a, left, root, cost) || Overtaken(last, b, right, root, cost)) return;
        if (count == nodes.Length) Array.Resize(ref nodes, count * 2);
        ref var next = ref nodes[count++];
        (next.Root, next.Left, next.Right, next.Cost, next.Polygon, next.Before) = (root, left, right, cost, to, node.Polygon);
        (next.RootName, next.LeftName, next.RightName, next.Parent, next.Step) = (name, leftName, rightName, at, Step.Walk);
        (next.First, next.Last) = (first, last);
    }

    /// <summary>A point was got to for this much. Not where ground beside it is kept off: there the edge that leaves it may only be got to round that.</summary>
    private void Reach(int name, Flat at, double cost)
    {
        if (name >= 0 && cost < seen[name] && !(TurnsRoundShut(at) || dry && corner[name] == name + 1)) seen[name] = cost;
    }

    /// <summary>A dead end with no goal on it (told only of tiles already come to: looking into the others costs more than it saves).</summary>
    private bool Pointless(long reference, Touched from)
    {
        DtDetour.DecodePolyId(reference, out _, out var index, out var polygon);
        if (index != from.Index)
        {
            if (place[index] == 0) return false;
            from = touched[place[index] - 1];
        }
        return (from.View.Kinds[polygon] & Kind.DeadEnd) != 0 && !HasGoal(reference);
    }
}
