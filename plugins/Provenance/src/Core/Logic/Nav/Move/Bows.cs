using System;
using System.Collections.Generic;
using System.Numerics;
using Provenance.Core.Logic.Nav.Ground;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// Long straight stretches slightly bowed, the last step of the humanising pass (variation, so not in exact mode). A stretch of
/// <see cref="Shortest"/> yalms or more gets one gentle one-sided bow: it leaves and rejoins the stretch along its own line
/// (an offset of amplitude times sin^2 of the way along, so its slope is zero at both ends and it joins the corner arcs either
/// side without a kink), drawn <see cref="LeastShare"/> to <see cref="MostShare"/> of the stretch's length, at most
/// <see cref="GroundCap"/> yalms on the ground and <see cref="AirCap"/> in the air, and never more than <see cref="RoomShare"/>
/// of the room on its side beyond the clearance. The side is the freer one where the trip's first bow is made and stays for the
/// rest of the trip (a re-plan is handed it: <see cref="TripVariation.BowSide"/>), so bows never alternate into a weave; a
/// stretch with no room on that side stays straight. The whole curve is
/// checked against the map (on the ground every point is put on the ground under it, keeps the clearance and the line can be
/// walked; in the air the room beside it is free and the line is clear); a bow that doesn't fit is halved up to
/// <see cref="Halvings"/> times, then the stretch stays straight (for the trip's first bow, both sides are tried so before
/// giving up, and the side is set only by a bow actually made).
/// </summary>
/// <remarks>
/// Draws from the trip's <see cref="TripStream.Bows"/> stream: the side to take where both are as free (once, first), then one
/// share per stretch long enough and free to bow, bowed or not, drawn at the stretch's end (<see cref="TripVariation.At"/>), so
/// a re-plan from further along gives the stretches still ahead the bows they had. On the planning thread. A ground stretch costs one
/// room question (two rays every <see cref="SideRoom.ProbeStep"/> yalms) and one whole-curve question per try
/// (<see cref="ITripMaps.GroundCurve"/>: one look at the map); a flight stretch per try three short clear-line checks and one
/// whole-line check.
/// </remarks>
internal sealed class Bows
{
    /// <summary>Only a straight stretch at least this long is bowed (the owner's "longer stretches").</summary>
    public const float Shortest = 30f;

    /// <summary>A bow's amplitude is drawn between these shares of its stretch's length (the owner's 2 to 4 %).</summary>
    public const float LeastShare = 0.02f, MostShare = 0.04f;

    /// <summary>A bow is at most this many yalms out on the ground (on foot or riding) and in the air (the owner's 3 and 8).</summary>
    public const float GroundCap = 3f, AirCap = 8f;

    /// <summary>A bow uses at most this share of the room on its side beyond the clearance.</summary>
    public const float RoomShare = 0.7f;

    /// <summary>A bow that doesn't fit is halved at most this many times.</summary>
    public const int Halvings = 3;

    /// <summary>A bow smaller than this isn't worth its points: the stretch stays straight.</summary>
    public const float Smallest = 0.25f;

    /// <summary>
    /// On the ground a bow keeps this far off the map's edge: the least a moved corner keeps (<see cref="WallOffsets.LeastOffEdge"/>,
    /// 0.8 off the real wall). In the air the flight map keeps it off anything solid: half a yalm to the side at the least.
    /// </summary>
    public static float GroundClearance(ITripMaps maps) => WallOffsets.LeastOffEdge(maps);

    /// <summary>
    /// A bow is made of chords at most this long (on the ground, in the air), and between <see cref="FewestChords"/> and
    /// <see cref="MostChords"/> of them: each turns under 6 degrees at the largest share, gentle for the follower on foot and
    /// under the 12 degrees a flight corner may turn without the mount slowing; long enough apart in the air (a 30-yalm stretch
    /// gives chords of 3.75 yalms) not to make the mount stop over one.
    /// </summary>
    private const float GroundChord = 6f, AirChord = 15f;
    private const int FewestChords = 8, MostChords = 24;

    /// <summary>
    /// On the ground the chords stay <see cref="GroundChord"/> long up to this many (a stretch of 1,500 yalms; a walk's straight
    /// stretch is far shorter), so the clearance checked where they meet holds along the whole bow.
    /// </summary>
    private const int MostGroundChords = 250;

    /// <summary>A flight stretch climbing or diving more steeply than this (the share of its length upwards) isn't bowed.</summary>
    private const float Steep = 0.5f;

