using System.Numerics;

namespace Provenance.Modules.Sightseeing.Logic;

/// <summary>
/// Whether a tour is stuck where it stands: vistas that fail one after another without the character getting anywhere (a blocked
/// take-off) end the tour, rather than skipping every vista left in a moment each.
/// </summary>
internal sealed class TourStall
{
    /// <summary>Failed vistas in a row, all from the same spot, that end the tour.</summary>
    public const int Limit = 2;

    /// <summary>The character got this far from where a vista's trip started: it moved.</summary>
    private const float Moved = 3f;

    private int count;

    /// <summary>
    /// One vista's end: from where its trip set out to where the character is now. True when this makes <see cref="Limit"/> failures
    /// in a row without moving.
    /// </summary>
    public bool Ended(Vector3 from, uint fromZone, Vector3 at, uint atZone, bool problem)
    {
        if (!problem || atZone != fromZone || Vector3.Distance(from, at) > Moved)
        {
            count = 0;
            return false;
        }
        return ++count >= Limit;
    }

    public void Reset() => count = 0;
}
