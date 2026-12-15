using System;
using System.Collections.Generic;

namespace Provenance.Core.Logic.Inventory;

/// <summary>When to check the reservations' owners and when to shrink the reservations to the bags.</summary>
internal sealed class ReservationWatch
{
    public static readonly TimeSpan ReconcileEvery = TimeSpan.FromSeconds(2);

    private ulong character;
    private bool loginPending, wasActive, runStartSeen, runStartPending;
    private DateTime nextReconcile;

    /// <summary>One frame.</summary>
    /// <param name="who">The logged-in character's content id (0: nobody).</param>
    /// <param name="active">An activity is under way.</param>
    /// <param name="bagsReady">The bags can be read.</param>
    /// <returns>
    /// Check the owners now (at login once the bags are read, and one frame after a run starts), and shrink the reservations
    /// to the bags now (every two seconds while nothing runs).
    /// </returns>
    public (bool CheckOwners, bool Reconcile) Tick(ulong who, bool active, bool bagsReady, DateTime now)
    {
        if (who != character)
        {
            character = who;
            loginPending = who != 0;
            nextReconcile = default;
        }
        // A run start is checked on the frame after it's seen.
        if (runStartSeen) { runStartSeen = false; runStartPending = true; }
        if (active && !wasActive) runStartSeen = true;
        wasActive = active;
        if (who == 0 || !bagsReady) return default;
        var check = loginPending || runStartPending;
        if (check) loginPending = runStartPending = false;
        var reconcile = !active && now >= nextReconcile;
        if (reconcile) nextReconcile = now + ReconcileEvery;
        return (check, reconcile);
    }
}

/// <summary>Who may reserve, and which entries go when their owner is gone or done with them.</summary>
internal static class ReservationKeeper
{
    /// <summary>Only a registered owner may reserve: a forgotten registration fails loudly instead of being wiped at the next check.</summary>
    public static bool CanReserve(string owner, IReadOnlySet<string> registered) => owner.Length > 0 && registered.Contains(owner);

    /// <summary>Releases each entry whose owner isn't registered (<paramref name="stillNeeds"/> gives null) or doesn't need it. Returns how many went.</summary>
    public static int ReleaseUnneeded(ItemReservations book, Func<string, Func<ItemReservation, bool>?> stillNeeds)
        => book.ReleaseWhere(e => stillNeeds(e.Owner) is not { } needs || !needs(e));
}
