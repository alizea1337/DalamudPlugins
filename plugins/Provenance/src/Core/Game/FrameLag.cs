using Provenance.Core.Logic.Nav.Move;

namespace Provenance.Core.Game;

/// <summary>The game's recent frame time, read once per framework update, for stretching the waits when it runs slowly (<see cref="LagScale"/>).</summary>
internal static class FrameLag
{
    private static readonly FrameAverage Average = new();

    /// <summary>Plugin.cs, every framework update.</summary>
    public static void Note(System.TimeSpan frame) => Average.Add(frame.TotalSeconds);

    /// <summary>A bound in seconds, stretched while the game runs slowly.</summary>
    public static double Bound(double seconds) => LagScale.Bound(seconds, Average.Milliseconds);
}
