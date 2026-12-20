using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Nav.Links;

namespace Provenance.Modules.Diadem.Logic;

/// <summary>
/// One step of leaving the Diadem through the Duty Menu: open it, choose Functions, click the personal Leave button
/// (labelled "Leave" or "Abandon Duty"), then answer only a whitelisted Yes/No that follows our own click.
/// The labels and questions are the game's own texts, read from the Addon sheet in the game's language.
/// </summary>
internal static class DiademExit
{
    public enum Step { Wait, Open, ChooseFunctions, ClickLeave, AnswerYes }

    /// <summary>The step and why, in English, for the debug log.</summary>
    public readonly record struct Decision(Step Step, string Reason);

    /// <param name="leaveClicked">Our own click on the Leave button already happened.</param>
    /// <param name="dialogue">A Talk, menu or Yes/No window is open.</param>
    /// <param name="scene">The event framework is running a scene (callbacks wait).</param>
    /// <param name="menuReady">The Duty Menu window is open and ready.</param>
    /// <param name="leaveLabel">The text of the personal Leave button, or null when that button is not there.</param>
    /// <param name="leaveShown">The Leave button is visible (its Functions tab is the one shown).</param>
    /// <param name="leaveReady">The Leave button is visible, enabled and clickable.</param>
    /// <param name="labels">The allowed button labels.</param>
    /// <param name="question">The text of a ready Yes/No window, or null when none is ready.</param>
    /// <param name="questions">The allowed Yes/No questions.</param>
    public static Decision Next(bool leaveClicked, bool dialogue, bool scene, bool menuReady, string? leaveLabel, bool leaveShown, bool leaveReady,
        IReadOnlyList<string> labels, string? question, IReadOnlyList<string> questions)
    {
        if (leaveClicked)
        {
            if (question == null) return new(Step.Wait, "waiting for a Yes/No after the Leave click");
            return questions.Any(q => MenuText.Same(question, q))
                ? new(Step.AnswerYes, "the Yes/No is on the list")
                : new(Step.Wait, "the Yes/No is not on the list");
        }
        if (dialogue) return new(Step.Wait, "waiting for a dialogue window to close");
        if (scene) return new(Step.Wait, "waiting for the scene to end");
        if (!menuReady) return new(Step.Open, "the Duty Menu is not open");
        if (leaveLabel == null || !leaveShown) return new(Step.ChooseFunctions, "the Leave button is not shown");
        if (!labels.Any(l => MenuText.Same(leaveLabel, l))) return new(Step.ChooseFunctions, "the Leave button's label does not match");
        return leaveReady ? new(Step.ClickLeave, "the Leave button is shown") : new(Step.ChooseFunctions, "the Leave button is greyed out");
    }
}
