using System;

namespace Provenance.Core.Logic.Run;

internal enum ExchangeShop { Inclusion, Item, Currency }
internal readonly record struct ExchangeRow(ExchangeShop Shop, ushort Parent, int Index, uint Item, uint Units, uint Currency, uint Price);

/// <summary>One submitted exchange. Match its current parent, row and modal before using its single confirmation.</summary>
internal sealed class ExchangePurchase(ExchangeRow row, int quantity, int owned, DateTime now)
{
    private readonly ExchangeReceipt receipt = new(owned, buying: true, now, (long)row.Units * quantity);
    private ushort firstDialog;
    private bool closed;
    private DateTime? firstFailedCheck;
    public ExchangeRow Row => row;
    public int Quantity => quantity;
    public long Outputs => (long)quantity * row.Units;
    public long Cost => (long)quantity * row.Price;
    public ExchangeState Read(int count, DateTime observed) => receipt.Read(count, observed);

    public static bool VisitComplete(int requested, int received, long confirmedCost, bool singleExchange)
        => singleExchange ? confirmedCost > 0 : received >= requested;

    public bool Matches(ExchangeRow? current, int count, ushort dialog)
    {
        if (closed || dialog == 0 || current != row || count != quantity || (firstDialog != 0 && firstDialog != dialog)) return false;
        firstDialog = dialog;
        return true;
    }

    /// <summary>
    /// A confirmation that doesn't check out may still be filling in: it is looked at again for up to a second after
    /// the first failed look, never clicked meanwhile, then left alone.
    /// </summary>
    public bool MayRecheck(DateTime observed)
    {
        firstFailedCheck ??= observed;
        return observed - firstFailedCheck.Value <= TimeSpan.FromSeconds(1);
    }

    /// <summary>The confirmation checked out: a later failed look (the dialog closing after the click) gets a fresh second.</summary>
    public void ChecksPassed() => firstFailedCheck = null;

    public void DialogClosed() => closed |= firstDialog != 0;
    public bool TryConfirm(DateTime observed, bool sceneBusy, bool buttonReady) => firstDialog != 0 && !closed
        && receipt.TryConfirm(observed, sceneBusy, buttonReady);
}
