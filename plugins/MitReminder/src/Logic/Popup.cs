using System.Numerics;

namespace MitReminder.Logic;

internal static class Popup
{
    public static Vector2 Position(Display display, Vector2 space, Vector2 size) =>
        Vector2.Max(space - size, Vector2.Zero) * new Vector2(display.X, display.Y);

    public static Display Move(Display display, Vector2 space, Vector2 size, Vector2 delta)
    {
        var relative = (Position(display, space, size) + delta) / Vector2.Max(space - size, Vector2.One);
        return display with { X = Math.Clamp(relative.X, 0, 1), Y = Math.Clamp(relative.Y, 0, 1) };
    }

    public static string Message(string action, int ms, bool german = false) => ((ms + 999) / 1000) switch
    {
        <= 0 when german => $"{action} jetzt einsetzen",
        1 when german => $"{action} in 1 Sekunde einsetzen",
        var n when german => $"{action} in {n} Sekunden einsetzen",
        <= 0 => $"Press {action} now",
        1 => $"Press {action} in 1 second",
        var n => $"Press {action} in {n} seconds"
    };
}
