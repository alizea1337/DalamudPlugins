using System;

namespace Provenance.Core.Logic.Crafting;

/// <summary>
/// The class changes before all of its gear is on. Repairs and materia read what is worn, so they wait for the whole gearset,
/// not only its tool: a piece of the class before still in its slot would be read for the new one.
/// </summary>
internal static class GearChange
{
    /// <summary>The longest wait: a gearset with a missing or replaced piece never matches.</summary>
    public static readonly TimeSpan Latest = TimeSpan.FromSeconds(0.8);

    /// <param name="saved">The gearset's items by slot, 0 for a slot it leaves empty; none when it can't be read.</param>
    /// <param name="worn">The items worn, by slot, an HQ one as the gearset saves it.</param>
    /// <param name="sinceClassChange">Since the new class was first seen.</param>
    /// <param name="allOn">All of the gearset is worn; false when only the time ran out.</param>
    public static bool Settled(ReadOnlySpan<uint> saved, ReadOnlySpan<uint> worn, TimeSpan sinceClassChange, out bool allOn)
    {
        allOn = !saved.IsEmpty && saved[0] != 0 && saved.SequenceEqual(worn);
        return allOn || sinceClassChange >= Latest;
    }
}
