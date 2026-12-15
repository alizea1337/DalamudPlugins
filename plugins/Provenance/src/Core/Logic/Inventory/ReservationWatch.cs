using System;
using System.Collections.Generic;

namespace Provenance.Core.Logic.Inventory;

/// <summary>Which owner check is due: none, the one at login, or the one at a run start.</summary>
internal enum ReservationCheck { None, Login, RunStart }

/// <summary>One frame's verdict.</summary>
/// <param name="Check">Check the owners now, and why.</param>
/// <param name="Reconcile">Shrink the reservations to the bags now.</param>
/// <param name="RunStarted">An activity turned active this frame.</param>
internal readonly record struct ReservationTick(ReservationCheck Check, bool Reconcile, bool RunStarted);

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
    /// <remarks>
    /// The owners are checked at login once the bags are read, and one frame after a run starts (once the bags are read,
    /// unless the run is over by then). A character switch is a login, never a run start. The reservations shrink to the
    /// bags every two seconds while nothing runs.
    /// </remarks>
    public ReservationTick Tick(ulong who, bool active, bool bagsReady, DateTime now)
    {
        if (who != character)
        {
            character = who;
            loginPending = who != 0;
            nextReconcile = default;
            runStartSeen = runStartPending = false;
            wasActive = active;
        }
        var started = false;
        if (runStartSeen) { runStartSeen = false; runStartPending = true; }
        if (active && !wasActive) { runStartSeen = true; started = true; }
        wasActive = active;
        if (!active) runStartPending = false;
        if (who == 0 || !bagsReady) return new(ReservationCheck.None, false, started);
        var check = loginPending ? ReservationCheck.Login : runStartPending ? ReservationCheck.RunStart : ReservationCheck.None;
        loginPending = runStartPending = false;
        var reconcile = !active && now >= nextReconcile;
        if (reconcile) nextReconcile = now + ReconcileEvery;
        return new(check, reconcile, started);
    }
}

/// <summary>Who may reserve, and which entries go when their owner is gone or done with them.</summary>
internal static class ReservationKeeper
{
    /// <summary>Only a registered owner may reserve: a forgotten registration fails loudly instead of being wiped at the next check.</summary>
    public static bool CanReserve(string owner, IEnumerable<string> registered)
    {
        if (owner.Length == 0) return false;
        foreach (var key in registered) if (key == owner) return true;
        return false;
    }

    /// <summary>Releases each entry whose owner isn't registered (<paramref name="stillNeeds"/> gives null) or doesn't need it. Returns how many went.</summary>
    public static int ReleaseUnneeded(ItemReservations book, Func<string, Func<ItemReservation, bool>?> stillNeeds)
        => book.ReleaseWhere(e => stillNeeds(e.Owner) is not { } needs || !needs(e));
}
