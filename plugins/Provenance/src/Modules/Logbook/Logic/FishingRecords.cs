using System;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Logbook.Logic;

internal static class FishingRecords
{
    public const uint SpearfishStart = 20_000;
    // Rare weather transitions in the log can be weeks apart. Bounds the calendar calculation for malformed data.
    public static readonly TimeSpan Forecast = TimeSpan.FromDays(365);

    // Higher SpearfishingItem rows include maps and delivery items. Row zero in FishParameter has no fish.
    public static bool Listed(uint rowId, uint itemId, bool appearsInLog)
        => appearsInLog && rowId is > 0 and < 30_000 && itemId is > 0 and < 1_000_000;

    /// <summary>The game indexes each fish by its sheet row, independently of any item in the bags.</summary>
    public static bool? Recorded(uint rowId, ReadOnlySpan<byte> rod, int lastRod, ReadOnlySpan<byte> spear, int lastSpear)
    {
        if (rowId is 0 or >= 30_000) return null;
        var isSpear = rowId >= SpearfishStart;
        var bit = (int)(isSpear ? rowId - SpearfishStart : rowId);
        var field = isSpear ? spear : rod;
        // ClientStructs gives the last sheet index inclusively, but the fixed span is the physical limit.
        if (bit > (isSpear ? lastSpear : lastRod) || bit / 8 >= field.Length) return null;
        return (field[bit / 8] & (1 << (bit % 8))) != 0;
    }

    /// <summary>One affordable exchange batch of the requested tackle.</summary>
    /// <param name="units">How many one exchange at <paramref name="price"/> hands over.</param>
    public static int BaitExchangeAmount(int wanted, int price, uint units, int currency)
        => price <= 0 ? 0 : (int)Math.Clamp((long)(currency / price) * units, 0, Math.Clamp(wanted, 0, 99));

    public static bool WaitElsewhere(TimeSpan? nextBite, TimeSpan preparation) => nextBite > preparation;

    public static string? StartBlocker(bool reelingIn, bool anglerActive, bool gearOut)
    {
        if (reelingIn || anglerActive) return L("Wait for the previous fishing session to finish.");
        return gearOut ? L("Put the rod away or close the spearfishing window first.") : null;
    }
}

/// <summary>One tackle order at a time. A new batch is possible after the previous one arrives and is used.</summary>
internal sealed class BaitRestock
{
    public uint Pending { get; private set; }

    public bool Order(uint bait, int held)
    {
        if (Pending != 0 || bait == 0 || held != 0) return false;
        Pending = bait;
        return true;
    }

    public bool Received(int held)
    {
        if (Pending == 0 || held <= 0) return false;
        Pending = 0;
        return true;
    }
}
