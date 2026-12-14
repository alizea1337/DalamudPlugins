using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Move;

namespace Provenance.Core.Logic.Nav.Climb;

/// <summary>The box a climb is searched in.</summary>
internal readonly record struct ClimbBounds(Vector3 Min, Vector3 Max)
{
    public bool Contains(Vector3 at) => at.X >= Min.X && at.X <= Max.X && at.Y >= Min.Y && at.Y <= Max.Y && at.Z >= Min.Z && at.Z <= Max.Z;
}

internal sealed record ClimbOptions
{
    /// <summary>The longest frame the run allows, in seconds: every jump must hold with the press a frame early or late.</summary>
    public float Frame { get; init; } = 1f / 18;
    /// <summary>The distance between two standing points the search tries, in yalms.</summary>
    public float Spacing { get; init; } = 0.5f;
    /// <summary>The most standing points the search takes up before it gives up.</summary>
    public int Budget { get; init; } = 20000;
    /// <summary>
    /// The middle of the goal, when known, and how far from it the goal reaches: the search then heads for it first (A*),
    /// and still finds the quickest climb.
    /// </summary>
    public Vector3? Target { get; init; }
    public float TargetRadius { get; init; }
    /// <summary>How many jumps are proved at once; the ground must allow it (<see cref="TiledGround"/> and <see cref="ExactGround"/> do).</summary>
    public int Threads { get; init; } = 1;
}

internal enum ClimbOutcome : byte { Reached, Unreachable, OutOfBudget, NoStart }

internal enum ClimbMove : byte { Walk, Jump }

/// <summary>
/// One leg of a climb. A walk follows <see cref="Points"/> from <see cref="From"/> to <see cref="To"/>. A jump starts standing (or
/// moving) at <see cref="From"/>, holds <see cref="Heading"/> at <see cref="Gait"/>, presses Jump at <see cref="Press"/> (from
/// standing: <see cref="Lead"/> seconds after forward), leaves the ground at <see cref="LiftOff"/> and comes down at
/// <see cref="To"/>; <see cref="Slack"/> is the landing floor left over.
/// </summary>
internal sealed record ClimbLeg(ClimbMove Move, Vector3 From, Vector3 To, IReadOnlyList<Vector3> Points,
    JumpGait Gait = JumpGait.Run, Vector3 Heading = default, Vector3 Press = default, Vector3 LiftOff = default, float Slack = 0, float Lead = 0);

/// <summary>A climb's outcome and legs; <see cref="Nodes"/> is how many points the search took up, <see cref="Highest"/> the highest it got to.</summary>
internal sealed record ClimbPlan(ClimbOutcome Outcome, IReadOnlyList<ClimbLeg> Legs, float Seconds, int Nodes, Vector3 Highest = default);

/// <summary>
/// Plans a climb on foot from a standing point to a goal: walks between standing points a <see cref="ClimbOptions.Spacing"/>
/// apart, and jumps proved by <see cref="ClimbJump"/> wherever the floor ahead ends or rises. The search is Dijkstra on the
/// seconds each leg takes (A* with <see cref="ClimbOptions.Target"/>), so the climb found is the quickest one the model believes in.
/// </summary>
internal static class ClimbPlanner
{
    private const int Headings = 16;
    /// <summary>
    /// The ways a jump is tried: a run, a walk, and from standing with forward held 0 to 0.16 s before Jump, every 0.02 s. A short lead
    /// is a short run-up for boards too small for a full one.
    /// </summary>
    internal static readonly (JumpGait Gait, float Lead)[] Gaits =
        [(JumpGait.Run, 0), (JumpGait.Walk, 0), (JumpGait.Stand, 0), (JumpGait.Stand, 0.02f), (JumpGait.Stand, 0.04f), (JumpGait.Stand, 0.06f), (JumpGait.Stand, 0.08f),
            (JumpGait.Stand, 0.1f), (JumpGait.Stand, 0.12f), (JumpGait.Stand, 0.14f), (JumpGait.Stand, 0.16f)];

    private readonly record struct Key(int X, int Z, int Y);

