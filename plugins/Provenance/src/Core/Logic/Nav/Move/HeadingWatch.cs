using System;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// Notices the character turning when the direct drive didn't turn it: the player's turn keys, a right-mouse drag with the
/// "Standard" movement type, a gamepad. A right-click or a camera drag that doesn't turn the character is never counted.
/// Fed once a frame with the character's rotation and the heading the drive steered along since the frame before (null while
/// it held still). Held still, the rotation must stay within <see cref="StillSlack"/> of where it was when the hold began (or
/// where it settled after <see cref="Faced"/>). Moving, the game turns the character towards the steered heading: the rotation that
/// moves away from it (less what moves back towards it) adds up, and past <see cref="AwaySlack"/> it is a turn. A steered
/// heading that changes while the character keeps its rotation (a re-aim, a new step) adds nothing.
/// </summary>
internal sealed class HeadingWatch
{
    /// <summary>Radians (about 9 degrees) the rotation may drift while held still.</summary>
    public const float StillSlack = 0.15f;
    /// <summary>Radians (about 17 degrees) the rotation may swing away from the steered heading, all told.</summary>
    public const float AwaySlack = 0.3f;

    /// <summary>Frames after <see cref="Faced"/> in which the new rotation settles (the game may apply it a frame late).</summary>
    public const int FaceSettle = 2;

    private float? still, previous;
    private float away;
    private int settling;

    /// <summary>Forget everything: the next frame is the first.</summary>
    public void Reset()
    {
        still = previous = null;
        away = 0;
        settling = 0;
    }

    /// <summary>The drive turned the character itself: the rotation is taken afresh once it has settled (<see cref="FaceSettle"/>).</summary>
    public void Faced()
    {
        still = previous = null;
        away = 0;
        settling = FaceSettle;
    }

    /// <summary>True when the character turned by itself since the last frame.</summary>
    /// <param name="rotation">The character's rotation now (radians).</param>
    /// <param name="steered">The heading steered along since the last frame, or null while held still.</param>
    public bool Turned(float rotation, float? steered)
    {
        var before = previous ?? rotation;
        previous = rotation;
        if (settling > 0)
        {
            settling--;
            still = null;
            away = 0;
            return false;
        }
        if (steered is not { } heading)
        {
            away = 0;
            // A hold takes its reference on its first frame, so a turn still finishing from the last step is not counted.
            still ??= rotation;
            return MathF.Abs(Heading.Wrap(rotation - still.Value)) > StillSlack;
        }
        still = null;
        var moved = Heading.Wrap(rotation - before);
        var toward = MathF.Sign(Heading.Wrap(heading - before));
        // Away from the heading counts up, back towards it counts down; a character already on it may wobble either way.
        away = MathF.Max(0, away - moved * (toward == 0 ? -MathF.Sign(moved) : toward));
        return away > AwaySlack;
    }
}
