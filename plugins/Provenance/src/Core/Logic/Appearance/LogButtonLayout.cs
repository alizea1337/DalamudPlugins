using System;
using System.Drawing;
using System.Numerics;

namespace Provenance.Core.Logic.Appearance;

/// <summary>Places shortcuts in game pixels. An empty rectangle means no safe place to click.</summary>
internal static class LogButtonLayout
{
    public static RectangleF ForLog(LogButtonTarget target, RectangleF area, Vector2 size, float gap,
        ReadOnlySpan<RectangleF> occupied = default, float compactSize = 0)
    {
        if (target.Log != LogButtonKind.Crafting)
            return Place(target.Window, area, size, gap, occupied, target.Anchor, compactSize);

        var space = target.Anchor;
        if (!space.IsEmpty && target.Window.Contains(space))
        {
            var button = Centred(space, size);
            if (space.Contains(button) && Free(button, area, occupied, gap)) return button;
            if (compactSize > 0)
            {
                button = Centred(space, new(compactSize));
                if (space.Contains(button) && Free(button, area, occupied, gap)) return button;
            }
        }

        // The crafting title bar carries the player's job and level. Use an outside edge if the panel is full.
        return Place(target.Window, area, size, gap, occupied);
    }

    private static RectangleF Centred(RectangleF space, Vector2 size)
        => new(space.Left + (space.Width - size.X) / 2, space.Top + (space.Height - size.Y) / 2, size.X, size.Y);

    public static RectangleF Place(RectangleF window, RectangleF area, Vector2 size, float gap,
        ReadOnlySpan<RectangleF> occupied = default, RectangleF title = default, float compactSize = 0)
    {
        if (window.IsEmpty || !window.IntersectsWith(area) || size.X > area.Width || size.Y > area.Height) return default;
        // Leave the left of the title bar and the native controls at its right untouched.
        // On a thin header the button can extend above the frame, never into its contents.
        if (title.Height > 0 && title.Height <= window.Height / 4 && title.Top >= window.Top - gap && title.Top < window.Top + window.Height / 10)
        {
            var start = MathF.Max(title.Left, window.Left + window.Width * .45f);
            var end = MathF.Min(area.Right, MathF.Min(title.Right, window.Right - window.Width * .2f));
            var onLog = OnTitle(title, start, end, size, area, occupied, gap);
            if (onLog.IsEmpty && compactSize > 0)
                onLog = OnTitle(title, start, end, new(compactSize), area, occupied, gap);
            if (!onLog.IsEmpty) return onLog;
        }

        var right = Math.Clamp(window.Right - size.X, area.Left, area.Right - size.X);
        var left = Math.Clamp(window.Left, area.Left, area.Right - size.X);
        var top = Math.Clamp(window.Top, area.Top, area.Bottom - size.Y);
        var bottom = Math.Clamp(window.Bottom - size.Y, area.Top, area.Bottom - size.Y);

        // Stay near the title bar if possible. Move along the same edge before trying another one.
        ReadOnlySpan<Vector2> candidates =
        [
            new(right, window.Top - size.Y - gap), new(left, window.Top - size.Y - gap),
            new(right, window.Bottom + gap), new(left, window.Bottom + gap),
            new(window.Right + gap, top), new(window.Right + gap, bottom),
            new(window.Left - size.X - gap, top), new(window.Left - size.X - gap, bottom)
        ];
        foreach (var corner in candidates)
        {
            var button = new RectangleF(corner.X, corner.Y, size.X, size.Y);
            if (Free(button, area, occupied, gap)) return button;
        }
        return default;
    }

    private static RectangleF OnTitle(RectangleF title, float start, float end, Vector2 size, RectangleF area,
        ReadOnlySpan<RectangleF> occupied, float gap)
    {
        var y = title.Top + MathF.Min(title.Height - size.Y, (title.Height - size.Y) / 2);
        if (size.Y > area.Height) return default;
        var button = new RectangleF(end - size.X, Math.Clamp(y, area.Top, area.Bottom - size.Y), size.X, size.Y);
        if (button.Bottom > title.Bottom || button.Bottom <= title.Top || button.Left < start) return default;
        if (Free(button, area, occupied, gap)) return button;
        // A neighbouring log can obscure the right of the title but leave space on its left.
        foreach (var other in occupied)
        {
            if (other.IsEmpty || other.Left - gap >= end) continue;
            button.X = other.Left - gap - size.X;
            if (button.Left >= start && Free(button, area, occupied, gap)) return button;
        }
        return default;
    }

    private static bool Free(RectangleF button, RectangleF area, ReadOnlySpan<RectangleF> occupied, float gap)
    {
        if (!area.Contains(button)) return false;
        foreach (var other in occupied)
            if (!other.IsEmpty && RectangleF.Inflate(button, gap, gap).IntersectsWith(other)) return false;
        return true;
    }
}

internal enum LogButtonKind { Crafting, Cosmic, Gathering }

// Anchor is the space below Characteristics for RecipeNote and the title bar for the other logs.
internal readonly record struct LogButtonTarget(LogButtonKind Log, RectangleF Window, uint Selection, RectangleF Anchor = default)
{
    // Gathering can also open the item picker when no row is selected.
    public bool Available => !Window.IsEmpty && (Selection != 0 || Log == LogButtonKind.Gathering);

    public static LogButtonTarget? ForCommand(LogButtonTarget recipe, LogButtonTarget gathering)
        => (recipe.Window.IsEmpty, gathering.Window.IsEmpty) switch
        {
            (false, true) when recipe.Available => recipe,
            (true, false) when gathering.Available => gathering,
            _ => null,
        };
}

/// <summary>Validate the clicked row against the next framework update before opening the simulator.</summary>
internal sealed class LogButtonClick
{
    private LogButtonTarget requested;
    private LogButtonTarget? confirmed;

    public void Request(LogButtonTarget target) => requested = target;

    public void Check(LogButtonTarget recipe, LogButtonTarget gathering)
    {
        // More than one framework update can occur between two draws. Keep checking
        // the confirmed click until Draw takes it, and discard it on the first change.
        var target = requested.Available ? requested : confirmed.GetValueOrDefault();
        var current = target.Log == LogButtonKind.Gathering ? gathering : recipe;
        confirmed = target.Available && target == current ? current : null;
        requested = default;
    }

    public LogButtonTarget? Take()
    {
        var click = confirmed;
        confirmed = null;
        return click;
    }
}
