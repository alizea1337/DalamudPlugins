using Provenance.Core.Logic.Quests;
using Provenance.Modules.Tribes.Logic;
using Xunit;

namespace Provenance.Tests;

public class QuestWindowLogTests
{
    [Fact]
    public void HeldQuestionOnlyQuotesAQuestionFromTheQuestSheet()
    {
        string[] sheet = ["Enter the workshop?"];
        Assert.Equal("Enter the workshop?", QuestWindowLog.HeldQuestion("ENTER THE WORKSHOP?", sheet));
        Assert.Equal("?", QuestWindowLog.HeldQuestion("Join Private Sender's party?", sheet));
    }

    [Fact]
    public void MixedMenuReportsOnlyTextFromTheWatchedQuest()
    {
        var quest = new QuestScript { Name = "Sold Out", MenuPrompts = ["What will you do?"], MenuAnswers = ["Take the parcel"] };
        var line = QuestWindowLog.Menu("Private Sender invites you", ["SOLD OUT", "Private Sender's party", "Take the parcel"], [quest]);

        Assert.Contains("Sold Out", line);
        Assert.Contains("Take the parcel", line);
        Assert.DoesNotContain("Private Sender", line);
        Assert.Contains("What will you do?", QuestWindowLog.Menu("WHAT WILL YOU DO?", [], [quest]));
    }

    [Fact]
    public void QuestionsLogTheClassificationWithoutLiveSubstitutions()
    {
        string[] known = ["Commence “”?", "Proceed to the Bestways Burrow aetheryte?"];
        var expected = QuestWindowLog.Question(known[1], known);
        var filled = QuestWindowLog.Question("Commence “Private Sender”?", known);
        var foreign = QuestWindowLog.Question("Join Private Sender's party?", known);

        Assert.Equal(expected, filled);
        Assert.NotEqual(filled, foreign);
        Assert.DoesNotContain("Private Sender", filled);
        Assert.DoesNotContain("Private Sender", foreign);
    }
}
