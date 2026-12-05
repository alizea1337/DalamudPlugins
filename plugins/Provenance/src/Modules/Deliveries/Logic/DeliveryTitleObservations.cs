using System;
using System.Collections.Generic;

namespace Provenance.Modules.Deliveries.Logic;

/// <summary>Recognises fresh readings in the game's shared slot and watches weekly allowance changes
/// even for clients outside the current plan. Only a game reply can confirm the lifetime count.</summary>
internal sealed class DeliveryTitleObservations
{
    private readonly Dictionary<uint, int> used = new();
    private readonly Dictionary<uint, Refresh> refreshes = new();
    private readonly HashSet<uint> awaitingWeekReset = new();
    private readonly record struct Refresh(int Minimum, long After, long Until);
    private ulong owner;
    private long resetWeek;
    private bool slotSeen;
    private DeliveryTitleResult? previous;
    private DeliveryTitleResult? visible;

    public void Bind(ulong character, long week)
    {
        if (owner == character && resetWeek == week) return;
        awaitingWeekReset.Clear();
        if (owner == character && character != 0) awaitingWeekReset.UnionWith(used.Keys);
        else used.Clear();
        owner = character;
        resetWeek = week;
        refreshes.Clear();
        ForgetSlot();
    }

    public void ForgetSlot()
    {
        slotSeen = false;
        previous = visible = null;
    }

    public DeliveryTitleResult? Viewed(DeliveryTitleResult? result, bool viewing)
    {
        if (!viewing) visible = null;
        else if (slotSeen && result != previous) visible = result;
        slotSeen = true;
        previous = result;
        return visible;
    }

    public void ObserveUse(uint client, int current, int? lastCount, int required, long now)
    {
        if (!used.TryGetValue(client, out var before))
        {
            used[client] = current;
            return;
        }
        // The allowance array may still show last week's final value just after reset.
        if (awaitingWeekReset.Contains(client))
        {
            if (current == before && current != 0) return;
            awaitingWeekReset.Remove(client);
            used[client] = current;
            return;
        }
        if (current <= before) return;
        used[client] = current;
        if (lastCount >= required) return;

        int minimum = Math.Min(required, Math.Max(lastCount ?? 0, Minimum(client)) + (current - before));
        // Without a previous total, give the server time to credit the delivery before asking.
        refreshes[client] = new(minimum, lastCount.HasValue ? now : now + 15_000, now + 25_000);
    }

    public int Minimum(uint client) => refreshes.GetValueOrDefault(client).Minimum;

    public bool RefreshDue(uint client, long now)
    {
        if (!refreshes.TryGetValue(client, out var refresh)) return false;
        if (now < refresh.Until) return now >= refresh.After;
        refreshes.Remove(client);
        return false;
    }

    public void Accept(uint client, int count)
    {
        if (refreshes.TryGetValue(client, out var refresh) && count >= refresh.Minimum) refreshes.Remove(client);
    }
}