    public static ClimbPlan Plan(IClimbGround ground, GroundSettings settings, MovementModel model, Vector3 start,
        Func<Vector3, bool> goal, ClimbBounds bounds, ClimbOptions options)
    {
        if (Standing(ground, settings, start) is not { } standing) return new ClimbPlan(ClimbOutcome.NoStart, [], 0, 0);
        start = standing;

        var spacing = options.Spacing;
        var at = new List<Vector3>();
        var cost = new List<float>();
        var from = new List<int>();
        var via = new List<ClimbLeg?>();
        var done = new List<bool>();
        var index = new Dictionary<Key, int>();
        var open = new PriorityQueue<int, float>();
        // Never more than the seconds left: across at a run, up at a run on the steepest walkable slope.
        var climbRate = model.RunSpeed * MathF.Tan(settings.MaxSlope * MathF.PI / 180);
        float Left(Vector3 p)
        {
            if (options.Target is not { } target) return 0;
            var across = MathF.Max(0, new Vector2(target.X - p.X, target.Z - p.Z).Length() - options.TargetRadius);
            var up = MathF.Max(0, target.Y - options.TargetRadius - p.Y);
            return MathF.Max(across / model.RunSpeed, up / climbRate);
        }
        Key KeyOf(Vector3 p) => new((int)MathF.Round(p.X / spacing), (int)MathF.Round(p.Z / spacing), (int)MathF.Round(p.Y / settings.CellHeight));

        void Offer(Vector3 p, float seconds, int parent, ClimbLeg? leg)
        {
            var key = KeyOf(p);
            if (index.TryGetValue(key, out var known))
            {
                if (done[known] || cost[known] <= seconds) return;
                // A jump's landing and a standing point may share a key: the cheaper one's own point is where the next leg starts.
                at[known] = p;
                cost[known] = seconds;
                from[known] = parent;
                via[known] = leg;
                open.Enqueue(known, seconds + Left(p));
                return;
            }
            index[key] = at.Count;
            open.Enqueue(at.Count, seconds + Left(p));
            at.Add(p);
            cost.Add(seconds);
            from.Add(parent);
            via.Add(leg);
            done.Add(false);
        }

        Offer(start, 0, -1, null);
        var floors = new List<float>();
        var expanded = 0;
        var tries = new List<(Vector3 Heading, (JumpGait Gait, float Lead) Way)>();
        var proofs = Array.Empty<JumpProof>();
        var highest = 0;
        var directions = new Vector3[Headings];
        for (var i = 0; i < Headings; i++)
            directions[i] = new Vector3(MathF.Cos(i * MathF.Tau / Headings), 0, MathF.Sin(i * MathF.Tau / Headings));
        // Far enough for the furthest take-off that still rises onto a ledge: the run-up, the crouch, a late press and the climb to the top.
        var lookAhead = model.DistanceAfter(model.StartLag + model.StartRamp, model.RunSpeed)
            + model.RunSpeed * (model.Crouch + options.Frame + model.UpSpeed / model.Gravity) + settings.AgentRadius;

        while (open.TryDequeue(out var node, out _))
        {
            if (done[node]) continue;
            var seconds = cost[node];
            done[node] = true;
            var here = at[node];
            if (goal(here)) return new ClimbPlan(ClimbOutcome.Reached, Legs(at, from, via, node), seconds, expanded);
            if (here.Y > at[highest].Y) highest = node;
            if (++expanded > options.Budget) return new ClimbPlan(ClimbOutcome.OutOfBudget, [], 0, expanded, at[highest]);

            // Walks to the standing points around, on the same storey.
            var key = KeyOf(here);
            for (var dx = -1; dx <= 1; dx++)
                for (var dz = -1; dz <= 1; dz++)
                {
                    if (dx == 0 && dz == 0) continue;
                    var next = new Vector3((key.X + dx) * spacing, here.Y, (key.Z + dz) * spacing);
                    if (!bounds.Contains(next) || !Walkable(ground, settings, here, ref next, floors)) continue;
                    var walk = new ClimbLeg(ClimbMove.Walk, here, next, [here, next]);
                    Offer(next, seconds + Vector3.Distance(here, next) / model.RunSpeed, node, walk);
                }

            // Jumps where the floor ahead ends, rises or is walled off, proved at once and offered in a fixed order.
            tries.Clear();
            foreach (var heading in directions)
                if (Changes(ground, settings, here, heading, lookAhead))
                    foreach (var gait in Gaits) tries.Add((heading, gait));
            if (proofs.Length < tries.Count) proofs = new JumpProof[tries.Count * 2];
            var origin = here;
            if (options.Threads > 1 && tries.Count > 1)
                Parallel.For(0, tries.Count, new ParallelOptions { MaxDegreeOfParallelism = options.Threads },
                    i => proofs[i] = ClimbJump.Prove(ground, settings, model, origin, tries[i].Heading, tries[i].Way.Gait, options.Frame, tries[i].Way.Lead));
            else
                for (var i = 0; i < tries.Count; i++)
                    proofs[i] = ClimbJump.Prove(ground, settings, model, origin, tries[i].Heading, tries[i].Way.Gait, options.Frame, tries[i].Way.Lead);
            for (var i = 0; i < tries.Count; i++)
            {
                var proof = proofs[i];
                if (proof.Refusal != JumpRefusal.None || !bounds.Contains(proof.Landing)) continue;
                var (heading, (gait, lead)) = tries[i];
                var jump = new ClimbLeg(ClimbMove.Jump, here, proof.Landing, [here, proof.LiftOff, proof.Landing],
                    gait, heading, proof.Press, proof.LiftOff, proof.Slack, lead);
                Offer(proof.Landing, seconds + proof.Seconds, node, jump);
            }
        }
        return new ClimbPlan(ClimbOutcome.Unreachable, [], 0, expanded, at[highest]);
    }

