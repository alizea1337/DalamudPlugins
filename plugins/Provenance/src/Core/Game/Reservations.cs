using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Inventory;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Game;

/// <summary>
/// The logged-in character's reserved items (<see cref="ItemReservations"/>), saved in the settings. Activities reserve
/// and release through <see cref="CoreContext.Reservations"/>; every caller that uses up bag items asks how many are
/// free. Watched every frame: while nothing runs, a reservation shrinks to what the bags still hold, and at login and
/// at every run start entries whose owner is gone or done with them are released. Framework thread.
/// </summary>
internal sealed class Reservations : IFrameObserver
{
    private readonly Configuration config;
    private readonly IReadOnlyList<IReservationOwner> owners;
    private readonly Func<bool> anyActive;
    private readonly ReservationWatch watch = new();

    /// <param name="owners">The modules that reserve items (filled as the modules are added).</param>
    /// <param name="anyActive">An activity is under way: items may be on the move, so nothing shrinks meanwhile.</param>
    public Reservations(Configuration config, IReadOnlyList<IReservationOwner> owners, Func<bool> anyActive)
    {
        this.config = config;
        this.owners = owners;
        this.anyActive = anyActive;
    }

    private static ulong Character => Services.ClientState.IsLoggedIn && Services.PlayerState.IsLoaded ? Services.PlayerState.ContentId : 0;

    /// <summary>No reservations (asked every frame by crafters and pages: nothing is made for it). Never changed.</summary>
    private static readonly ItemReservations None = new(new List<ItemReservation>());

    /// <summary>The logged-in character's reservations (none while nobody is logged in). Read them, don't change them through this.</summary>
    public static ItemReservations For(Configuration config)
        => Character is var id and not 0 && config.Reservations.TryGetValue(id, out var list) ? new(list) : None;

    /// <summary>The logged-in character's reservations, to read.</summary>
    public ItemReservations Current => For(config);

    /// <summary>Copies of an item in this quality in the bags that <paramref name="owner"/> may use (null: any caller without reservations of its own).</summary>
    public static int Free(Configuration config, uint itemId, bool hq, string? owner = null)
        => ItemReservations.Free(GameState.BagCount(itemId, hq), For(config).Held(itemId, hq, owner));

    /// <summary>
    /// Copies of an item in either quality, the Cosmopouch's included, that aren't reserved for any activity (crafting food
    /// and medicine): <see cref="GameState.BagCount(uint)"/> when nothing is.
    /// </summary>
    public static int Free(Configuration config, uint itemId) => Free(config, itemId, false) + Free(config, itemId, true) + GameState.PouchCount(itemId);

    /// <summary>The activity's name for the player ("Levequests"); "another activity" for a key no module has.</summary>
    public string NameOf(string key) => owners.FirstOrDefault(o => o.Key == key)?.Name ?? L("another activity");

    /// <summary>The name of the activity holding an item (the first one, should several), or "another activity".</summary>
    public string HolderOf(uint itemId, bool collectable)
        => Current.Entries.FirstOrDefault(e => e.ItemId == itemId && e.Collectable == collectable) is { } entry ? NameOf(entry.Owner) : L("another activity");

    /// <summary>
    /// Holds <paramref name="count"/> more of an item for <paramref name="owner"/> and saves. Only items already in the bags:
    /// a reservation shrinks to what the bags hold within two seconds while nothing runs. False while nobody is logged in,
    /// and for an owner key no module registered (<see cref="IModule.ReservationOwner"/>; written to the debug log).
    /// </summary>
    public bool Reserve(string owner, uint itemId, bool hq, int count, bool collectable = false)
    {
        if (!ReservationKeeper.CanReserve(owner, owners.Select(o => o.Key).ToHashSet()))
        {
            DebugLog.Write("reservations", $"refused: owner key \"{owner}\" isn't registered as a reservation owner (item {itemId})");
            return false;
        }
        if (Character is not (var id and not 0)) return false;
        if (!config.Reservations.TryGetValue(id, out var list)) config.Reservations[id] = list = new();
        new ItemReservations(list).Reserve(owner, itemId, hq, count, DateTime.UtcNow, collectable);
        Save(id, list);
        return true;
    }

    /// <summary>Everything <paramref name="owner"/> holds.</summary>
    public void Release(string owner) => Change(book => book.Release(owner));

    /// <summary>Every kind of one item <paramref name="owner"/> holds.</summary>
    public void Release(string owner, uint itemId) => Change(book => book.Release(owner, itemId));

    /// <summary>Up to <paramref name="count"/> of one item and kind <paramref name="owner"/> holds (handed in or used by it).</summary>
    public void Release(string owner, uint itemId, bool hq, int count, bool collectable = false)
        => Change(book => book.Release(owner, itemId, hq, count, collectable));

    public void Observe()
    {
        var who = Character;
        var active = anyActive();
        var (checkOwners, reconcile) = watch.Tick(who, active, who != 0 && Data.Stock.BagsReady(), DateTime.UtcNow);
        if (checkOwners) CheckOwners(active ? "a run started" : "login");
        if (!reconcile || !config.Reservations.TryGetValue(who, out var list)) return;
        var before = list.Sum(e => e.Count);
        if (!new ItemReservations(list).Reconcile(GameState.BagCount, id => GameState.Collectables(id).Count, GameState.PouchCount)) return;
        DebugLog.Write("reservations", $"shrunk to the bags: {before} held before, {list.Sum(e => e.Count)} now");
        Save(who, list);
    }

    /// <summary>Releases the entries no registered owner still needs (one debug-log line when any go).</summary>
    private void CheckOwners(string when)
    {
        if (Character is not (var id and not 0) || !config.Reservations.TryGetValue(id, out var list)) return;
        var released = ReservationKeeper.ReleaseUnneeded(new ItemReservations(list),
            key => owners.FirstOrDefault(o => o.Key == key) is { } owner ? owner.StillNeeds : null);
        if (released == 0) return;
        DebugLog.Write("reservations", $"{when}: released {released} entries whose owner is gone or no longer needs them");
        Save(id, list);
    }

    private void Change(Action<ItemReservations> change)
    {
        if (Character is not (var id and not 0) || !config.Reservations.TryGetValue(id, out var list)) return;
        change(new ItemReservations(list));
        Save(id, list);
    }

    private void Save(ulong id, List<ItemReservation> list)
    {
        if (list.Count == 0) config.Reservations.Remove(id);
        config.Save();
    }
}
