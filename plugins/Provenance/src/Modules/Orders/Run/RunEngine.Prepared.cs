using Provenance.Core.Logic.Planning;

namespace Provenance.Modules.Orders.Run;

internal sealed partial class RunEngine
{
    public StockGains? PreparedGains()
    {
        if (hosted || !Active || stockAtRunStart is not { } start || plans.StockEverywhere(start.Saddlebag) is not { } now)
            return null;
        return start.Gains(now);
    }
}
