using System;

namespace Provenance.Modules.GrandCompany.Logic;

internal enum SealCheck { Unknown, Fits, Full }

internal readonly record struct CompanyStock(int NormalQuality, int HighQuality, int LargestStack)
{
    public CompanyStock Add(int count, bool highQuality) => new(NormalQuality + (highQuality ? 0 : count),
        HighQuality + (highQuality ? count : 0), Math.Max(LargestStack, count));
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
    public static SealCheck CheckSeals(int listed, uint jobId, bool highQuality, int shown, int bonusPercent, uint? room)
    {
        if (jobId is < 8 or > 18 || listed <= 0 || shown <= 0 || room == null || bonusPercent is not (0 or 5 or 10 or 15)) return SealCheck.Unknown;
        var qualityReward = (long)listed * (highQuality && jobId < 16 ? 2 : 1);
        var payout = qualityReward * (100 + bonusPercent) / 100;
        // Depending on which bonus is displayed separately, the seal field can be the row, HQ subtotal, or final reward.
        if (shown != listed && shown != qualityReward && shown != payout) return SealCheck.Unknown;
        return payout <= room.Value ? SealCheck.Fits : SealCheck.Full;
    }
}
