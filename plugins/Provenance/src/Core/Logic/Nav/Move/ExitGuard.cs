using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Links;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// Keeps a trip's ways out of the zone's exits (<see cref="ZoneExit"/>): one step inside takes the character into another zone. Not out of one
/// the trip goes to (its goal lies in it, or right by its middle: a walk across the border), nor out of one the character stands in until the
/// way has left it. An exit that is off, or leads nowhere else, is none.
/// </summary>
internal sealed class ExitGuard
{
    /// <summary>A mount is steered this near its line at worst on a straight stretch, so the boxes are taken this much larger on every side.</summary>
    private const float OffTheLine = 0.5f;
    /// <summary>
    /// A goal this near (across) an exit's middle is the exit: the lines' own table names their middles, which may hang over the ground, and a
    /// walk that reached one without being taken through goes on three yalms past it.
    /// </summary>
    private const float AtItsMiddle = 4f;
    /// <summary>A jump rises about this high over the higher of its two ends.</summary>
    private const float JumpRise = 1.5f;

    private readonly IReadOnlyList<(ZoneExit Exit, TriggerRange Space, bool Inside)> exits;
    private readonly List<ZoneExit> met = [];

    public ExitGuard(IEnumerable<ZoneExit> exits, TripRequest r)
        => this.exits = [.. exits.Where(e => e.Active && e.To != 0).Select(e => (Exit: e, Space: e.Space.Grown(OffTheLine)))
            .Where(e => !Wanted(e.Space, r.To) && !(r.FloorHint is { } hint && Wanted(e.Space, hint)))
            .Select(e => (e.Exit, e.Space, e.Space.Contains(r.From)))];

    private ExitGuard(IReadOnlyList<(ZoneExit, TriggerRange, bool)> exits) => this.exits = exits;

    /// <summary>The exits a way was left out for (<see cref="Refuses"/>).</summary>
    public IReadOnlyList<ZoneExit> Met => met;

    /// <summary>The same look-out for the listed exits only (<see cref="ZoneExit.Listed"/>).</summary>
    public ExitGuard ListedOnly() => new([.. exits.Where(e => e.Exit.Listed)]);

    /// <summary>Whether the way enters an exit, which is then remembered (<see cref="Met"/>).</summary>
    public bool Refuses(TripPlan plan)
    {
        if (Entered(plan.Legs) is not { } exit) return false;
        if (!met.Contains(exit)) met.Add(exit);
        return true;
    }

    /// <summary>The first exit the way enters, or null.</summary>
    public ZoneExit? Entered(IReadOnlyList<TripLeg> legs)
    {
        foreach (var (exit, space, inside) in exits)
        {
            var left = !inside;
            foreach (var (from, to) in legs.SelectMany(Moved))
            {
                left |= !space.Contains(from);
                if (left && space.Meets(from, to)) return exit;
                left |= !space.Contains(to);
            }
        }
        return null;
    }

    /// <summary>
    /// The straight pieces the character moves along on a leg. A link carries it (a lift, a ferry), so its line means nothing; a jump goes
    /// over the line between its ends, a drop out from the edge and then down; a flight that lands comes down to the ground.
    /// </summary>
    private static IEnumerable<(Vector3 From, Vector3 To)> Moved(TripLeg leg)
    {
        if (leg.Kind == LegKind.Link) yield break;
        var p = leg.Points;
        for (var i = 1; i < p.Count; i++)
        {
            var (a, b) = (p[i - 1], p[i]);
            yield return (a, b);
            if (leg.Kind != LegKind.Crossing && i - 1 != leg.Drop) continue;
            var over = leg.Crossing is { Kind: LinkKind.Jump }
                ? ((a + b) / 2) with { Y = MathF.Max(a.Y, b.Y) + JumpRise }
                : b with { Y = MathF.Max(a.Y, b.Y) };
            yield return (a, over);
            yield return (over, b);
        }
        if (leg is { Kind: LegKind.Fly, Land: true } && p.Count > 0) yield return (p[^1], p[^1] - TripPlanner.Hover * Vector3.UnitY);
    }

    private static bool Wanted(TriggerRange space, Vector3 goal)
        => space.Contains(goal) || Vector2.Distance(new(space.Middle.X, space.Middle.Z), new(goal.X, goal.Z)) <= AtItsMiddle;
}
