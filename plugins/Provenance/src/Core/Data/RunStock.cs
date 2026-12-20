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

    public StockGains Gains(RunStock? now) => new(All, Hq, now?.All, now?.Hq, Retainers, now?.Retainers, Exchanged);
}