    private readonly ITripMaps maps;
    private readonly TripVariation variation;
    /// <summary>The side to take where both are as free: drawn once, first.</summary>
    private readonly int tie;
    /// <summary>The trip's side, left of the way (+1) or right (-1); 0 before the first bow.</summary>
    private int side;

    /// <param name="variation">The trip's seed, and the side its bows are on when an earlier plan of it made one.</param>
    public Bows(ITripMaps maps, TripVariation variation)
    {
        this.maps = maps;
        this.variation = variation;
        tie = variation.Stream(TripStream.Bows).Next(2) == 0 ? 1 : -1;
        side = variation.BowSide is > 0 ? 1 : variation.BowSide is < 0 ? -1 : 0;
    }

    /// <summary>The side the trip's bows are on (+1 left of the way, -1 right), 0 while none was made.</summary>
    public int Side => side;

    /// <summary>
    /// A leg's points with its long straight stretches bowed where they fit; a stretch touching a <paramref name="pinned"/>
    /// point stays straight, and so do the first and the last stretch unless <paramref name="firstFree"/> and
    /// <paramref name="lastFree"/> say they may bow. The pinned points come back at their new indices. The same list when
    /// nothing was bowed.
    /// </summary>
    public (IReadOnlyList<Vector3> Points, IReadOnlySet<int> Pinned) Bend(IReadOnlyList<Vector3> points, IReadOnlySet<int> pinned, bool flying,
        bool firstFree, bool lastFree)
    {
        List<Vector3>? bowed = null;
        HashSet<int>? moved = null;
        for (var j = 0; j < points.Count - 1; j++)
        {
            var (a, b) = (points[j], points[j + 1]);
            var length = Vector3.Distance(a, b);
            var free = length >= Shortest && !pinned.Contains(j) && !pinned.Contains(j + 1)
                && (j > 0 || firstFree) && (j + 1 < points.Count - 1 || lastFree)
                && !(flying && MathF.Abs(b.Y - a.Y) > Steep * length);
            List<Vector3>? curve = null;
            if (free)
            {
                // Drawn for every stretch that may bow, bowed or not, at its end (where it ends is the same in every plan).
                var share = variation.At(TripStream.Bows, b).Between(LeastShare, MostShare);
                curve = flying ? InTheAir(a, b, share * length) : OnTheGround(a, b, share * length);
            }
            if (curve == null)
            {
                if (bowed != null)
                {
                    if (pinned.Contains(j + 1)) moved!.Add(bowed.Count);
                    bowed.Add(b);
                }
                continue;
            }
            if (bowed == null)
            {
                bowed = new List<Vector3>(points.Count + curve.Count);
                moved = new HashSet<int>();
                for (var k = 0; k <= j; k++)
                {
                    if (pinned.Contains(k)) moved.Add(k);
                    bowed.Add(points[k]);
                }
            }
            // The curve's first point is the stretch's start, already there.
            for (var k = 1; k < curve.Count; k++) bowed.Add(curve[k]);
            if (pinned.Contains(j + 1)) moved!.Add(bowed.Count - 1);
        }
        return bowed == null ? (points, pinned) : (bowed, moved!);
    }

    /// <summary>A bow on the ground from <paramref name="a"/> to <paramref name="b"/> of at most <paramref name="wanted"/>, or null.</summary>
    private List<Vector3>? OnTheGround(Vector3 a, Vector3 b, float wanted)
    {
        var clearance = GroundClearance(maps);
        if (maps.FreeWidth(a, b, GroundCap / RoomShare + clearance) is not { } room) return null;
        var left = SideRoom.LeftOf(b - a);
        if (side != 0) return OnTheGround(a, b, left * side, Amplitude(wanted, side > 0 ? room.Left : room.Right, clearance), clearance);
        // The first bow: the freer side first, the drawn one where both are as free, then the other; the trip's side is the one a
        // curve was made on (none yet where neither has one).
        var first = room.Left > room.Right + 0.1f ? 1 : room.Right > room.Left + 0.1f ? -1 : tie;
        foreach (var tried in new[] { first, -first })
        {
            if (OnTheGround(a, b, left * tried, Amplitude(wanted, tried > 0 ? room.Left : room.Right, clearance), clearance) is not { } curve) continue;
            side = tried;
            return curve;
        }
        return null;
    }

