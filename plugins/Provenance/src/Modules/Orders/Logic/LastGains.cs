using Provenance.Core.Logic.Planning;

namespace Provenance.Modules.Orders.Logic;

/// <summary>
/// The last gains a run could read. The bags can't be read in a loading screen or with the saddlebag half loaded, and a run that ends
/// then would otherwise forget what it had finished, and the next start would make or buy it again.
/// </summary>
internal sealed class LastGains
{
    private StockGains? last;

    /// <summary>A look at the bags; null when they couldn't be read, which leaves the look before it.</summary>
    public void Look(StockGains? now) => last = now ?? last;

    /// <summary>A new run, or something is being used up or handed in: what was read before it could be too much.</summary>
    public void Forget() => last = null;

    /// <summary>What the run ends with: <paramref name="now"/> when the bags can be read, otherwise the last look. Null: never read.</summary>
    public StockGains? AtEnd(StockGains? now) => now ?? last;
}
