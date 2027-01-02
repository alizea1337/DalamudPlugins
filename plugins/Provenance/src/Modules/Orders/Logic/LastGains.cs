using System;
using Provenance.Core.Logic.Planning;

namespace Provenance.Modules.Orders.Logic;

/// <summary>
/// The last gains a run could read. The bags can't be read in a loading screen or with the saddlebag half loaded, and a run that ends
/// then would otherwise forget what it had finished, and the next start would make or buy it again.
/// </summary>
internal sealed class LastGains
{
    private StockGains? whole;
    private StockGains? bags;

    /// <summary>A look at what the run has gained. Null for both when nothing could be read, which leaves the look before it.</summary>
    /// <param name="whole">Everything the run counts.</param>
    /// <param name="bags">Without the saddlebag, when its pages have gone again: what was in it at the start hides as much of what was made.</param>
    public void Look(StockGains? whole, StockGains? bags = null)
        => (this.whole, this.bags) = whole != null ? (whole, null) : (this.whole, bags ?? this.bags);

    /// <summary>A new run, or something is being used up or handed in: what was read before it could be too much.</summary>
    public void Forget() => whole = bags = null;

    /// <summary>
    /// How many of an item the run is known to have made or bought, 0 when it never could look. Neither look says too much, as both are
    /// dropped when something is used up, so the higher one holds.
    /// </summary>
    public int Of(uint item, bool hqOnly) => Math.Max(whole?.Of(item, hqOnly) ?? 0, bags?.Of(item, hqOnly) ?? 0);
}
