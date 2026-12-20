using System.Collections.Generic;
using Provenance.Core.Logic.Planning;

namespace Provenance.Core.Data;

/// <summary>
/// Everything owned at one moment as far as can be seen, whatever the stock settings (<see cref="Stock.Everywhere"/>):
/// all, high quality, the retainers' part (where quality isn't known), and whether the saddlebag was counted.
/// </summary>
internal sealed record RunStock(IReadOnlyDictionary<uint, int> All, IReadOnlyDictionary<uint, int> Hq,
    IReadOnlyDictionary<uint, int> Retainers, bool Saddlebag)
{
    public Dictionary<uint, int> Exchanged { get; init; } = new();
    /// <summary>Each remembered retainer's items when this was taken.</summary>
    public IReadOnlyDictionary<ulong, IReadOnlyDictionary<uint, int>> ByRetainer { get; init; } =
        new Dictionary<ulong, IReadOnlyDictionary<uint, int>>();
    /// <summary>The retainers known when the run began: items put in them still count. Null: not known.</summary>
    public IReadOnlyCollection<ulong>? KnownRetainers { get; init; }

    public StockGains Gains(RunStock? now) => new(All, Hq, now?.All, now?.Hq, Retainers, now?.Retainers, Exchanged,
        KnownRetainers == null || now == null ? null : StockGains.FirstSeen(now.ByRetainer, KnownRetainers));
}
