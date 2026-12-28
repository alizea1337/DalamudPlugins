using System;

namespace Provenance.Core.Logic.Run;

internal enum ExchangeShop { Inclusion, Item, Currency }
internal readonly record struct ExchangeRow(ExchangeShop Shop, ushort Parent, int Index, uint Item, uint Units, uint Currency, uint Price)
{
    // Validate before reserving a receipt, but persist it before the callback can spend anything.
    internal bool PrepareDirect(ushort parent, int quantity, bool busy, Func<bool>? record) =>
        !busy && parent != 0 && parent == Parent && Shop != ExchangeShop.Inclusion && Index >= 0
        && quantity is >= 1 and <= 99 && (record == null || record());

    internal static bool IndexReady(Span<bool> seen, int index, uint visible, uint underlying)
    {
        if ((uint)index >= seen.Length || seen[index] || visible == 0 || visible != underlying) return false;
        seen[index] = true;
        return true;
    }
}

/// <summary>One submitted exchange. Match its current parent, row and modal before using its single confirmation.</summary>
internal sealed class ExchangePurchase(ExchangeRow row, int quantity, int owned, DateTime now)
{
    private readonly ExchangeReceipt receipt = new(owned, buying: true, now, (long)row.Units * quantity);
    private ushort firstDialog;
    private bool closed, cancelPressed;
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
    /// <summary>The confirmation was pressed: from here on the exchange may have gone through.</summary>
    public bool Confirmed => receipt.ConfirmationAttempted;
    public void CancelPressed() => cancelPressed = true;
    /// <summary>
    /// The confirmation was cancelled and is gone: nothing was exchanged. One that went away by itself can have been confirmed by the
    /// player, so its receipt is waited for.
    /// </summary>
    public bool Declined => closed && cancelPressed && !Confirmed;
    public bool TryConfirm(DateTime observed, bool sceneBusy, bool buttonReady) => firstDialog != 0 && !closed
        && receipt.TryConfirm(observed, sceneBusy, buttonReady);
}
