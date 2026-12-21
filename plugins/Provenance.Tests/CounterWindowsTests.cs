using Provenance.Modules.Cosmic.Logic;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// What a visit to Orbitingway's or Researchingway's counter closes when it is cut short (a pause, a stop, the end of a run):
/// the windows of its own talk, never a menu or a question of the player's.
/// </summary>
public class CounterWindowsTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AwayFromTheCounterNothingIsClosed(bool ownQuestion)
    {
        // The run ends because a question it doesn't know is open, or the player pressed Stop with a menu of their own open.
        Assert.Empty(CounterWindows.ToClose(atCounter: false, ownQuestion));
    }

    [Fact]
    public void AStrangersQuestionStaysOpenWhileTheCountersMenusClose()
    {
        // A party invite can come up in the middle of a visit.
        Assert.Equal(new[] { "SelectString", "SelectIconString" }, CounterWindows.ToClose(atCounter: true, ownQuestion: false));
    }

    [Fact]
    public void TheCountersOwnQuestionClosesWithItsMenus()
    {
        Assert.Equal(new[] { "SelectYesno", "SelectString", "SelectIconString" }, CounterWindows.ToClose(atCounter: true, ownQuestion: true));
    }
}
