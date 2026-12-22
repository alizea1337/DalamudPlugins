using System;

namespace Provenance.Core.Logic.Crafting;

/// <summary>
/// Bounds a craft the game takes no action for. The clock starts with the first action it doesn't take, or takes without
/// moving the step when it had to, and starts again only once the step number in the synthesis window has moved on.
/// </summary>
internal sealed class CraftStall
{
    /// <summary>How long the craft may stand still before it is left to the player.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    private DateTime since;
    private int stuckAt;

    /// <summary>An action wasn't taken since the craft last moved on.</summary>
    public bool Running { get; private set; }

    /// <summary>A new synthesis.</summary>
    public void Reset() => Running = false;

    /// <summary>The game didn't take an action, with this step number in the window. True once the craft has stood still too long.</summary>
    public bool NotTaken(DateTime now, int windowStep)
    {
        if (!Running || windowStep > stuckAt)
        {
            Running = true;
            since = now;
            stuckAt = windowStep;
        }
        return now - since >= Limit;
    }

    /// <summary>
    /// The wait after a sent action is over, with the window's step number before and now. <paramref name="movesStep"/>: that
    /// action always moves the step, so an unmoved one means it wasn't taken. True once the craft has stood still too long.
    /// </summary>
    public bool Settled(DateTime now, int before, int windowStep, bool movesStep)
    {
        if (windowStep <= before) return movesStep && NotTaken(now, windowStep);
        Reset();
        return false;
    }
}
