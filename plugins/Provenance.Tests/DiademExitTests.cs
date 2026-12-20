using Provenance.Modules.Diadem.Logic;
using Xunit;
using static Provenance.Modules.Diadem.Logic.DiademExit;

namespace Provenance.Tests;

public class DiademExitTests
{
    private static readonly string[] Labels = ["Leave", "Abandon Duty"];
    private static readonly string[] Questions = ["Leave party and abandon your current duty?", "Abandon your current duty?", "Abandon duty?"];

    private static Step Decide(bool clicked = false, bool dialogue = false, bool scene = false, bool menu = true,
        string? label = "Leave", bool shown = true, bool ready = true, string? question = null, string[]? labels = null, string[]? questions = null)
        => Next(clicked, dialogue, scene, menu, label, shown, ready, labels ?? Labels, question, questions ?? Questions).Step;

    [Fact]
    public void TheMenuIsOpenedWhenItIsNotShown() => Assert.Equal(Step.Open, Decide(menu: false));

    [Theory]
    [InlineData("Leave")]
    [InlineData("Abandon Duty")]
    [InlineData("  abandon  duty ")]
    public void TheLeaveButtonIsClickedUnderEitherLabel(string label) => Assert.Equal(Step.ClickLeave, Decide(label: label));

    [Theory]
    [InlineData("Vote Abandon")]
    [InlineData(null)]
    public void AnotherLabelOrNoButtonChoosesFunctions(string? label) => Assert.Equal(Step.ChooseFunctions, Decide(label: label));

    [Fact]
    public void AGreyedOutLeaveButtonIsNotClickedAndSaysSo()
    {
        Assert.Equal(Step.ChooseFunctions, Decide(shown: true, ready: false));
        Assert.NotEqual(Next(false, false, false, true, "Leave", true, false, Labels, null, Questions).Reason,
            Next(false, false, false, true, "Leave", false, false, Labels, null, Questions).Reason);
    }

    [Fact]
    public void AHiddenLeaveButtonChoosesFunctionsEvenWithItsLabel()
        => Assert.Equal(Step.ChooseFunctions, Decide(shown: false, ready: false));

    [Fact]
    public void AMissingSheetTextNeverMatchesAnEmptyButton()
        => Assert.Equal(Step.ChooseFunctions, Decide(label: "", labels: ["", ""]));

    [Fact]
    public void ADialogueOrSceneHoldsTheClickBack()
    {
        Assert.Equal(Step.Wait, Decide(dialogue: true));
        Assert.Equal(Step.Wait, Decide(scene: true));
        Assert.NotEqual(Next(false, true, false, true, "Leave", true, true, Labels, null, Questions).Reason,
            Next(false, false, true, true, "Leave", true, true, Labels, null, Questions).Reason);
    }

    [Theory]
    [InlineData("Abandon duty?")]
    [InlineData("Abandon your current duty?")]
    [InlineData("Leave party and abandon your current duty?")]
    public void AListedPromptAfterTheClickIsAnswered(string question)
        => Assert.Equal(Step.AnswerYes, Decide(clicked: true, dialogue: true, question: question));

    [Fact]
    public void AnUnlistedPromptIsLeftAlone()
        => Assert.Equal(Step.Wait, Decide(clicked: true, dialogue: true, question: "Accept the party invite?"));

    [Fact]
    public void AnEmptyPromptNeverMatchesAMissingSheetText()
        => Assert.Equal(Step.Wait, Decide(clicked: true, question: "", questions: [""]));

    [Fact]
    public void AListedPromptBeforeOurClickIsLeftAlone()
        => Assert.Equal(Step.Wait, Decide(clicked: false, dialogue: true, question: "Abandon duty?"));

    [Fact]
    public void AfterTheClickNothingElseIsClicked()
    {
        Assert.Equal(Step.Wait, Decide(clicked: true, question: null));
        Assert.Equal(Step.Wait, Decide(clicked: true, menu: false, question: null));
    }
}
