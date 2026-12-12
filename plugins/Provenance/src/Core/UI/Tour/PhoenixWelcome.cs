using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Provenance.Core.Logic.Tour;
using Provenance.Core.UI.Theme;

namespace Provenance.Core.UI.Tour;

/// <summary>One flight inside the clipped welcome panel. The fixed colours belong to the logo.</summary>
internal static class PhoenixWelcome
{
    private static readonly Vector4 Flame = Palette.Hex(0xFF570F);
    private static readonly Vector4 Amber = Palette.Hex(0xFFBC28);
    private static readonly Vector4 Sun = Palette.Hex(0xFFF2AA);
    private static readonly Vector4 Red = Palette.Hex(0xD91B23);

    private static uint Ink(Vector4 c, float a) => Palette.U32(Palette.WithAlpha(c, a));

    public static void Draw(ImDrawListPtr dl, Vector2 pos, Vector2 window, Vector2 centre, float size, double seconds, bool reduce)
    {
        var pose = WelcomeFlight.At(seconds, reduce);
        Sky(dl, pos, window, centre, size, seconds, reduce);
        if (pose.Logo < 1)
        {
            Letter(dl, centre, size, 1 - pose.Logo);
            var extent = new Vector2(window.X, size);
            var bird = centre + extent * new Vector2(pose.X, pose.Y);
            Trail(dl, centre, extent, seconds, pose.Bird);
            Fly(dl, bird, MathF.Min(size, window.X * .22f) * pose.Depth, pose, (float)seconds);
        }
        // Until the artwork's texture has loaded, the gold letter stands in for it.
        if (pose.Logo > 0 && !PhoenixLogo.Draw(dl, centre, size, pose.Logo)) Letter(dl, centre, size, pose.Logo);
        if (reduce) return;

        var after = seconds - WelcomeFlight.Landing;
        if (after >= 0 && after < 1.2) TourEffects.GoldSweep(dl, centre, size, after);
        if (after is > -.25 and < 1.25)
        {
            var t = (float)((after + .25) / 1.5);
            var a = MathF.Sin(t * MathF.PI) * (1 - t);
            for (var i = 0; i < 32; ++i)
            {
                var angle = i * 2.4f;
                var dir = new Vector2(MathF.Cos(angle), .56f * MathF.Sin(angle));
                var tip = centre + size * dir * (.2f + (.65f + .08f * (i % 5)) * t * (2 - t));
                dl.AddLine(tip - dir * (size * .08f * (1 - t)), tip, Ink(Amber, a), Ui.S);
                dl.AddCircleFilled(tip, Ui.S * (1 + i % 3 * .5f), Ink(Sun, a), 8);
            }
        }
    }

    private static void Sky(ImDrawListPtr dl, Vector2 pos, Vector2 window, Vector2 centre, float size, double seconds, bool reduce)
    {
        var time = reduce ? 0 : (float)(seconds % (Math.PI * 20));
        var pulse = reduce ? 0 : MathF.Max(0, 1 - MathF.Abs((float)seconds - (float)WelcomeFlight.Landing));
        TourEffects.SoftLight(dl, centre, size * (1.05f + .38f * pulse), Flame, .23f + .22f * pulse);
        // Banks of warm light on the sides leave the centre clear for the copy.
        for (var side = -1; side <= 1; side += 2)
        {
            var edge = new Vector2(centre.X + side * window.X * .49f, centre.Y);
            var sway = MathF.Sin(time * .6f + side);
            TourEffects.SoftLight(dl, edge + new Vector2(0, size * (.5f + .32f * sway)), size * 1.6f, Red, .2f);
            for (var i = 0; i < 9; i++)
            {
                var k = i / 8f;
                var drift = MathF.Sin(time * .4f + side + k);
                var from = edge + new Vector2(side * window.X * .05f, window.Y * (.75f - .35f * k));
                var bend = edge + new Vector2(-side * window.X * (.14f + .06f * drift), size * (.4f - k));
                var crest = centre + new Vector2(side * window.X * (.33f + .1f * k), size * (.32f * sway - .65f));
                var end = centre + new Vector2(-side * size * .18f, size * (.04f - k * .22f));
                var previous = from;
                for (var j = 1; j <= 32; ++j)
                {
                    var t = j / 32f;
                    var u = 1 - t;
                    var next = u * u * u * from + 3 * u * u * t * bend + 3 * u * t * t * crest + t * t * t * end;
                    var fade = MathF.Max(0, MathF.Sin(t * MathF.PI));
                    var light = .65f + .35f * MathF.Cos(time * 2 - t * 9 + k);
                    var colour = Ink(i % 3 == 0 ? Amber : Flame, (.08f + .10f * k) * fade * light);
                    dl.AddLine(previous, next, colour, Ui.S * (1 + 2 * k));
                    previous = next;
                }
            }
        }
        for (var i = 0; i < 64; i++)
        {
            var (x, y, a) = TourMotion.Mote(i, seconds, reduce);
            var rise = (float)((i * .618 + (reduce ? 0 : seconds * (.04 + .017 * (i % 5)))) % 1);
            var p = pos + window * new Vector2(i % 2 == 0 ? x * .35f : 1 - x * .35f, 1 - rise);
            var r = (.55f + y * 1.7f) * Ui.S;
            var alpha = a * MathF.Sin(MathF.PI * rise) * (reduce ? .32f : .76f);
            dl.AddCircleFilled(p, r * 2.8f, Ink(Flame, alpha * .16f), 8);
            dl.AddCircleFilled(p, r, Ink(i % 3 == 0 ? Sun : Amber, alpha), 8);
        }
    }

