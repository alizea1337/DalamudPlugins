using System;

namespace Provenance.Core.Logic.Character;

/// <summary>
/// When a gearset may be saved after a new tool went on. The game's save writes every slot, so it is allowed only when the
/// main hand is the sole change: the set is the one being worn, its main hand is still the one it had, and every other
/// slot matches it, quality included (an HQ item is saved as its id plus 1,000,000).
/// </summary>
public static class GearsetSave
{
    public static bool OnlyMainHandChanged(int set, int current, uint original, uint incoming, ReadOnlySpan<uint> saved,
        ReadOnlySpan<uint> worn)
        => set >= 0 && current == set && saved.Length == 14 && worn.Length == 14 && saved[0] == original
            && worn[0] == incoming && saved[1..].SequenceEqual(worn[1..]);

    /// <summary>A window that can change gearsets or what is worn. None may be open while a set is saved.</summary>
    public static bool GearsetWindow(string name) => name.Contains("GearSet", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("Character", StringComparison.Ordinal) || name.StartsWith("MiragePrism", StringComparison.Ordinal)
        || name is "ArmouryBoard" or "RecommendEquip" or "BannerEditor" or "BannerList" or "BannerPreview";
}
