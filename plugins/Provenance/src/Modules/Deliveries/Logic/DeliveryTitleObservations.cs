using System;
using System.Collections.Generic;

namespace Provenance.Modules.Deliveries.Logic;

internal readonly record struct DeliveryTitleActivity(bool Tracking, bool Running)
{
    public bool MayRequest => Tracking || Running;

    public DeliveryTitleSample? Select(DeliveryTitleSample sample, bool leftOut, bool refresh, uint? pendingId)
    {
        if (MayRequest && refresh) return sample with { AwaitingCredit = true };
        if (Tracking && !leftOut) return sample;
        return pendingId == sample.Id ? sample with { ReplyOnly = true } : null;
    }
}

/// <summary>Recognises fresh readings in the game's shared slot and watches weekly allowance changes
/// even for clients outside the current plan. Only a game reply can confirm the lifetime count.</summary>
internal sealed class DeliveryTitleObservations
{
    private readonly Dictionary<uint, int> used = new();
    private readonly Dictionary<uint, Refresh> refreshes = new();
    private readonly HashSet<uint> awaitingWeekReset = new();
    // The minimum survives the request window, including a hand-in observed entirely while idle.
    private readonly record struct Refresh(int Minimum, long After, long? Until);
    private ulong owner;
    private long resetWeek;
    private bool slotSeen;
    private DeliveryTitleResult? previous;
    private DeliveryTitleResult? visible;

    /// <summary>Returns whether the reader must discard its confirmed counts and outstanding request.</summary>
    public bool ObserveAvailability(ulong? character, bool available)
    {
        if (character is { } current && owner != current)
        {
            Bind(current, 0);
            return true;
        }
        if (!available) ForgetSlot();
        return false;
    }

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

    public static int? ViewedCount(DeliveryTitleResult? viewed, uint title, int required, int minimum)
        => viewed is { } reply && reply.Id == title && reply.Max == required &&
           reply.Current >= minimum && reply.Current <= reply.Max ? (int)reply.Current : null;

    public void ObserveUse(uint client, int current, int? lastCount, int required, long now, bool mayRequest)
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
        refreshes[client] = new(minimum, lastCount.HasValue ? now : now + 15_000, mayRequest ? now + 25_000 : null);
    }

    public int Minimum(uint client) => refreshes.GetValueOrDefault(client).Minimum;

    public bool RefreshDue(uint client, long now)
    {
        if (!refreshes.TryGetValue(client, out var refresh)) return false;
        return now >= refresh.After && now < refresh.Until;
    }

    public void Accept(uint client, int count)
    {
        if (refreshes.TryGetValue(client, out var refresh) && count >= refresh.Minimum) refreshes.Remove(client);
    }
}