    /// <summary>The amplitude a ground bow may have: the wanted one, the cap, and the share of the room beyond the clearance.</summary>
    private static float Amplitude(float wanted, float beside, float clearance) => MathF.Min(MathF.Min(wanted, GroundCap), RoomShare * (beside - clearance));

    /// <summary>A bow on the ground out along <paramref name="normal"/> of at most <paramref name="amplitude"/>, halved till it fits; or null.</summary>
    private List<Vector3>? OnTheGround(Vector3 a, Vector3 b, Vector3 normal, float amplitude, float clearance)
    {
        for (var k = 0; k <= Halvings && amplitude >= Smallest; k++, amplitude /= 2)
        {
            // One question for the whole curve: its points put on the ground under them, held off the edge, and walked.
            if (maps.GroundCurve(Curve(a, b, normal, amplitude, flying: false), clearance) is { } placed) return [.. placed];
        }
        return null;
    }

    /// <summary>A bow in the air from <paramref name="a"/> to <paramref name="b"/> of at most <paramref name="wanted"/>, or null.</summary>
    private List<Vector3>? InTheAir(Vector3 a, Vector3 b, float wanted)
    {
        var left = SideRoom.LeftOf(b - a);
        if (left == Vector3.Zero) return null;
        if (side != 0) return InTheAir(a, b, left * side, MathF.Min(wanted, AirCap));
        // The first bow: each side tried, halving as needed, the freer one (the one whose full bow fits) first, the drawn one
        // where both or neither do; the trip's side is the one a curve was made on (none yet where neither has one).
        var full = MathF.Min(wanted, AirCap);
        var leftFree = Room(a, b, left, full);
        var rightFree = Room(a, b, -left, full);
        var first = leftFree == rightFree ? tie : leftFree ? 1 : -1;
        foreach (var tried in new[] { first, -first })
        {
            if (InTheAir(a, b, left * tried, full) is not { } curve) continue;
            side = tried;
            return curve;
        }
        return null;
    }

    /// <summary>A bow in the air out along <paramref name="normal"/> of at most <paramref name="amplitude"/>, halved till it fits; or null.</summary>
    private List<Vector3>? InTheAir(Vector3 a, Vector3 b, Vector3 normal, float amplitude)
    {
        for (var k = 0; k <= Halvings && amplitude >= Smallest; k++, amplitude /= 2)
        {
            if (!Room(a, b, normal, amplitude)) continue;
            var curve = Curve(a, b, normal, amplitude, flying: true);
            if (maps.AirPathClear(curve)) return curve;
        }
        return null;
    }

    /// <summary>
    /// Whether the air beside a stretch is free out to where a bow of <paramref name="amplitude"/> would use only
    /// <see cref="RoomShare"/> of it: sideways from a quarter, the middle and three quarters of the way.
    /// </summary>
    private bool Room(Vector3 a, Vector3 b, Vector3 normal, float amplitude)
    {
        foreach (var s in new[] { 0.25f, 0.5f, 0.75f })
        {
            var on = Vector3.Lerp(a, b, s);
            if (!maps.AirTurnClear(on, on + normal * (Offset(s) * amplitude / RoomShare))) return false;
        }
        return true;
    }

    /// <summary>How far out a bow is at <paramref name="s"/> of the way along, as a share of its amplitude: sin^2, zero slope at both ends.</summary>
    internal static float Offset(float s)
    {
        var sine = MathF.Sin(MathF.PI * s);
        return sine * sine;
    }

    /// <summary>
    /// The bow's points from <paramref name="a"/> to <paramref name="b"/> (both included), out along <paramref name="normal"/>,
    /// at the straight line's height (on the ground the map then puts them on the ground under them). On the ground the chords
    /// stay at most <see cref="GroundChord"/> long however long the stretch (the clearance is held where chords meet and at
    /// their middles); in the air at most <see cref="AirChord"/>, up to <see cref="MostChords"/>.
    /// </summary>
    private static List<Vector3> Curve(Vector3 a, Vector3 b, Vector3 normal, float amplitude, bool flying)
    {
        var fit = (int)MathF.Ceiling(Vector3.Distance(a, b) / (flying ? AirChord : GroundChord));
        var chords = Math.Clamp(fit, FewestChords, flying ? MostChords : MostGroundChords);
        var curve = new List<Vector3>(chords + 1) { a };
        for (var i = 1; i < chords; i++)
        {
            var s = (float)i / chords;
            curve.Add(Vector3.Lerp(a, b, s) + normal * (amplitude * Offset(s)));
        }
        curve.Add(b);
        return curve;
    }
}
