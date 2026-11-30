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

    public void DialogClosed() => closed |= firstDialog != 0;
    public bool TryConfirm(DateTime observed, bool sceneBusy, bool buttonReady) => firstDialog != 0 && !closed
        && receipt.TryConfirm(observed, sceneBusy, buttonReady);
}
