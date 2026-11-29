using System;

namespace Provenance.Core.Logic.Nav;

/// <summary>What a triangle means for getting about, worked out from the game's 64-bit material.</summary>
[Flags]
public enum Surface : ushort
{
    /// <summary>Plain solid: walk on it, land on it, fly round it.</summary>
    None = 0,
    /// <summary>A flying mount passes through it (it only stops walkers, or it is water one dives through).</summary>
    FlyThrough = 1 << 0,
    /// <summary>A flying mount can't set down on it.</summary>
    NoLanding = 1 << 1,
    /// <summary>Never walked on, whatever its slope (a hole in an arena floor, a zone's outer wall).</summary>
    NoWalking = 1 << 2,
    /// <summary>The top of water one can dive into.</summary>
    DiveWater = 1 << 3,
    /// <summary>The top of water one can't dive into: it holds whoever is on it.</summary>
    SolidWater = 1 << 4,
    /// <summary>The invisible wall round the zone.</summary>
    ZoneWall = 1 << 5,
    /// <summary>
    /// An invisible collider the game switches on and off as it runs: the files alone don't say whether it is
    /// there. Only ever set for invisible colliders (see <see cref="Surfaces.Of(ulong, ColliderOrigin)"/>).
    /// </summary>
    Conditional = 1 << 6,
    /// <summary>A line can be cast into it.</summary>
    Fishable = 1 << 7,
}

/// <summary>
/// The one place that reads the game's material bits. The game itself only documents how materials are compared
/// (a mask and a value per question it asks); what each bit stands for is nowhere in its data, so every meaning here
/// comes from looking at where the bit turns up. Each is marked:
/// <list type="bullet">
/// <item><b>seen</b>: the test bench finds the bit where the meaning says it should be (the counts of
/// <c>navlab scene</c>, the pictures of <c>navlab render</c>), which fits the meaning but doesn't prove it;</item>
/// <item><b>trust</b>: what other tools have worked out in play, not checked by us in any way.</item>
/// </list>
/// None is proven until it has been tried in the running game.
/// </summary>
public static class Surfaces
{
    /// <summary>
    /// Stops walkers, not flyers: the unseen walls along the edges of walkable ground. <b>seen</b>: a strip along a
    /// cliff path in the Dravanian Forelands; 0.7% of all triangles.
    /// </summary>
    public const ulong WalkersOnly = 0x10_0000;
    /// <summary>No landing here. <b>trust</b>. A quarter of all triangles carry it: cliffs, rocks, tree tops.</summary>
    public const ulong LandingBarred = 0x20_0000;
    /// <summary>On the unseen roof of zones one can dive in; flying passes it. <b>trust</b></summary>
    public const ulong DiveRoof = 0x80_0000;
    /// <summary>Flying up into it changes between diving and flying or swimming. <b>trust</b></summary>
    public const ulong DiveExit = 0x100_0000;
    /// <summary>Holes in arena floors: never walked on. <b>trust</b></summary>
    public const ulong Hole = 0x200_0000;

    /// <summary>
    /// On an invisible collider: the game switches it on and off (<b>trust</b>). On water: one can dive through
    /// (<b>trust</b>). On ordinary meshes the bit is common too (3% of all triangles, among them whole stretches
    /// of ground, rocks and trees) and can't mean either: what it is for there is not known.
    /// </summary>
    public const ulong Switched = 0x400;
    /// <summary>All of these bits together mark the top of water. <b>seen</b>: the rivers and lakes of the Forelands, as flat sheets.</summary>
    public const ulong Water = 0xB800;
    /// <summary>A line can be cast here; part of <see cref="Water"/>, and also found without the rest. <b>trust</b></summary>
    public const ulong Fishing = 0x8000;

    /// <summary>
    /// Characters are stopped by it. Our own reading, not proven: the game's editor names three kinds of collision
    /// (camera, character, line of sight), three bits (0x1000, 0x2000, 0x4000) vary the way such a choice would,
    /// and this is the one that 99.7% of all triangles carry; the rest is far scenery nobody can reach, with the
    /// other two bits. 14% of all triangles carry this bit alone (small things: crates, lamps, parts of machines).
    /// Nothing here acts on it yet: see <see cref="StopsCharacters"/>.
    /// </summary>
    public const ulong Characters = 0x2000;

    /// <summary>The lowest five bits name a kind of surface.</summary>
    public const ulong KindMask = 0x1F;
    /// <summary>The kind that is the wall round a zone. <b>seen</b>: a tall frame round the Forelands' map and sheets over its mountains.</summary>
    public const ulong KindZoneWall = 0x11;

    /// <summary>
    /// What the material means for movement, whatever carries it. <see cref="Surface.Conditional"/> is never set
    /// here: its bit means it only on invisible colliders, so ask <see cref="Of(ulong, ColliderOrigin)"/> for those.
    /// </summary>
    public static Surface Of(ulong material)
    {
        var surface = Surface.None;
        if ((material & (WalkersOnly | DiveRoof | DiveExit)) != 0) surface |= Surface.FlyThrough;
        if ((material & LandingBarred) != 0) surface |= Surface.NoLanding;
        if ((material & Hole) != 0) surface |= Surface.NoWalking;
        if ((material & Fishing) != 0) surface |= Surface.Fishable;
        if ((material & Water) == Water)
            surface |= (material & Switched) != 0 ? Surface.DiveWater | Surface.FlyThrough : Surface.SolidWater;
        if ((material & KindMask) == KindZoneWall) surface |= Surface.ZoneWall | Surface.NoLanding | Surface.NoWalking;
        return surface;
    }

    /// <summary>
    /// Whether a walking or flying character is stopped by the material at all (see <see cref="Characters"/>: a
    /// reading, not a fact). Maps may use it to leave out what only the camera bumps into, once it has been
    /// tried in the game.
    /// </summary>
    public static bool StopsCharacters(ulong material) => (material & Characters) != 0;

    /// <summary>The same for a triangle of a placement of this origin: an invisible collider can also be <see cref="Surface.Conditional"/>.</summary>
    public static Surface Of(ulong material, ColliderOrigin origin)
        => origin == ColliderOrigin.Invisible && IsSwitched(material) ? Of(material) | Surface.Conditional : Of(material);

    /// <summary>
    /// For the material of an invisible collider: the game switches it on and off, so a map leaves it out unless
    /// the running game says it is there. A zone wall carries the same bit and is always there; on water the bit
    /// means diving (see <see cref="Switched"/>).
    /// </summary>
    public static bool IsSwitched(ulong material) => (material & (Switched | 0x10)) == Switched && (material & Water) != Water;
}
