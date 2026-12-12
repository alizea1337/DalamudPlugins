using System;

namespace Provenance.Core.Logic.Tour;

/// <summary>The bird banks at each side of the window, then slows above the P.
/// X is in window widths, Y in logo heights, both relative to the centre of the mark.</summary>
public readonly record struct WelcomeFlight(float X, float Y, float Facing, float Wing, float Depth, float Bird, float Logo)
{
    public const double Landing = 5.2;
    private static readonly WelcomeFlight Landed = new(0, -.12f, 1, 1, 1, 0, 1);

    public static WelcomeFlight At(double seconds, bool reduceMotion)
    {
        if (reduceMotion || seconds >= Landing) return Landed;
        var t = (float)Math.Max(0, seconds);
        // Keep speed through both turns. Brake only on the last approach.
        var remaining = (float)Landing - t;
        var travel = remaining < 1 ? 4.7f - .5f * remaining * remaining : t;
        var angle = travel * (2.5f * MathF.PI / 4.7f);
        var facing = MathF.Sin(angle);
        var approach = Smooth(1 - remaining);
        var logo = Smooth(1 - remaining / .42f);
        var wing = MathF.Sin(11 * t + .7f * MathF.Sin(t * 3));
        return new(-.38f * MathF.Cos(angle) * (1 - approach),
            -.08f - .19f * MathF.Sin(2 * angle) - .04f * approach,
            Math.Clamp(facing * 3, -1, 1), wing + (1 - wing) * approach,
            .78f + .22f * facing, Smooth(t / .55f) * (1 - logo), logo);
    }

    private static float Smooth(float value)
    {
        var t = Math.Clamp(value, 0, 1);
        return t * t * (3 - 2 * t);
    }
}
