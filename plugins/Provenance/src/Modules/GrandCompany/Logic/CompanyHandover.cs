using System;
using System.Linq;
using Provenance.Core.Logic.Inventory;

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
    public bool CanHandIn(bool highQuality, int quantity, int held)
        => quantity > 0 && (highQuality ? LargestHighStack : LargestNormalStack) >= quantity
            && ItemReservations.CanSpend(highQuality ? HighQuality : NormalQuality, held, quantity);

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

internal sealed record CompanyReceipt(CompanyRequest Request, bool HighQuality, uint? Seals, CompanyDay Day);

/// <summary>Track the exact stack and seal balance across the one Deliver click.</summary>
internal sealed record CompanyHandIn(CompanyRequest Request, bool HighQuality, int Before, uint HeldBefore,
    int Bonus)
{
    private long? sealsBy;
    public bool WaitingForSeals => sealsBy.HasValue;

    public CompanyReceipt? Verify(CompanyDay day, int inBags, uint? held, long milliseconds)
    {
        if (day.Requests.Any(r => r.JobId == Request.JobId) || inBags > Before - Request.Quantity) return null;
        if (held > HeldBefore && CompanyHandover.Payout(Request, HighQuality, Bonus) is { } expected)
        {
            var change = held.Value - HeldBefore;
            if (change == expected.Truncated || change == expected.Rounded)
                return new(Request, HighQuality, change, day);
        }
        // The list and bags can lag behind the click. Only their first agreement starts the balance wait.
        sealsBy ??= milliseconds + 2000;
        return milliseconds < sealsBy ? null : new(Request, HighQuality, null, day);
    }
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
    public static (long Quality, uint Truncated, uint Rounded)? Payout(CompanyRequest request, bool highQuality, int bonusPercent)
    {
        if (request.JobId is < 8 or > 18 || request.Seals <= 0 || bonusPercent is not (0 or 5 or 10 or 15))
            return null;
        var quality = (long)request.Seals * (highQuality && request.JobId < 16 ? 2 : 1);
        var hundredths = quality * (100 + bonusPercent);
        var rounded = (hundredths + 50) / 100;
        return rounded <= uint.MaxValue ? (quality, (uint)(hundredths / 100), (uint)rounded) : null;
    }

    public static (SealCheck Check, uint? SealsToSpend) CheckSeals(CompanyRequest request, bool highQuality, int shown, int bonusPercent, uint? room)
    {
        if (shown <= 0 || room == null || Payout(request, highQuality, bonusPercent) is not { } expected)
            return (SealCheck.Unknown, null);
        var listed = request.Seals;
        var (qualityReward, truncated, rounded) = expected;
        var showsBase = request.Bonus && (long)shown * 2 == listed;
        uint payout;
        if (showsBase || shown == listed || shown == qualityReward)
        {
            // The officer can list bonuses separately. At the one-seal boundary the native loss warning settles
            // the rounding; the hand-in always declines that warning. Below both totals, allow for the higher one.
            payout = room.Value == truncated ? truncated : rounded;
        }
        else if (shown == truncated || shown == rounded) payout = (uint)shown;
        else return (SealCheck.Unknown, null);

        return payout <= room.Value ? (SealCheck.Fits, null) : (SealCheck.Full, payout - room.Value);
    }
}
