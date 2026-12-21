namespace TableUI.Logic;

/// <summary>One frame of the advice highlight: how far the outline still sits outside its target, how opaque it is,
/// the breathing ring around it, and how far the pointer above it has bobbed.</summary>
public readonly record struct GlowFrame(float Inset, float Alpha, float RingOffset, float RingAlpha, float Bob);

/// <summary>
/// The advice highlight's motion, by time since the advice appeared: the outline closes in on the tile and fades in
/// (an answer to the new advice), then a soft ring breathes outward and the pointer bobs gently so the eye finds the
/// tile on a busy table. Without motion it is shown at once and stands still.
/// </summary>
public static class Glow
{
    public const float EnterMs = 280, PulseMs = 1600, BobMs = 1200;
    /// <summary>How far outside the target the outline starts, and how far the ring travels.</summary>
    public const float EnterInset = 14, RingReach = 10, BobReach = 3;
    private const float RingStart = 0.55f;

    public static GlowFrame At(double ms, bool motion)
    {
        if (!motion) return new GlowFrame(0, 1, 0, 0, 0);
        if (ms < EnterMs)
        {
            var t = (float)Math.Clamp(ms / EnterMs, 0, 1);
            var eased = 1 - MathF.Pow(1 - t, 3);
            return new GlowFrame(EnterInset * (1 - eased), eased, 0, 0, 0);
        }
        var settled = ms - EnterMs;
        var phase = (float)(settled % PulseMs / PulseMs);
        var bob = BobReach * (0.5f - 0.5f * MathF.Cos((float)(settled % BobMs / BobMs) * 2 * MathF.PI));
        return new GlowFrame(0, 1, RingReach * phase, RingStart * (1 - phase), bob);
    }
}

/// <summary>When the highlighted target appeared: the entrance plays again only when it moves or comes back.</summary>
public sealed class Spotlight
{
    private const float Moved = 4;
    private float x, y, w, h;
    private long since = -1;

    /// <summary>Milliseconds since this target (by its place and size) was first shown.</summary>
    public double Age(float x, float y, float w, float h, long now)
    {
        if (since < 0 || MathF.Abs(x - this.x) > Moved || MathF.Abs(y - this.y) > Moved || MathF.Abs(w - this.w) > Moved || MathF.Abs(h - this.h) > Moved)
        {
            (this.x, this.y, this.w, this.h, since) = (x, y, w, h, now);
        }
        return now - since;
    }

    /// <summary>Nothing is highlighted any more.</summary>
    public void Hide() => since = -1;
}
