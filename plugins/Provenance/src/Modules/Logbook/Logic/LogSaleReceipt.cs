namespace Provenance.Modules.Logbook.Logic;

/// <summary>One sale sent to a gil shop, with the bag total for this item and quality before the click.</summary>
internal readonly record struct LogSaleReceipt(int BeforeCount, int StackSize, int BeforeGil)
{
    // Square Enix's product comparison gives both possession limits.
    public static bool CanReceiveGil(int? gil, bool freeTrial, uint price = 1, int quantity = 1, bool highQuality = false)
    {
        var cap = freeTrial ? 300_000 : 999_999_999;
        // The HQ premium rounds up per item. The ordinary output filter excludes value from attached materia.
        var unit = highQuality ? (price * 11L + 9) / 10 : price;
        return gil >= 0 && quantity > 0 && unit > 0 && unit <= (cap - gil) / quantity;
    }

    public bool Confirmed(int? count, int? gil, bool slotCleared)
        => slotCleared && count == BeforeCount - StackSize && gil > BeforeGil;

    public bool Declined(bool shopIdle, int? count, bool sameSlot)
        => shopIdle && count == BeforeCount && sameSlot;
}