    /// <summary>
    /// The start, or the nearest point within a yalm of it where the character can stand: a walk map's point may sit a little
    /// off the solid field's floor, or closer to a wall than the body allows.
    /// </summary>
    private static Vector3? Standing(IClimbGround ground, GroundSettings settings, Vector3 start)
    {
        for (var r = 0f; r <= 1.001f; r += 0.2f)
            for (var k = 0; k < (r == 0 ? 1 : 8); k++)
            {
                var at = start + new Vector3(r * MathF.Cos(k * MathF.PI / 4), 0, r * MathF.Sin(k * MathF.PI / 4));
                if (ground.Covers(at.X, at.Z) && ground.Floor(at, settings.AgentClimb, out at.Y) && ClimbJump.Room(ground, at)) return at;
            }
        return null;
    }

    /// <summary>A straight walk to a neighbouring standing point: floor all the way within a step, and room for the body.</summary>
    private static bool Walkable(IClimbGround ground, GroundSettings settings, Vector3 here, ref Vector3 next, List<float> floors)
    {
        var middle = Vector3.Lerp(here, next, 0.5f);
        if (!ground.Covers(next.X, next.Z) || !ground.Floor(middle, settings.AgentClimb, out middle.Y)
            || MathF.Abs(middle.Y - here.Y) > settings.AgentClimb) return false;
        var flat = new Vector3(next.X - here.X, 0, next.Z - here.Z);
        if (flat.LengthSquared() < 0.01f) return false;
        var heading = Vector3.Normalize(flat);
        // A point on a step's lip lies over both floors: the nearer height first, then the other, whichever the body fits on.
        ground.Floors(next.X, next.Z, floors);
        floors.Sort((a, b) => MathF.Abs(a - middle.Y).CompareTo(MathF.Abs(b - middle.Y)));
        foreach (var y in floors)
        {
            if (MathF.Abs(y - middle.Y) > settings.AgentClimb) break;
            var at = next with { Y = y };
            // The feet step up over a riser, so the body is checked at the higher of the two floors.
            if (!ClimbJump.Footed(ground, settings, at, heading) || !ClimbJump.Room(ground, middle with { Y = MathF.Max(here.Y, y) })) continue;
            next = at;
            return true;
        }
        return false;
    }

    /// <summary>Whether walking on along a heading meets the end of the floor, a rise or a wall within the distance.</summary>
    private static bool Changes(IClimbGround ground, GroundSettings settings, Vector3 here, Vector3 heading, float distance)
    {
        var at = here;
        for (var d = 0.4f; d <= distance; d += 0.4f)
        {
            var next = here + heading * d;
            next.Y = at.Y;
            if (!ground.Floor(next, settings.AgentClimb, out next.Y) || !ClimbJump.Room(ground, next)) return true;
            at = next;
        }
        return false;
    }

    /// <summary>The legs from the start to a node, with neighbouring walks joined into one.</summary>
    private static List<ClimbLeg> Legs(List<Vector3> at, List<int> from, List<ClimbLeg?> via, int node)
    {
        var chain = new List<ClimbLeg>();
        for (var n = node; from[n] >= 0; n = from[n]) chain.Add(via[n]!);
        chain.Reverse();
        var legs = new List<ClimbLeg>();
        foreach (var leg in chain)
        {
            if (leg.Move == ClimbMove.Walk && legs.Count > 0 && legs[^1].Move == ClimbMove.Walk)
            {
                var walk = legs[^1];
                legs[^1] = walk with { To = leg.To, Points = [.. walk.Points, leg.To] };
                continue;
            }
            legs.Add(leg);
        }
        return legs;
    }
}
