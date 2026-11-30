using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Provenance.Modules.Diadem.Logic;

public sealed record RestorationSupply(uint RecipeId, uint ItemId, string Name, uint JobId, int Level, int MaxLevel,
    int MinCollectability, int MidCollectability, int HighCollectability, int BaseScrips, int MidScrips, int HighScrips)
{
    public bool Eligible(int jobLevel) => jobLevel >= Level && jobLevel <= MaxLevel;
    public int Reward(int rating) => rating >= HighCollectability ? HighScrips :
        rating >= MidCollectability ? MidScrips : rating >= MinCollectability ? BaseScrips : 0;
    public bool Fits(int balance, int rating) => balance >= 0 && Reward(rating) is > 0 and var credit && balance <= 10000 - credit;
}

public readonly record struct KupoItem(uint Container, int Slot, int Rating);

public static class KupoFortune
{
    public const int CardLimit = 10, StampsPerCard = 5;

    public static KupoItem? NewCraft(IReadOnlyCollection<KupoItem> before, IReadOnlyCollection<KupoItem> after, int minimum)
    {
        if (after.Count != before.Count + 1 || before.Except(after).Any()) return null;
        var added = after.Except(before).ToArray();
        return added.Length == 1 && added[0].Rating >= minimum ? added[0] : null;
    }

    public static bool Received(IReadOnlyCollection<KupoItem> beforeCraft, IReadOnlyCollection<KupoItem> afterTrade,
        int beforeScrips, int afterScrips, int reward)
        => reward > 0 && (long)afterScrips - beforeScrips == reward && beforeCraft.Count == afterTrade.Count &&
           !beforeCraft.Except(afterTrade).Any();

    public static int? Vouchers(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var parts = text.Normalize(NormalizationForm.FormKC).Split('/');
        return parts.Length == 2 && int.TryParse(parts[0].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var current)
            && parts[1].Trim() == "10" && current is >= 0 and <= CardLimit ? current : null;
    }

    public static bool DrawReceived(int stage, int selected, int wanted, bool prize)
        => wanted is >= 0 and <= 3 && stage == 3 && selected == wanted && prize;
}
