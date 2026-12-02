using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Tribes.Logic;

/// <summary>One of the rewards a quest's reward window asks you to choose from.</summary>
/// <param name="Slot">Its place in the window (0 is the first listed).</param>
/// <param name="ItemId">The item, without the high-quality mark (1 is gil).</param>
/// <param name="Hq">High quality.</param>
/// <param name="Icon">The icon the window shows for it (<see cref="RewardChoice.GilIcon"/>: a sack of gil).</param>
/// <param name="Amount">How many (for gil, how much).</param>
/// <param name="Name">The name the window shows.</param>
/// <param name="PriceLow">What a vendor pays for one (the item's <c>PriceLow</c>; 0 for gil).</param>
/// <param name="MateriaParam">The materia's stat from the game data, or zero when the item has no materia stat.</param>
public sealed record RewardOption(int Slot, uint ItemId, bool Hq, uint Icon, uint Amount, string Name, uint PriceLow, uint MateriaParam = 0)
{
    public bool IsGil => ItemId == RewardChoice.GilItem || Icon == RewardChoice.GilIcon;

    /// <summary>What a vendor pays for all of it (an amount of 0 counts as one).</summary>
    public ulong VendorValue => (ulong)PriceLow * (Amount == 0 ? 1u : Amount);

    public override string ToString()
        => IsGil ? $"{Slot + 1}: {Amount} gil" : $"{Slot + 1}: {Name}{(Hq ? " (HQ)" : "")} x{Amount} (item {ItemId}, sells for {VendorValue} gil)";
}

public enum RewardAction { Wait, Select, Complete }

/// <summary>
/// Chooses among the displayed rewards by materia stat, with gil and vendor value as fallbacks.
/// </summary>
public static class RewardChoice
{
    /// <summary>The icon the reward window shows for a sack of gil.</summary>
    public const uint GilIcon = 26001;
    /// <summary>The item id of gil.</summary>
    public const uint GilItem = 1;

    private enum Preference { Vendor, Gil, SpecialistMateria, SpeedMateria, CommonMateria, PriorityMateria, PlayerChoice }

    private static bool OnlyMateria(IReadOnlyList<RewardOption> options)
        => options.All(o => o.MateriaParam != 0 && !o.IsGil);

    private static (Preference Kind, ulong Value) Rank(RewardOption option, bool onlyMateria, uint preferredStat)
    {
        if (option.IsGil) return (Preference.Gil, option.Amount);
        if (preferredStat != 0 && option.MateriaParam == preferredStat) return (Preference.PlayerChoice, 0);
        return option.MateriaParam switch
        {
            27 or 11 or 10 => (Preference.PriorityMateria, 0), // Critical Hit, CP, GP
            22 or 44 => (Preference.CommonMateria, 0), // Direct Hit, Determination
            70 or 71 or 72 or 73 => (Preference.CommonMateria, 0), // Craftsmanship, Control, Gathering, Perception
            45 or 46 when onlyMateria => (Preference.SpeedMateria, 0), // Skill Speed, Spell Speed
            _ when onlyMateria => (Preference.SpecialistMateria, 0),
            _ => (Preference.Vendor, option.VendorValue),
        };
    }

    /// <summary>The reward to take, or null when the window offers no choice. Equal ranks go to the first listed slot.</summary>
    public static RewardOption? Pick(IReadOnlyList<RewardOption> options, uint preferredStat = 0)
    {
        var onlyMateria = OnlyMateria(options);
        return options.OrderBy(o => o.Slot).MaxBy(o => Rank(o, onlyMateria, preferredStat));
    }

    /// <summary>An optional reward must be selected before the hand-in, even if Complete is already lit.</summary>
    public static RewardAction Next(bool expectsChoice, RewardOption? pick, RewardOption? selected, bool canComplete, bool submitted = false)
    {
        if (pick != null)
        {
            if (submitted || !canComplete || selected == null || selected.Slot != pick.Slot || selected.ItemId != pick.ItemId || selected.Hq != pick.Hq)
                return RewardAction.Select;
            return RewardAction.Complete;
        }
        if (canComplete && (!expectsChoice || selected != null && !submitted)) return RewardAction.Complete;
        return RewardAction.Wait;
    }

    /// <summary>Why the pick is the one taken (for the log).</summary>
    public static string Why(RewardOption pick, IReadOnlyList<RewardOption> options, uint preferredStat = 0)
    {
        switch (Rank(pick, OnlyMateria(options), preferredStat).Kind)
        {
            case Preference.PlayerChoice: return "your preferred materia";
            case Preference.PriorityMateria:
            case Preference.CommonMateria: return "commonly used materia";
            case Preference.SpeedMateria: return "speed materia for a shorter recast";
            case Preference.SpecialistMateria: return "the first listed materia";
            case Preference.Gil: return "gil comes first";
        }
        var best = options.Count(o => o.VendorValue == pick.VendorValue);
        return best > 1 ? $"{best} sell for the most ({pick.VendorValue} gil); the first listed" : $"sells for the most ({pick.VendorValue} gil)";
    }
}
