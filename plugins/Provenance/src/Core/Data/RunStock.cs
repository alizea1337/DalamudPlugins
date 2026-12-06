using System.Collections.Generic;

namespace Provenance.Core.Data;

/// <summary>
/// Everything owned at one moment as far as can be seen, whatever the stock settings (<see cref="Stock.Everywhere"/>):
/// all and high quality, and whether the saddlebag was counted.
/// </summary>
internal sealed record RunStock(IReadOnlyDictionary<uint, int> All, IReadOnlyDictionary<uint, int> Hq, bool Saddlebag);
