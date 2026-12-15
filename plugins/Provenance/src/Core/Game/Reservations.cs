using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Inventory;

namespace Provenance.Core.Game;

/// <summary>
/// The logged-in character's reserved items (<see cref="ItemReservations"/>), saved in the settings. Activities reserve
/// and release through <see cref="CoreContext.Reservations"/>; every caller that uses up bag items asks how many are
/// free. Framework thread.
/// </summary>
internal sealed class Reservations
{
    private readonly Configuration config;

    public Reservations(Configuration config) => this.config = config;

    private static ulong Character => Services.ClientState.IsLoggedIn && Services.PlayerState.IsLoaded ? Services.PlayerState.ContentId : 0;

    /// <summary>The logged-in character's reservations (none while nobody is logged in). Read them, don't change them through this.</summary>
    public static ItemReservations For(Configuration config)
        => Character is var id and not 0 && config.Reservations.TryGetValue(id, out var list) ? new(list) : None;

    /// <summary>No reservations (asked every frame by crafters and pages: nothing is made for it). Never changed.</summary>
    private static readonly ItemReservations None = new(new List<ItemReservation>());

    /// <summary>The logged-in character's reservations, to read.</summary>
    public ItemReservations Current => For(config);

    /// <summary>Copies of an item in this quality in the bags that <paramref name="owner"/> may use (null: any caller without reservations of its own).</summary>
    public static int Free(Configuration config, uint itemId, bool hq, string? owner = null)
        => ItemReservations.Free(GameState.BagCount(itemId, hq), For(config).Held(itemId, hq, owner));

    /// <summary>Copies of an item in either quality in the bags that aren't reserved for any activity (crafting food and medicine).</summary>
    public static int Free(Configuration config, uint itemId) => Free(config, itemId, false) + Free(config, itemId, true);

    /// <summary>Holds <paramref name="count"/> more of an item for <paramref name="owner"/> and saves. False while nobody is logged in.</summary>
    public bool Reserve(string owner, uint itemId, bool hq, int count)
    {
        if (Character is not (var id and not 0)) return false;
        if (!config.Reservations.TryGetValue(id, out var list)) config.Reservations[id] = list = new();
        new ItemReservations(list).Reserve(owner, itemId, hq, count, DateTime.UtcNow);
        Save(id, list);
        return true;
    }

    /// <summary>Everything <paramref name="owner"/> holds.</summary>
    public void Release(string owner) => Change(book => book.Release(owner));

    /// <summary>Both qualities of one item <paramref name="owner"/> holds.</summary>
    public void Release(string owner, uint itemId) => Change(book => book.Release(owner, itemId));

    /// <summary>Up to <paramref name="count"/> of one item and quality <paramref name="owner"/> holds (handed in or used by it).</summary>
    public void Release(string owner, uint itemId, bool hq, int count) => Change(book => book.Release(owner, itemId, hq, count));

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
