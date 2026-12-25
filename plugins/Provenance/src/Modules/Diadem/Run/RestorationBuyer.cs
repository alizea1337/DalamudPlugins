using System;
using System.Linq;
using Provenance.Core;
using Provenance.Core.Game;
using Provenance.Core.Workers;
using Provenance.Modules.Diadem.Data;
using Provenance.Modules.Diadem.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Diadem.Run;

/// <summary>One affordable exchange per trip to Enie, with a saved receipt before her shop can spend scrips.</summary>
internal sealed class RestorationBuyer
{
    private readonly CoreContext core;
    private readonly BookBuyer buyer;
    private RestorationWare? ware;

    public RestorationBuyer(CoreContext core)
    {
        this.core = core;
        buyer = new BookBuyer(core, (text, _) => DebugLog.Write("diadem", text)) { ExactMenu = true, BeforeExchange = SaveReceipt };
    }

    private DiademSettings Settings => core.Config.Diadem;
    public string Status => buyer.Status;
    public string? Failure => buyer.Failure;
    public bool Done => buyer.Finished;

    public void Begin(RestorationWare item, int amount)
    {
        ware = item;
        buyer.Begin([new BookOrder(item.Offer.ItemId, item.Offer, amount)]);
    }

    private bool SaveReceipt(int before, int balance, int count)
    {
        if (ware == null || Settings.PendingPurchase != null || !Services.PlayerState.IsLoaded || Services.PlayerState.ContentId == 0) return false;
        Settings.PendingPurchase = new(ware.Offer.ItemId, before, balance, (int)ware.Offer.Units, ware.Offer.Cost, count);
        Settings.PurchaseOwner = Services.PlayerState.ContentId;
        core.Config.Save();
        return true;
    }

    public void Tick() => buyer.Tick();
    public void Stop() => buyer.Cancel();

    /// <summary>Repeated calls, including after relog, may settle the same purchase only once.</summary>
    public string? Settle()
    {
        if (Settings.PendingPurchase is not { } receipt) return null;
        if (!Services.PlayerState.IsLoaded || Services.PlayerState.ContentId != Settings.PurchaseOwner)
            return L("The character who started the exchange must check its receipt.");
        if (receipt.Check(GameState.ReceivedCount(receipt.Item), GameState.CurrencyCount(RestorationShop.Scrip)) != PurchaseEvidence.Received)
            return L("Check your bags and scrip balance before clearing the pending exchange.");
        if (Settings.Shopping.FirstOrDefault(w => w.ItemId == receipt.Item) is { } wish)
        {
            wish.Count = Math.Max(0, wish.Count - receipt.Units * receipt.Exchanges);
            if (wish.Count == 0) Settings.Shopping.Remove(wish);
        }
        Settings.PendingPurchase = null;
        Settings.PurchaseOwner = 0;
        core.Config.Save();
        return null;
    }
}
