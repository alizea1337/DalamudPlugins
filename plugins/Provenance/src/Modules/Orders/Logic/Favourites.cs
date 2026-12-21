using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Orders;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Orders.Logic;

/// <summary>An order kept to use again: its name, what's on it, and when it was saved.</summary>
[Serializable]
public sealed class FavouriteOrder
{
    /// <summary>Stays the same through renames and updates (for the window's widgets).</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Name { get; set; } = "";
    public List<OrderLine> Lines { get; set; } = new();
    public DateTime SavedUtc { get; set; }

    /// <summary>A copy of what's on an order (lines with an amount only).</summary>
    public static FavouriteOrder From(Order order, string name, DateTime nowUtc)
        => new() { Name = name, Lines = Favourites.CopyLines(order.Lines), SavedUtc = nowUtc };

    /// <summary>A fresh order with this favourite's name and lines (a copy, so editing it leaves the favourite alone).</summary>
    public Order ToOrder() => new() { Name = Name, Lines = Favourites.CopyLines(Lines) };
}

public sealed class OrderQueue
{
    public List<Order> Pending { get; set; } = new();
    public PreparedOrders? Prepared { get; set; }

    public bool CountFinished(Order order, bool configured, OrderCheckpoint? saved = null)
    {
        if (!configured || order.PreparationId == null) return configured;
        if (Prepared?.Combined?.PreparationId == order.PreparationId) return !Prepared.Matches(order);
        // A previous version saved the combined order without its breakdown. It is still Make more.
        return saved?.Combined == false || saved?.Matches(order) != true;
    }

    public void Add(FavouriteOrder favourite)
    {
        var order = favourite.ToOrder();
        if (!order.IsEmpty) Pending.Add(order);
    }

    /// <summary>
    /// An order meant to take the place of the one on Plan. A run reads the order on Plan as it goes, so while something runs
    /// the new one waits here instead. True when it was held back: the order on Plan stays.
    /// </summary>
    public bool HoldBack(Order order, bool running)
    {
        if (running && !order.IsEmpty) Pending.Add(order);
        return running;
    }

    public bool ShouldContinue(bool running, bool hosted, bool failed) => running && !hosted && !failed && Pending.Count > 0;

    public string? Advance(string? interruption, Action<Order> prepare, Func<string?> start)
    {
        if (interruption != null || TakeNext() is not { } next) return interruption;
        prepare(next);
        return start();
    }

    public Order? TakeNext()
    {
        if (Pending.Count == 0) return null;
        Prepared = null;
        var next = Pending[0];
        Pending.RemoveAt(0);
        return next;
    }
}

public static class Favourites
{
    public static FavouriteOrder SaveOrder(List<FavouriteOrder> favourites, Order order, DateTime nowUtc)
    {
        var name = UniqueName(order.Name, favourites.Select(f => f.Name));
        var favourite = FavouriteOrder.From(order, name, nowUtc);
        favourites.Insert(0, favourite);
        return favourite;
    }

    public static List<OrderLine> CopyLines(IEnumerable<OrderLine> lines)
        => lines.Where(l => l.Quantity > 0).Select(l => new OrderLine(l.ItemId, l.Quantity, l.RecipeId, l.Hq, l.Mode, l.Source)).ToList();

    /// <summary>
    /// Teamcraft's "Copy as text": one "10x Item Name" per item, the lines of one item summed (quality and recipe
    /// aren't part of the format). Pasted into Teamcraft or into Provenance's own import, it comes back as these items.
    /// </summary>
    public static string ToTeamcraftText(IEnumerable<OrderLine> lines, Func<uint, string> name)
        => string.Join("\n", lines.Where(l => l.Quantity > 0).GroupBy(l => l.ItemId).Select(g => $"{g.Sum(l => l.Quantity)}x {name(g.Key)}"));

    /// <summary>
    /// A favourite that is just this one item (in any amount, quality or recipe): what a star in Browse saves. A monster
    /// drop row's star (<paramref name="source"/> Hunt) and the item's other rows' stars are separate favourites.
    /// </summary>
    public static bool IsJust(FavouriteOrder favourite, uint itemId, SourcePreference source = SourcePreference.Auto)
    {
        var lines = favourite.Lines.Where(l => l.Quantity > 0).ToList();
        return lines.Count > 0 && lines.All(l => l.ItemId == itemId && (l.Source == SourcePreference.Hunt) == (source == SourcePreference.Hunt));
    }

    /// <summary>One item as a favourite order of its own (a star in Browse).</summary>
    public static FavouriteOrder OfItem(uint itemId, int quantity, uint recipeId, bool hq, string name, DateTime nowUtc, SourcePreference source = SourcePreference.Auto)
        => new() { Name = name, Lines = new List<OrderLine> { new(itemId, Math.Max(1, quantity), recipeId, hq, source: source) }, SavedUtc = nowUtc };

    /// <summary>A name no other favourite has: "Popcorn", then "Popcorn (2)", "Popcorn (3)" (ignoring case).</summary>
    public static string UniqueName(string wanted, IEnumerable<string> taken)
    {
        var name = string.IsNullOrWhiteSpace(wanted) ? L("Favourite order") : wanted.Trim();
        var names = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase);
        if (!names.Contains(name)) return name;
        for (var i = 2; ; i++)
            if (!names.Contains($"{name} ({i})")) return $"{name} ({i})";
    }

    /// <summary>The same items in the same amounts, quality and recipe, whatever the order of the lines.</summary>
    public static bool SameLines(IEnumerable<OrderLine> a, IEnumerable<OrderLine> b)
    {
        static IEnumerable<(uint, uint, bool, OrderMode, SourcePreference, int)> Key(IEnumerable<OrderLine> lines)
            => lines.Where(l => l.Quantity > 0).GroupBy(l => (l.ItemId, l.RecipeId, l.Hq, l.Mode, l.Source)).Select(g => (g.Key.ItemId, g.Key.RecipeId, g.Key.Hq, g.Key.Mode, g.Key.Source, g.Sum(l => l.Quantity)))
                .OrderBy(x => x.ItemId).ThenBy(x => x.RecipeId).ThenBy(x => x.Hq).ThenBy(x => x.Mode).ThenBy(x => x.Source);
        return Key(a).SequenceEqual(Key(b));
    }
}
