using System.Collections.Generic;
using Provenance.Core.Data;
using Provenance.Core.Logic.Planning;

namespace Provenance.Modules.Orders.Run;

internal sealed partial class RunEngine
{
    /// <summary>What was in the Armoury Chest and worn when the run began (null: resumed from a checkpoint, not known).</summary>
    private Dictionary<(uint Item, bool Hq), int>? gearAtRunStart;
    private ulong startedBy;
    private Dictionary<uint, long> openAtRunStart = [];

    /// <summary>What the run gained with gear in the Armoury Chest and worn counted too: new gear goes there, and the plan's stock leaves it out.</summary>
    private StockGains? GainsWithGear()
    {
        if (gearAtRunStart == null) return PreparedGains();
        if (hosted || !Active || stockAtRunStart is not { } start || plans.StockEverywhere(start.Saddlebag) is not { } now) return null;
        return With(start, gearAtRunStart).Gains(With(now, Stock.Gear()));

        static RunStock With(RunStock stock, Dictionary<(uint Item, bool Hq), int> gear)
        {
            var all = new Dictionary<uint, int>(stock.All);
            var hq = new Dictionary<uint, int>(stock.Hq);
            foreach (var ((item, high), n) in gear)
            {
                var counts = high ? hq : all;
                counts[item] = counts.GetValueOrDefault(item) + n;
            }
            return stock with { All = all, Hq = hq };
        }
    }

    public StockGains? PreparedGains()
    {
        if (hosted || !Active || stockAtRunStart is not { } start || plans.StockEverywhere(start.Saddlebag) is not { } now)
            return null;
        return start.Gains(now);
    }
}
