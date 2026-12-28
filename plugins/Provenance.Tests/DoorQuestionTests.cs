using Provenance.Core.Logic.SavedPlaces;
using Xunit;

namespace Provenance.Tests;

/// <summary>Which Yes/No at a house's or apartment's door gets a Yes: only the door's own, right after our click, and only on a button the game lets anyone press.</summary>
public sealed class DoorQuestionTests
{
    [Fact]
    public void The_doors_own_question_after_our_click_gets_a_yes()
        => Assert.Equal(DoorAnswer.Yes, DoorQuestion.Answer(fromOurClick: true, ours: true, greyed: false));

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Any_other_question_is_left_to_the_player(bool fromOurClick, bool ours)
    {
        Assert.Equal(DoorAnswer.NotOurs, DoorQuestion.Answer(fromOurClick, ours, greyed: false));
        Assert.Equal(DoorAnswer.NotOurs, DoorQuestion.Answer(fromOurClick, ours, greyed: true));
    }

    [Fact]
    public void A_yes_greyed_out_is_waited_for_and_never_pressed()
        => Assert.Equal(DoorAnswer.Held, DoorQuestion.Answer(fromOurClick: true, ours: true, greyed: true));
}
