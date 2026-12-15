using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Levequests.Logic;

/// <summary>The order the band mode and levelling take leves in: most experience per allowance first, then lower level.</summary>
internal static class LeveChoice
{
    public static List<LeveInfo> ByExperience(IEnumerable<LeveInfo> leves)
        => leves.OrderByDescending(l => (double)l.Exp * l.Sets / l.AllowanceCost).ThenBy(l => l.Level).ThenBy(l => l.Id).ToList();
}
