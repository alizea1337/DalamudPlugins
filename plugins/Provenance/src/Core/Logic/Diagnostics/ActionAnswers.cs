using System;

namespace Provenance.Core.Logic.Diagnostics;

/// <summary>
/// Which of the game's refusals (LogMessage rows of its error kind) answers something Provenance just did: the first one heard within
/// <see cref="Within"/> of a click, a mount or a teleport request. One line for each thing done.
/// </summary>
public sealed class ActionAnswers
{
    public const double Within = 2;
    /// <summary>A refusal in the action's own moment can come out this much before it: its time is worked out back from the frame it is read in.</summary>
    private const double Rounding = 0.001;

    private string? done;
    private double at;

    public void Did(string what, double now) => (done, at) = (what, now);

    /// <summary>The debug line for a refusal heard at <paramref name="heardAt"/>, or null when it answers nothing of ours.</summary>
    public string? Refused(uint row, double heardAt)
    {
        if (done is not { } what || heardAt < at - Rounding || heardAt - at > Within) return null;
        done = null;
        return FormattableString.Invariant($"the game refused {what}: message row {row}, {Math.Max(0, heardAt - at):0.00} s after it");
    }
}
