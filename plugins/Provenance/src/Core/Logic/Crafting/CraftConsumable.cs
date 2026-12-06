using System;
using Provenance.Core.Logic.Character;

namespace Provenance.Core.Logic.Crafting;

internal enum ServingAction { Wait, Use, Active, Missing, Failed }

/// <summary>One serving before a craft, kept until the selected effect appears or its attempts run out.</summary>
internal sealed class CraftConsumable(ConsumableInfo item, bool hq, DateTime started)
{
    public ConsumableInfo Item { get; } = item;
    public bool Hq { get; } = hq;
    public int Attempts { get; private set; }
    private readonly DateTime finishBy = started.AddSeconds(30);
    private DateTime retryAt;
    private int stockBeforeUse;
    private bool servingLeftBags;

    public static (bool Hq, int Count) StockFor(bool preferHq, int normal, int high) =>
        preferHq && high > 0 ? (true, high) : (false, normal);

    public bool Expired(DateTime now) => now >= finishBy && now >= retryAt;

    public ServingAction Next(DateTime now, float secondsLeft, double needed, int stock, bool ready)
    {
        if (secondsLeft > needed) return ServingAction.Active;
        if (Attempts == 0 && stock == 0) return ServingAction.Missing;
        if (Expired(now)) return ServingAction.Failed;
        if (Attempts > 0 && stock < stockBeforeUse) servingLeftBags = true;
        if (servingLeftBags || now < retryAt) return ServingAction.Wait;
        if (Attempts >= 3) return ServingAction.Failed;
        return ready ? ServingAction.Use : ServingAction.Wait;
    }

    public void Submitted(DateTime now, int stock, bool accepted)
    {
        Attempts++;
        stockBeforeUse = stock;
        retryAt = now.AddSeconds(accepted ? 5 : 1);
    }
}
