using System.Collections.Generic;
using System.Numerics;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// The kinds of variation a trip draws, each from a stream of its own (<see cref="TripVariation.Stream"/>). The numbers
/// are the streams' salts: a logged seed replays only while they stay the same, so never change or reuse one; a new
/// kind takes a new number.
/// </summary>
public enum TripStream : uint
{
    /// <summary>Which of the nearly-as-good routes is taken.</summary>
    Draw = 1,
    /// <summary>How far each ground corner keeps off the wall.</summary>
    WallOffsets = 2,
    /// <summary>The gentle bows in long straight stretches.</summary>
    Bows = 3,
    /// <summary>How high above the lowest line a long flight cruises.</summary>
    CruiseHeight = 4,
    /// <summary>Which of the working landing spots is taken.</summary>
    Landing = 5,
    /// <summary>Where inside the allowed range the character stops.</summary>
    EndSpot = 6,
    /// <summary>The few yalms ridden before a take-off.</summary>
    GroundRun = 7,
    /// <summary>How deep each ridden sharp corner is cut (<see cref="RiddenTurn"/>).</summary>
    RiddenCut = 8,
}

/// <summary>
/// How a trip may vary: its seed, made once when the trip is asked for and kept for every plan of it (a re-plan after a
/// map change, a new goal or getting stuck draws the same), and exact mode (<c>/prov nav exact on</c>: no variation, for
/// chasing a bug). Planning stays deterministic for a given seed and map, so a logged seed replays in the lab tool.
/// </summary>
public readonly record struct TripVariation(int Seed, bool Exact = false)
{
    /// <summary>No variation (seed 0, exact): what a plan asked for without a trip's own variation gets.</summary>
    public static TripVariation ExactMode => new(0, Exact: true);

    /// <summary>
    /// The kind of way the trip chose with its first plan (null before): a re-plan takes that kind again while it still
    /// exists and is nearly as good as the best, so the trip doesn't switch sides on the way.
    /// </summary>
    public RouteKind? Keep { get; init; }

    /// <summary>
    /// The point the trip's second way passes through (its via point or waypoint; null: the trip took no second way): a re-plan that keeps
    /// the second way (<see cref="Keep"/>) goes through it again while it still lies ahead, or takes the plain way where that is now the
    /// same way (the point passed, or the plain way from here runs past it), so the character carries on round the same side.
    /// </summary>
    public Vector3? Through { get; init; }

    /// <summary>
    /// A re-plan after getting stuck: the best way by score (the stuck spot's cost in it), no kept kind and no draw, since
    /// being stuck is evidence against the way taken. The seed stays.
    /// </summary>
    public bool TakeBest { get; init; }

    /// <summary>A shortcut was blocked. Leave shortcuts out of later plans and prompt retries to this goal.</summary>
    internal bool SkipShortcuts { get; init; }

    /// <summary>
    /// The side the trip's bows are on, from its first plan that made one (+1 left of the way, -1 right; null before): every
    /// re-plan bows to that side too, so the line doesn't switch sides on the way (<see cref="Bows"/>).
    /// </summary>
    public int? BowSide { get; init; }

    /// <summary>
    /// How much higher the trip's long flights cruise, from its first plan with one (null before): every re-plan raises by the
    /// same, so the mount doesn't change height on the way for no reason (<see cref="CruiseHeight"/>).
    /// </summary>
    public float? Raise { get; init; }

    /// <summary>
    /// How far the mount already cruises above the lowest line where a re-plan in the air starts (null: not in the air on a raised
    /// flight): the new flight starts at the mount, so its line is that much too high at first, and its raise starts from there
    /// instead of climbing another raise on top (<see cref="CruiseHeight"/>).
    /// </summary>
    public float? RaisedBy { get; init; }

    /// <summary>
    /// The varied spot the trip's way ends at, from the last plan that took one (null: none): a re-plan walks to it again while it
    /// still lies inside the range of the goal it is asked for, so the character doesn't change its mind about where to stand
    /// (<see cref="Move.EndSpot"/>).
    /// </summary>
    public Vector3? EndSpot { get; init; }

    /// <summary>
    /// The varied spot the trip got stuck on the way to (null: none): no later plan of the trip ends near it
    /// (<see cref="Move.EndSpot.AwayFromBlocked"/>), since its draws, keyed on the goal, would give it again.
    /// </summary>
    public Vector3? BlockedEnd { get; init; }

    /// <summary>
    /// The landing the trip's flight came down on, from the last plan that drew one (null: none): a re-plan lands there again
    /// while it is still one of the spots that work, so the mount doesn't change its mind on the way in (<see cref="LandingChoice"/>).
    /// </summary>
    public Vector3? Landing { get; init; }

    /// <summary>
    /// The drawn landing the trip had when it got stuck (null: none): no later plan of the trip draws a landing near it
    /// (<see cref="LandingChoice.AwayFromBlocked"/>), since its draws, keyed on the goal, would give it again.
    /// </summary>
    public Vector3? BlockedLanding { get; init; }

    /// <summary>
    /// The landing the game wouldn't set the mount down on (null: none): Dismount was pressed over it and the mount stayed up. No later
    /// plan of the trip comes down near it (<see cref="LandingChoice.AwayFromRefused"/>), however it chooses its landing.
    /// </summary>
    public Vector3? RefusedLanding { get; init; }

    /// <summary>
    /// A landing the game refused an earlier trip to the same place (null: none), handed on by the driver: kept away from as
    /// <see cref="RefusedLanding"/> is, but the trip still has its own re-plan after a refusal of its own.
    /// </summary>
    public Vector3? RefusedBefore { get; init; }

    /// <summary>
    /// The landings near the goal the game refused on earlier days, from the persisted store (<see cref="RefusedLandings"/>), and the last
    /// trip's second one (null: none):
    /// no plan comes down near any (<see cref="LandingChoice.AwayFromRefused"/>), as with <see cref="RefusedBefore"/>.
    /// </summary>
    public IReadOnlyList<Vector3>? RefusedKnown { get; init; }

    /// <summary>The draws for one kind of variation: they depend on the seed and the kind only.</summary>
    public TripRandom Stream(TripStream kind) => new(Seed, kind);

    /// <summary>
    /// The draws for one kind of variation at one place: they depend on the seed, the kind and the place (to the whole yalm),
    /// not on what was drawn before, so a re-plan from further along the same way draws the same for every place still ahead.
    /// </summary>
    public TripRandom At(TripStream kind, Vector3 place) => new(Seed, kind, TripRandom.Place(place));
}

