using System;

namespace Provenance.Modules.GrandCompany.Logic;

internal enum SealCheck { Unknown, Fits, Full }

internal readonly record struct CompanyOffer(uint ItemId, int Quantity, bool HighQuality, bool SafeSource)
{
    public bool Matches(CompanyRequest request, bool highQuality) => SafeSource && ItemId == request.ItemId
        && Quantity >= request.Quantity && HighQuality == highQuality;
}

internal readonly record struct CompanyStock(int NormalQuality, int HighQuality, int LargestNormalStack, int LargestHighStack)
{
    private bool ProtectedNormal { get; init; }
    private bool ProtectedHigh { get; init; }
    public int LargestStack => Math.Max(LargestNormalStack, LargestHighStack);
    // The recipe window chooses a quality, so a protected piece rules out every copy of that quality as an ingredient.
    public int Ingredients(bool highQuality)
    {
        if (highQuality) return ProtectedHigh ? 0 : HighQuality;
        return ProtectedNormal ? 0 : NormalQuality;
    }
    public CompanyStock Protect(bool highQuality) => highQuality ? this with { ProtectedHigh = true } : this with { ProtectedNormal = true };
    public CompanyStock Add(int count, bool highQuality) => highQuality
        ? this with { HighQuality = HighQuality + count, LargestHighStack = Math.Max(LargestHighStack, count) }
        : this with { NormalQuality = NormalQuality + count, LargestNormalStack = Math.Max(LargestNormalStack, count) };
}

internal static class CompanyHandover
{
    // The officer removes delivered jobs from the visible tab. Two indistinguishable rows need the player.
    public static int DisplayedRow(ReadOnlySpan<(uint ItemId, int Quantity)> rows, uint itemId, int quantity)
    {
        var index = -1;
        for (var i = 0; i < rows.Length; i++)
        {
            if (rows[i] != (itemId, quantity)) continue;
            if (index >= 0) return -1;
            index = i;
        }
        return index;
    }

    /// <summary>The listed reward includes the day's demand bonus. HQ doubles crafting rewards. Seal allowances apply to the payout.</summary>
    public static (SealCheck Check, uint? SealsToSpend) CheckSeals(CompanyRequest request, bool highQuality, int shown, int bonusPercent, uint? room)
    {
        var listed = request.Seals;
        if (request.JobId is < 8 or > 18 || listed <= 0 || shown <= 0 || room == null || bonusPercent is not (0 or 5 or 10 or 15))
            return (SealCheck.Unknown, null);
        var qualityReward = (long)listed * (highQuality && request.JobId < 16 ? 2 : 1);
        var hundredths = qualityReward * (100 + bonusPercent);
        var truncated = hundredths / 100;
        var rounded = (hundredths + 50) / 100;
        var showsBase = request.Bonus && (long)shown * 2 == listed;
        long payout;
        if (showsBase || shown == listed || shown == qualityReward)
        {
            // The officer can list bonuses separately. At the one-seal boundary the native loss warning settles
            // the rounding; the hand-in always declines that warning. Below both totals, allow for the higher one.
            payout = room.Value == truncated ? truncated : rounded;
        }
        else if (shown == truncated || shown == rounded) payout = shown;
        else return (SealCheck.Unknown, null);

        if (payout > uint.MaxValue) return (SealCheck.Unknown, null);
        return payout <= room.Value ? (SealCheck.Fits, null) : (SealCheck.Full, (uint)payout - room.Value);
    }
}
