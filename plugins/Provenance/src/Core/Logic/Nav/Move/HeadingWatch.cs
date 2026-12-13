using System;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// Notices the character turning when the direct drive didn't turn it: the player's turn keys, a right-mouse drag with the
/// "Standard" movement type, a gamepad. A right-click or a camera drag that doesn't turn the character is never counted.
/// Fed once a frame with the character's rotation and the heading the drive steered along since the frame before (null while
/// it held still). Held still, the rotation must stay within <see cref="StillSlack"/> of where it settled when the hold began
/// (a hold right after moving waits for the game to finish the turn it was making, at most <see cref="HoldSettleMost"/> frames),
/// or where it settled after <see cref="Faced"/>. Moving, the game turns the character towards the steered heading: the rotation that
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

    /// <summary>Most frames a hold right after moving waits for the rotation to come to rest before taking its reference.</summary>
    public const int HoldSettleMost = 10;
    /// <summary>Most radians (about 46 degrees) a hold right after moving lets the game finish turning, whatever the frame rate.</summary>
    public const float HoldSettleTurn = 0.8f;
    /// <summary>Radians a frame under which the rotation counts as at rest; two such frames in a row end the wait.</summary>
    private const float AtRest = 0.005f;

    private float? still, previous;
    private float away;
    private int settling, holdSettle, restFrames;
    private float settleTurned;
    private bool moving;

    /// <summary>Why the last <see cref="Turned"/> that said true did so, for the log.</summary>
    public string Why { get; private set; } = "";

    /// <summary>Forget everything: the next frame is the first.</summary>
    public void Reset()
    {
        still = previous = null;
        away = 0;
        settling = holdSettle = 0;
        moving = false;
        Why = "";
    }

    /// <summary>The drive turned the character itself: the rotation is taken afresh once it has settled (<see cref="FaceSettle"/>).</summary>
    public void Faced()
    {
        still = previous = null;
        away = 0;
        settling = FaceSettle;
        holdSettle = 0;
        moving = false;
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
            if (moving)
            {
                // A hold right after moving (a touchdown, a stop): the game may still be finishing the turn it was making.
                moving = false;
                still = null;
                holdSettle = HoldSettleMost;
                restFrames = 0;
                settleTurned = 0;
            }
            if (still == null && holdSettle > 0)
            {
                holdSettle--;
                var step = MathF.Abs(Heading.Wrap(rotation - before));
                settleTurned += step;
                restFrames = step <= AtRest ? restFrames + 1 : 0;
                if (restFrames < 2 && settleTurned <= HoldSettleTurn && holdSettle > 0) return false;
                holdSettle = 0;
            }
            // Otherwise a hold takes its reference on its first frame, so a turn still finishing from the last step is not counted.
            still ??= rotation;
            var drift = Heading.Wrap(rotation - still.Value);
            if (MathF.Abs(drift) <= StillSlack) return false;
            Why = $"held still, the rotation drifted {drift:0.00} from {still.Value:0.00} to {rotation:0.00}";
            return true;
        }
        moving = true;
        holdSettle = 0;
        still = null;
        var moved = Heading.Wrap(rotation - before);
        var toward = MathF.Sign(Heading.Wrap(heading - before));
        // Away from the heading counts up, back towards it counts down; a character already on it may wobble either way.
        away = MathF.Max(0, away - moved * (toward == 0 ? -MathF.Sign(moved) : toward));
        if (away <= AwaySlack) return false;
        Why = $"moving, the rotation swung {away:0.00} away from the steered {heading:0.00} (now {rotation:0.00})";
        return true;
    }
}
