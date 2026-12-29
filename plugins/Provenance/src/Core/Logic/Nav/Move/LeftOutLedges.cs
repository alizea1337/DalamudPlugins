using System;
using System.Collections.Generic;
using System.Numerics;
using Provenance.Core.Logic.Nav.Ground;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>How the character goes at a ledge. A miss one way says nothing about another: a mount flies further than a runner, Jog and Sprint too.</summary>
public readonly record struct LedgeTerms(bool Mounted, bool Jog, bool Sprint)
{
    internal static LedgeTerms Of(TripSense s) => new(s.Mounted, s.Jogging, s.Sprinting);

    /// <summary>Jog and Sprint do nothing for a mount.</summary>
    internal bool Same(LedgeTerms other) => Mounted == other.Mounted && (Mounted || Jog == other.Jog && Sprint == other.Sprint);

    public override string ToString() => Mounted ? "mounted" : $"on foot{(Sprint ? " with Sprint" : Jog ? " with Jog" : "")}";
}

/// <summary>
/// The take-offs left out for the rest of a trip. One seen to be missed is left out as long as the character would go at it the same way
/// again. One that failed unseen (the game refused the jump, a window was open, the mount stayed) says nothing about the ledge: it gets
/// one fresh try, and is left out only when that comes to nothing too.
/// </summary>
public sealed class LeftOutLedges
{
    /// <summary>A walk-off has no number of its own: it is the same one this near (across), wherever the new way happens to leave the edge.</summary>
    private const float SameEdge = 1.5f;

    /// <param name="Link">The jump's or drop's number; null: a walk-off.</param>
    /// <param name="Terms">Left out this way of going only; null: any.</param>
    private readonly record struct Entry(uint? Link, Vector3 At, LedgeTerms? Terms)
    {
        public bool Is(uint? link, Vector3 at) => Link == link && (link != null
            || Vector2.Distance(new(At.X, At.Z), new(at.X, at.Z)) <= SameEdge && MathF.Abs(At.Y - at.Y) <= SameEdge);
    }

    private readonly List<Entry> leftOut = [], tried = [];

    internal bool Any => leftOut.Count > 0;

    /// <summary>Seen to be missed.</summary>
    internal void Missed(uint? link, Vector3 at, LedgeTerms terms) => leftOut.Add(new(link, at, terms));

    /// <summary>It came to nothing, and nobody saw a miss. True when that was its second time: left out from now on.</summary>
    internal bool FailedUnseen(uint? link, Vector3 at)
    {
        if (!tried.Exists(e => e.Is(link, at)))
        {
            tried.Add(new(link, at, null));
            return false;
        }
        leftOut.Add(new(link, at, null));
        return true;
    }

    /// <summary>Whether this take-off is left out the way the character goes now.</summary>
    /// <param name="link">The jump's or drop's number; null: a walk-off over the edge at <paramref name="at"/>.</param>
    public bool Has(uint? link, Vector3 at, LedgeTerms now)
    {
        // A rider gets off the mount for a ledge that isn't checked for mounts.
        if (link is { } id && !GroundLink.IsMountedSafe(id)) now = now with { Mounted = false };
        return leftOut.Exists(e => e.Is(link, at) && (e.Terms is not { } terms || terms.Same(now)));
    }

    /// <summary>
    /// Whether a way worked out now may not walk off over the edge at <paramref name="at"/>. Nothing looks again at the edge itself, so with
    /// Sprint on, which may have run out by then, a miss without it counts too.
    /// </summary>
    public bool ShutsWalkOff(Vector3 at, LedgeTerms now) => Has(null, at, now) || now.Sprint && Has(null, at, now with { Sprint = false });

    /// <summary>The jumps and drops a way worked out now may not take; null: none.</summary>
    public IReadOnlySet<uint>? Links(LedgeTerms now)
    {
        HashSet<uint>? links = null;
        foreach (var e in leftOut)
            if (e.Link is { } link && Has(link, e.At, now)) (links ??= []).Add(link);
        return links;
    }
}
