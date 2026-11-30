using System;

namespace Provenance.Core.Logic.Fishing;

internal enum BaitSupply { Missing, Held, Vendor, Exchange }

internal static class BaitChoice
{
    /// <summary>Use the known tackle whenever it can be obtained. A zero substitute requires that exact bait.</summary>
    public static (uint Item, BaitSupply Supply) Find(uint bait, uint substitute, Func<uint, bool> held,
        Func<uint, bool> sold, Func<uint, bool> exchanged)
    {
        if (held(bait)) return (bait, BaitSupply.Held);
        if (sold(bait)) return (bait, BaitSupply.Vendor);
        if (exchanged(bait)) return (bait, BaitSupply.Exchange);
        if (substitute != 0 && substitute != bait)
        {
            if (held(substitute)) return (substitute, BaitSupply.Held);
            if (sold(substitute)) return (substitute, BaitSupply.Vendor);
        }
        return (bait, BaitSupply.Missing);
    }
}
