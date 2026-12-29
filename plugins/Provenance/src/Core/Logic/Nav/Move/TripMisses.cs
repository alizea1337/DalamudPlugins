namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// The ledges missed on one trip as its activity asked for it. Travel asks again for the same goal as often as it needs to, each time a
/// new <see cref="Trip"/>: all of them share this, so no new ask starts the count again.
/// </summary>
public sealed class TripMisses
{
    /// <summary>The trip ends with this many misses.</summary>
    internal const int Most = 3;

    public int Seen { get; private set; }

    internal bool TooMany => Seen >= Most;

    internal void Miss() => Seen++;
}
