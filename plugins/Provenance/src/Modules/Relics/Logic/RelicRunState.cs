using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Inventory;

namespace Provenance.Modules.Relics.Logic;

/// <summary>Owned by exactly one character. No pointers, rendered dialogue or player names survive a frame.</summary>
public sealed class RelicRunState
{
    public uint Job { get; set; }
    public uint Quest { get; set; }
    public uint Previous { get; set; }
    public uint Tool { get; set; }
    public int Gearset { get; set; } = -1;
    public uint GearsetTool { get; set; }
    public RelicPending? Pending { get; set; }
    public bool Delivered { get; set; }
    public int Converted { get; set; }
    public string? Stopped { get; set; }
    public List<RelicHold> Items { get; set; } = [];
    public Dictionary<uint, List<int>> AcceptedRatings { get; set; } = new();
    public Dictionary<uint, List<int>> KeptRatings { get; set; } = new();
    public int? RetriesLeft { get; set; }

    internal bool StillNeeds(ItemReservation entry) => !Delivered && Items.Any(item => item.Matches(entry));
    internal bool Approved(RelicQuality low) => low.CanAccept && AcceptedRatings.TryGetValue(low.Item, out var ratings)
        && ratings.Contains(low.Rating);

    internal bool Accept(RelicQuality low)
    {
        if (Pending != null || !low.CanAccept || Approved(low)) return false;
        if (!AcceptedRatings.TryGetValue(low.Item, out var ratings)) AcceptedRatings[low.Item] = ratings = [];
        ratings.Add(low.Rating);
        return true;
    }

    internal bool Keeping(RelicQuality low) => !low.CanAccept && KeptRatings.TryGetValue(low.Item, out var ratings)
        && ratings.Contains(low.Rating);

    internal bool Retry(int budget, RelicQuality? low = null)
    {
        if (Pending != null) return false;
        RetriesLeft ??= Math.Clamp(budget, 0, 100);
        if (RetriesLeft <= 0) return false;
        if (low is { CanAccept: false } && !Keeping(low))
        {
            if (!KeptRatings.TryGetValue(low.Item, out var ratings)) KeptRatings[low.Item] = ratings = [];
            ratings.Add(low.Rating);
        }
        RetriesLeft--;
        return true;
    }
}