    // Match the position of the gold stem, bowl and swash in the transparent artwork.
    private static void Letter(ImDrawListPtr dl, Vector2 centre, float size, float alpha)
    {
        Vector2 At(float x, float y) => centre + size * new Vector2(x, y);
        var gold = Ink(Amber, alpha);
        dl.AddRectFilled(At(.02f, -.056f), At(.10f, .36f), gold);
        dl.AddBezierCubic(At(.015f, -.055f), At(.39f, -.145f), At(.42f, .125f), At(.09f, .15f), gold, size * .055f);
        dl.AddBezierCubic(At(-.15f, .29f), At(-.19f, .20f), At(.025f, .17f), At(.1f, .15f), Ink(Sun, alpha), size * .02f);
        dl.AddTriangleFilled(At(-.055f, .37f), At(.17f, .37f), At(.06f, .30f), gold);
        dl.AddLine(At(.025f, -.04f), At(.025f, .34f), Ink(Sun, .85f * alpha), size * .007f);
    }

    private static void Trail(ImDrawListPtr dl, Vector2 centre, Vector2 extent, double seconds, float alpha)
    {
        var previous = centre;
        for (var i = 0; i <= 30; i++)
        {
            var t = i / 30f;
            var past = WelcomeFlight.At(seconds - t * .8, false);
            var point = centre + extent * new Vector2(past.X, past.Y);
            if (i > 0)
            {
                var a = alpha * past.Bird * (1 - t);
                dl.AddLine(previous, point, Ink(Flame, .24f * a), extent.Y * .075f * (1 - t));
                dl.AddLine(previous, point, Ink(Amber, .8f * a), extent.Y * .015f * (1 - t));
                var ember = point + extent.Y * t * new Vector2(MathF.Sin(i * 35), MathF.Cos(i * 13)) * .15f;
                dl.AddCircleFilled(ember, 1.6f * Ui.S, Ink(Sun, a), 8);
            }
            previous = point;
        }
    }

    private static void Fly(ImDrawListPtr dl, Vector2 at, float size, WelcomeFlight pose, float seconds)
    {
        if (pose.Bird <= 0) return;
        var face = pose.Facing;
        var flap = pose.Wing;
        var a = pose.Bird;
        Vector2 At(float x, float y) => at + new Vector2(x, y) * size;
        TourEffects.SoftLight(dl, at, size * .38f, Flame, a * .38f);

        // A feather is a curved, tapering ribbon. Turn the wings outwards when seen head-on.
        void Feather(Vector2 root, Vector2 bend, Vector2 tip, float width, Vector4 colour)
        {
            var ink = Ink(colour, a);
            var left = root;
            var right = root;
            for (var j = 1; j <= 10; j++)
            {
                var t = j / 10f;
                var p = Vector2.Lerp(root, bend, t);
                var q = Vector2.Lerp(bend, tip, t);
                var mid = Vector2.Lerp(p, q, t);
                var offset = new Vector2(p.Y - q.Y, q.X - p.X);
                offset *= size * width * (1 - t) * (t + .2f) / Math.Max(.001f, offset.Length());
                if (j > 1) dl.AddTriangleFilled(left, right, mid - offset, ink);
                if (j < 10) dl.AddTriangleFilled(left, mid - offset, mid + offset, ink);
                left = mid + offset;
                right = mid - offset;
            }
        }

        for (var i = -2; i <= 2; i++)
        {
            var wave = .065f * MathF.Sin(6 * seconds + i);
            Feather(at, At(-face * .23f, .16f + wave),
                At(-face * (.55f - .04f * Math.Abs(i)), .13f + i * .075f - wave), .075f, i == 0 ? Amber : Flame);
        }
        for (var side = -1; side <= 1; side += 2)
        {
            var bank = side * (1 - MathF.Abs(face));
            var lift = .28f * flap + (side < 0 ? .12f : -.035f);
            for (var i = 0; i < 6; i++)
            {
                var k = i / 5f;
                var tip = At(-face * (.36f - .32f * k) + bank * (.32f + k * .16f),
                    -lift * (.7f + .55f * k) + .09f - .095f * k);
                var elbow = At(face * (.02f - .24f * (1 - k)) + bank * .22f, -.18f - .07f * flap);
                Feather(at, elbow, tip, .125f, Vector4.Lerp(Red, side < 0 ? Flame : Amber, k));
            }
        }
        var head = At(face * .2f, -.11f);
        Feather(At(-face * .16f, .06f), At(face * .09f, .065f), head, .15f, Flame);
        dl.AddBezierCubic(at, At(face * .125f, .025f), At(face * .08f, -.12f), head, Ink(Amber, a), size * .045f);
        Feather(head, At(face * .11f, -.07f), At(-face * .055f, -.19f), .042f, Flame);
        Feather(head, At(face * .09f, -.08f), At(-face * .025f, -.135f), .036f, Red);
        dl.AddCircleFilled(head, .039f * size, Ink(Amber, a), 14);
        dl.AddTriangleFilled(head + size * new Vector2(0, -.031f), At(face * .276f, -.09f),
            head + size * new Vector2(0, .018f), Ink(Sun, a));
        dl.AddCircleFilled(head + size * new Vector2(face * .012f, -.009f), .008f * size, Ink(Red, a), 8);
    }
}
