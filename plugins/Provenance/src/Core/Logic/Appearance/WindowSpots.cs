using System.Numerics;

namespace Provenance.Core.Logic.Appearance;

/// <summary>Where the full window and the compact card each sit on the screen, kept apart.</summary>
/// <param name="Full">Where the full window was last seen; null until known.</param>
/// <param name="Compact">Where the compact card was last seen; null until known.</param>
public readonly record struct WindowSpots(Vector2? Full, Vector2? Compact)
{
    /// <summary>
    /// Whether a remembered spot can be used on this screen: at least <paramref name="margin"/> of the window's top
    /// left corner area lies inside the screen (<paramref name="screenMin"/> to <paramref name="screenMax"/>), so its
    /// top bar can be grabbed. A screen that changed since (a monitor unplugged, another resolution) fails it.
    /// </summary>
    public static bool OnScreen(Vector2 spot, Vector2 screenMin, Vector2 screenMax, float margin)
        => spot.X >= screenMin.X - margin && spot.Y >= screenMin.Y && spot.X <= screenMax.X - margin && spot.Y <= screenMax.Y - margin;

    /// <summary>
    /// Switching between the two: the spot the window is leaving is remembered (<paramref name="here"/>, the window's
    /// position this moment, if measured), and the spot to put it at is the other mode's own, if it has one; null
    /// leaves the window where it is (the first switch opens the card where the full window was, and the other way).
    /// </summary>
    public (WindowSpots Spots, Vector2? MoveTo) Switch(bool toCompact, Vector2? here)
        => toCompact
            ? (this with { Full = here ?? Full }, Compact)
            : (this with { Compact = here ?? Compact }, Full);
}
