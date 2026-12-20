using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Provenance.Core.Logic.Fishing;

/// <summary>
/// Which fishing hole the player casts at. The game's cast line names the place ("You cast your line at …"), and a place
/// name can belong to several holes (the Diadem, Cosmic Exploration), so: the hole of that name in this zone; with several,
/// the one with the nearest recorded place to stand (else the lowest id); a name that only one hole in the data has
/// counts wherever it is. With no cast line seen (the plugin loaded with the line out), the hole with the nearest
/// recorded place to stand in this zone, within <see cref="Reach"/>. Spearfishing spots never count. Pure.
/// </summary>
public static class FishTimerSpot
{
    /// <summary>Without a cast line, a recorded place to stand at most this far away (yalms) names the hole.</summary>
    public const float Reach = 40f;

    /// <param name="named">The holes whose place name the cast line gave (empty when none was seen).</param>
    /// <param name="zone">The holes in the current zone (for the fallback by position).</param>
    public static FishingSpotInfo? Pick(IReadOnlyList<FishingSpotInfo> named, IReadOnlyList<FishingSpotInfo> zone, uint territory, Vector3? me)
    {
        var rod = named.Where(s => !s.Spear).ToList();
        if (rod.Count > 0)
        {
            var here = rod.Where(s => s.TerritoryId == territory).ToList();
            if (here.Count == 1) return here[0];
            if (here.Count > 1)
                return me is { } at ? here.OrderBy(s => Nearest(s, at)).ThenBy(s => s.Id).First() : here.OrderBy(s => s.Id).First();
            return rod.Count == 1 ? rod[0] : null;
        }
        if (me is not { } pos) return null;
        return zone.Where(s => !s.Spear && s.TerritoryId == territory && Nearest(s, pos) <= Reach)
            .OrderBy(s => Nearest(s, pos)).ThenBy(s => s.Id).FirstOrDefault();
    }

    private static float Nearest(FishingSpotInfo spot, Vector3 at)
    {
        var best = float.MaxValue;
        foreach (var (x, y, z, _) in spot.Stands)
            best = System.MathF.Min(best, Vector3.Distance(at, new Vector3(x, y, z)));
        return best;
    }
}
