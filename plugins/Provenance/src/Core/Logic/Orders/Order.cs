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

/// <summary>Which way the player prefers an order line's item to be got (its own sourcing only, not its materials').</summary>
public enum SourcePreference
{
    /// <summary>The planner chooses (the original behaviour, and the default).</summary>
    Auto = 0,
    Gather = 1,
    Buy = 2,
    Craft = 3,
    /// <summary>Farmed from monsters (Browse's monster drop rows add their lines with it).</summary>
    Hunt = 4,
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

    /// <summary>The way to get this item the player asked for; used when it is possible. Saved files without it are automatic.</summary>
    public SourcePreference Source { get; set; } = SourcePreference.Auto;

    public bool ShouldSerializeSource() => Source != SourcePreference.Auto;

    /// <summary>What a bug report adds after the line's text so a replay keeps the preference: empty for automatic.</summary>
    public string SourceNote() => Source switch
    {
        SourcePreference.Gather => ", prefer gather",
        SourcePreference.Buy => ", prefer buy",
        SourcePreference.Craft => ", prefer craft",
        SourcePreference.Hunt => ", prefer hunt",
        _ => "",
    };

    /// <summary>A run made all of it: it stays on the order, and no run makes it again until <see cref="MakeAgain"/>.</summary>
    public bool Done { get; set; }
    public bool ShouldSerializeDone() => Done;

    /// <summary>Still to be made.</summary>
    public bool Open => Quantity > 0 && !Done;
    public bool ShouldSerializeOpen() => false;

    public void MakeAgain()
    {
        Done = false;
        TimedGathered = null;
    }

    public OrderLine() { }

    public OrderLine(uint itemId, int quantity, uint recipeId = 0, bool hq = true, OrderMode mode = OrderMode.MakeMore, SourcePreference source = SourcePreference.Auto)
    {
        ItemId = itemId;
        Quantity = quantity;
        RecipeId = recipeId;
        Hq = hq;
        Mode = mode;
        Source = source;
    }
}

/// <summary>What the user wants made. v1 keeps one active order.</summary>
[Serializable]
public sealed class Order
{
    public string Name { get; set; } = "New order";
    /// <summary>Links a combined order to its source requests, independently of the editable title.</summary>
    public string? PreparationId { get; set; }
    public bool ShouldSerializePreparationId() => PreparationId != null;
    public List<OrderLine> Lines { get; set; } = new();

    public bool IsEmpty => Lines.Count == 0 || Lines.All(l => l.Quantity <= 0);

    /// <summary>The order has items and every one of them is done.</summary>
    public bool AllDone => !IsEmpty && !Lines.Any(l => l.Open);
    public bool ShouldSerializeAllDone() => false;

    /// <summary>How many of each item are still to be made.</summary>
    public Dictionary<uint, long> OpenAmounts() => Lines.Where(l => l.Open).GroupBy(l => l.ItemId).ToDictionary(g => g.Key, g => g.Sum(l => (long)l.Quantity));

    public bool Wants(uint itemId) => Lines.Any(l => l.ItemId == itemId && l.Open);

    /// <summary>How much of what is ordered the copies worn or in the Armoury Chest cover. No recipe takes them from there, so any more don't count.</summary>
    public int CoveredByGear(uint itemId, int there, bool hq = false)
        => (int)Math.Min(there, Lines.Where(l => l.Open && l.ItemId == itemId && (l.Hq || !hq)).Sum(l => (long)l.Quantity));

    /// <summary>
    /// Marks what a run made as done; true when something new was marked. Restock lines go by what is held and never are.
    /// </summary>
    /// <param name="complete">The run finished the whole order; otherwise only items it gained in full count.</param>
    /// <param name="gained">What the run gained of an item. Its lines are done together, as the gain doesn't say whose it is.</param>
    /// <param name="needed">All the order needs of an item: one that also goes into another item is done only when there is enough for both.</param>
    /// <param name="planned">What was still to be made of each item when the run began: a line added or raised since goes by the gain, finished run or not.</param>
    /// <param name="missed">What the run couldn't get: it stays open, finished run or not.</param>
    /// <param name="replan">Plans again without the lines just marked: what went into them no longer counts as needed of the others.</param>
    public bool MarkDone(bool complete, Func<uint, int>? gained = null, Func<uint, int>? needed = null, IReadOnlyDictionary<uint, long>? planned = null,
        Action? replan = null, Func<uint, bool>? missed = null)
    {
        var changed = false;
        while (MarkOnce(complete, gained, needed, planned, missed))
        {
            changed = true;
            if (replan == null || !Lines.Any(l => l.Open && l.Mode == OrderMode.MakeMore)) break;
            replan();
        }
        return changed;
    }

    private bool MarkOnce(bool complete, Func<uint, int>? gained, Func<uint, int>? needed, IReadOnlyDictionary<uint, long>? planned, Func<uint, bool>? missed)
    {
        var changed = false;
        foreach (var item in Lines.Where(l => l.Open).GroupBy(l => l.ItemId).ToList())
        {
            // Timed gathering keeps its own progress per character, which already stops it from being gathered twice.
            var asPlanned = planned == null || planned.GetValueOrDefault(item.Key) >= item.Sum(l => (long)l.Quantity);
            if (!(complete && asPlanned && missed?.Invoke(item.Key) != true) && (gained == null || item.Any(l => l.Mode == OrderMode.RestockTo || l.TimedGathered is { Count: > 0 })
                || gained(item.Key) < Math.Max(item.Sum(l => (long)l.Quantity), needed?.Invoke(item.Key) ?? 0))) continue;
            foreach (var line in item.Where(l => l.Mode == OrderMode.MakeMore)) line.Done = changed = true;
        }
        return changed;
    }

    /// <summary>Adds to an existing line for the same item, recipe and quality (one that is done starts over with this amount), or appends a new one.</summary>
    public void Add(uint itemId, int quantity, uint recipeId = 0, bool hq = true, OrderMode mode = OrderMode.MakeMore, SourcePreference source = SourcePreference.Auto)
    {
        if (quantity <= 0) return;
        var existing = Lines.FirstOrDefault(l => l.ItemId == itemId && l.RecipeId == recipeId && l.Hq == hq && l.Mode == mode && l.Source == source);
        if (existing is { Done: true })
        {
            existing.MakeAgain();
            existing.Quantity = quantity;
        }
        else if (existing != null) existing.Quantity += quantity;
        else Lines.Add(new OrderLine(itemId, quantity, recipeId, hq, mode, source));
    }

    public void Merge(IEnumerable<OrderLine> lines)
    {
        foreach (var l in lines) Add(l.ItemId, l.Quantity, l.RecipeId, l.Hq, l.Mode, l.Source);
    }
}
