using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Orders;

/// <summary>What an order line's amount means.</summary>
public enum OrderMode
{
    /// <summary>Make this many on top of what you already hold (the original behaviour, and the default).</summary>
    MakeMore = 0,
    /// <summary>End up holding this many in total: what you already hold is taken off first.</summary>
    RestockTo = 1,
}

/// <summary>One finished item the order should produce.</summary>
[Serializable]
public sealed class OrderLine
{
    public uint ItemId { get; set; }
    public int Quantity { get; set; }
    /// <summary>A specific recipe (from a Teamcraft import string); 0 lets the planner choose.</summary>
    public uint RecipeId { get; set; }
    /// <summary>Craft it in high quality (only matters for crafted items that can be HQ).</summary>
    public bool Hq { get; set; } = true;
    /// <summary>Progress each character has already made on this timed gathering order.</summary>
    public Dictionary<ulong, int>? TimedGathered { get; set; }
    /// <summary>Whether <see cref="Quantity"/> is extra to make or the total to hold. Saved files without it make more.</summary>
    public OrderMode Mode { get; set; } = OrderMode.MakeMore;

    /// <summary>Keeps the file as before for the default mode (picked up by the JSON writer).</summary>
    public bool ShouldSerializeMode() => Mode != OrderMode.MakeMore;

    /// <summary>What a bug report or run log adds after the line's text so a replay keeps the mode: empty for make more.</summary>
    public string ModeNote() => Mode == OrderMode.RestockTo ? ", restock to" : "";

    public OrderLine() { }

    public OrderLine(uint itemId, int quantity, uint recipeId = 0, bool hq = true, OrderMode mode = OrderMode.MakeMore)
    {
        ItemId = itemId;
        Quantity = quantity;
        RecipeId = recipeId;
        Hq = hq;
        Mode = mode;
    }
}

/// <summary>What the user wants made. v1 keeps one active order.</summary>
[Serializable]
public sealed class Order
{
    public string Name { get; set; } = "New order";
    public List<OrderLine> Lines { get; set; } = new();

    public bool IsEmpty => Lines.Count == 0 || Lines.All(l => l.Quantity <= 0);

    /// <summary>Adds to an existing line for the same item, recipe and quality, or appends a new one.</summary>
    public void Add(uint itemId, int quantity, uint recipeId = 0, bool hq = true, OrderMode mode = OrderMode.MakeMore)
    {
        if (quantity <= 0) return;
        var existing = Lines.FirstOrDefault(l => l.ItemId == itemId && l.RecipeId == recipeId && l.Hq == hq && l.Mode == mode);
        if (existing != null) existing.Quantity += quantity;
        else Lines.Add(new OrderLine(itemId, quantity, recipeId, hq, mode));
    }

    public void Merge(IEnumerable<OrderLine> lines)
    {
        foreach (var l in lines) Add(l.ItemId, l.Quantity, l.RecipeId, l.Hq, l.Mode);
    }
}