/// <summary>
/// One stream of draws. Its own small generator (SplitMix64), not <see cref="System.Random"/>, so the same seed draws the
/// same on every PC and every .NET version; each stream starts from the seed and its kind alone, so drawing more from one
/// never shifts another.
/// </summary>
public sealed class TripRandom
{
    private ulong state;

    public TripRandom(int seed, TripStream kind)
    {
        state = ((ulong)(uint)seed << 32) | (uint)kind;
        // Mixed once so that neighbouring seeds and kinds don't start from neighbouring states.
        state = NextBits();
    }

    /// <summary>A stream for one place (<see cref="Place"/>): the seed's and kind's stream, mixed once more with the place.</summary>
    public TripRandom(int seed, TripStream kind, ulong place) : this(seed, kind)
    {
        state ^= place;
        state = NextBits();
    }

    /// <summary>A place to the whole yalm (the cell it lies in), as 64 bits: neighbouring cells give unrelated streams.</summary>
    public static ulong Place(Vector3 p)
    {
        static ulong Cell(float v) => (ulong)(uint)(int)System.Math.Clamp(System.MathF.Floor(v), -1e9f, 1e9f);
        return (Cell(p.X) * 0x9E3779B1UL) ^ (Cell(p.Y) * 0x85EBCA77UL << 21) ^ (Cell(p.Z) * 0xC2B2AE3DUL << 42);
    }

    /// <summary>64 random bits.</summary>
    public ulong NextBits()
    {
        var z = state += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    /// <summary>A number from 0 up to (not including) 1.</summary>
    public double NextDouble() => (NextBits() >> 11) * (1.0 / (1UL << 53));

    /// <summary>A number from <paramref name="low"/> to <paramref name="high"/>.</summary>
    public float Between(float low, float high) => System.Math.Clamp(low + (high - low) * (float)NextDouble(), System.Math.Min(low, high), System.Math.Max(low, high));

    /// <summary>A whole number from 0 up to (not including) <paramref name="count"/>; 0 when there is at most one.</summary>
    public int Next(int count) => count <= 1 ? 0 : (int)(((NextBits() >> 32) * (ulong)count) >> 32);
}
