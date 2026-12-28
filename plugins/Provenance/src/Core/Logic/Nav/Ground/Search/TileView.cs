using System;

namespace Provenance.Core.Logic.Nav.Ground.Search;

/// <summary>
/// A stretch of a polygon's outline between two points of its tile's view, walked with the polygon on the left: a way into the polygon
/// <see cref="To"/>, or a wall (0). An edge on a tile's border falls into several, one for each neighbour and one for each gap between them.
/// </summary>
internal readonly record struct Piece(int A, int B, long To);

/// <summary>Whether a way may turn at a point of a view.</summary>
internal enum Turning : byte
{
    /// <summary>No obstacle there to turn round: open ground all about, or the ground's own outward corner.</summary>
    Never,
    /// <summary>The corner of an obstacle.</summary>
    Corner,
    /// <summary>On the tile's border: the neighbours' polygons round the point decide (<see cref="TileViews.Settle"/>).</summary>
    Border,
}

/// <summary>What a polygon is, for the search.</summary>
[Flags]
internal enum Kind : byte
{
    None = 0,
    /// <summary>The top of water.</summary>
    Water = 1,
    /// <summary>One way in and out and no link to take: only a goal on it is worth going in for.</summary>
    DeadEnd = 2,
    /// <summary>An edge of it faces a tile the map doesn't have yet.</summary>
    Open = 4,
    /// <summary>
    /// It has a corner of a small triangle that Recast left the wrong way round, folded over the polygon beside it (or is that triangle): there one point can stand for
    /// several pieces of ground, so what is said of ways over it isn't sure.
    /// </summary>
    Folded = 8,
}

/// <summary>A link one can take from a polygon: its Detour polygon, the end it is entered at (0 or 1) and the polygon it lands on. <c>To</c> is not yet put on an edge of that one (<see cref="TileView.Onto(int, Flat)"/>).</summary>
internal readonly record struct Exit(long Link, int Entered, long Landing, Flat From, Flat To);

/// <summary>
/// One tile of the ground map as the any-angle search reads it: every polygon a ring of <see cref="Piece"/>s with the polygon on the left,
/// over points in double precision. Read from the Detour tile and its links to the neighbours; it says nothing of who made the tile.
/// Immutable but for the two caches named below, whose values are the same whoever fills them, so that many searches share one.
/// </summary>
/// <remarks>
/// A point stands for one corner of the ground, not for a place: where two pieces of ground touch in a single point, or two floors lie over
/// each other, each has a point of its own (but for a <see cref="Kind.Folded"/> polygon's). A corner is then named by its tile and the point's number, never by where it lies.
/// </remarks>
internal sealed class TileView
{
    /// <summary>Where the points lie.</summary>
    public required Flat[] Points { get; init; }
    public required Turning[] Turnings { get; init; }
    /// <summary>For a point on the border: the piece (as polygon * 256 + place in its ring) that comes in at it from a neighbour or along a wall; else -1.</summary>
    public required int[] Arriving { get; init; }
    public required Piece[] Pieces { get; init; }
    /// <summary>Where each polygon's ring starts in <see cref="Pieces"/>; one more at the end.</summary>
    public required int[] Rings { get; init; }
    public required Kind[] Kinds { get; init; }
    /// <summary>The links that can be taken, by the polygon they are taken from; empty for a tile without any.</summary>
    public required Exit[] Exits { get; init; }
    /// <summary>Where each polygon's links start in <see cref="Exits"/>; one more at the end. Empty for a tile without any.</summary>
    public required int[] ExitStarts { get; init; }
    /// <summary>How many links the tile itself carries (their landings are named by their number).</summary>
    public required int Links { get; init; }

    /// <summary>
    /// What <see cref="TileViews.Settle"/> found for each point on the border: 0 not looked at yet, below 0 no corner, else the corner's one name
    /// (its tile's place in Detour's list times 2^32, plus its point there, plus 1). Empty for a tile with none.
    /// </summary>
    public required long[] Settled { get; init; }

    /// <summary>The last search that used it: the views used longest ago go first.</summary>
    public long LastUsed;

    public int Polygons => Kinds.Length;

    public ReadOnlySpan<Piece> Ring(int polygon) => Pieces.AsSpan(Rings[polygon], Rings[polygon + 1] - Rings[polygon]);

    public ReadOnlySpan<Exit> ExitsOf(int polygon)
        => ExitStarts.Length == 0 ? default : Exits.AsSpan(ExitStarts[polygon], ExitStarts[polygon + 1] - ExitStarts[polygon]);

    /// <summary>
    /// A point given in single precision lies a hair off the very edge or corner it stands on, on the wrong side of it as often as not, and
    /// from there the wall's next corner can't be seen: put on that edge or corner, where it is as near as that.
    /// </summary>
    public Flat Onto(int polygon, Flat p) => Onto(Ring(polygon), Points, p);

    internal static Flat Onto(ReadOnlySpan<Piece> ring, ReadOnlySpan<Flat> points, Flat p)
    {
        const double hair = 1e-3;
        foreach (var piece in ring)
            if (Flat.Distance(points[piece.A], p) < hair) return points[piece.A];
        foreach (var piece in ring)
        {
            var (a, along) = (points[piece.A], points[piece.B] - points[piece.A]);
            var t = Flat.Dot(p - a, along) / Flat.Dot(along, along);
            if (t is > 0 and < 1 && Flat.Distance(a + along * t, p) < hair) return a + along * t;
        }
        return p;
    }

    /// <summary>Its size in memory, near enough.</summary>
    public int Bytes => 200 + Points.Length * 16 + Turnings.Length + Arriving.Length * 4 + Pieces.Length * 16 + Rings.Length * 4 + Kinds.Length
        + Exits.Length * 56 + ExitStarts.Length * 4 + Settled.Length * 8;
}
