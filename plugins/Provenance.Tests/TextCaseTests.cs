using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Text;
using Xunit;

namespace Provenance.Tests;

public class TextCaseTests
{
    [Theory]
    [InlineData("carpenter", 8u, "Carpenter")]
    [InlineData("gladiator", 1u, "Gladiator")]
    [InlineData("Zimmerer", 8u, "Zimmerer")]
    [InlineData("  ", 18u, "FSH")]
    [InlineData(null, 19u, "PLD")]
    public void A_job_name_from_the_game_is_shown_capitalised(string? sheet, uint job, string shown) =>
        Assert.Equal(shown, ClassJobs.DisplayName(sheet, job));

    [Fact]
    public void Every_word_of_an_English_monster_name_starts_with_a_capital() =>
        Assert.Equal("Little Ladybug", TextCase.TitleWords("little ladybug"));

    [Fact]
    public void Only_the_first_letter_changes_for_other_languages() =>
        Assert.Equal("Kleiner Marienkäfer", TextCase.FirstCapital("kleiner Marienkäfer"));
}
