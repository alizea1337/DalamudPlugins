using TableUI.Logic;
using Xunit;

public class SaucerTests
{
    private static Func<uint, bool> Done(params uint[] quests) => quests.Contains;

    [Fact]
    public void ANewCharacterWithoutTheEnvoyQuestIsToldTheMainStoryIsMissing()
    {
        Assert.Equal(SaucerCard.NeedsStory, Unlock.Show(Modes.Gambit, true, Done(), RunKind.Idle, false));
        Assert.Equal(SaucerCard.Locked, Unlock.Show(Modes.Gambit, true, Done(528), RunKind.Idle, false));
        // Once the Gold Saucer is open the Envoy quest no longer matters.
        Assert.Equal(SaucerCard.Locked, Unlock.Show(Modes.Tenpai, true, Done(434), RunKind.Missing, false));
    }

    [Fact]
    public void TheModeOpensWithItsOwnQuestAndNotTheWholeChain()
    {
        Assert.Equal(SaucerCard.Queue, Unlock.Show(Modes.Gambit, true, Done(434, 437), RunKind.Idle, false));
        Assert.Equal(SaucerCard.Locked, Unlock.Show(Modes.Gambit, true, Done(434, 3201), RunKind.Idle, false));
        Assert.Equal(SaucerCard.Queue, Unlock.Show(Modes.Tenpai, true, Done(434, 3201), RunKind.Idle, false));
    }

    [Fact]
    public void OnlyAChainThisPluginStartedShowsAsUnlocking()
    {
        Assert.Equal(SaucerCard.Unlocking, Unlock.Show(Modes.Tenpai, true, Done(546), RunKind.Running, true));
        Assert.Equal(SaucerCard.Unlocking, Unlock.Show(Modes.Tenpai, true, Done(546), RunKind.Waiting, true));
        Assert.Equal(SaucerCard.Locked, Unlock.Show(Modes.Tenpai, true, Done(546), RunKind.Running, false));
        Assert.Equal(SaucerCard.Locked, Unlock.Show(Modes.Tenpai, true, Done(546), RunKind.Failed, true));
    }

    [Fact]
    public void NothingIsShownAsLockedBeforeACharacterIsLoggedIn()
    {
        Assert.Equal(SaucerCard.LoggedOut, Unlock.Show(Modes.Gambit, false, Done(434, 437), RunKind.Idle, false));
    }

    [Fact]
    public void OnlyTheUnfinishedQuestsAreSentInChainOrder()
    {
        Assert.Equal([434u, 437u, 4030u], Unlock.Remaining(Modes.Gambit, Done(507)));
        Assert.Equal([4030u], Unlock.Remaining(Modes.Gambit, Done(434, 437)));
        Assert.Equal([3201u], Unlock.Remaining(Modes.Tenpai, Done(434, 437, 4030)));
    }

    [Theory]
    [InlineData(null, (int)RunKind.Missing, "")]
    [InlineData("idle", (int)RunKind.Idle, "")]
    [InlineData("running: Reise nach Ul'dah", (int)RunKind.Running, "Reise nach Ul'dah")]
    [InlineData("waiting: Talk to Elyenora: she asks", (int)RunKind.Waiting, "Talk to Elyenora: she asks")]
    [InlineData("done", (int)RunKind.Done, "")]
    [InlineData("failed: The Gridanian Envoy is missing", (int)RunKind.Failed, "The Gridanian Envoy is missing")]
    [InlineData("paused: something new", (int)RunKind.Idle, "")]
    public void OnlyTheFirstWordOfProvenancesStatusDecides(string? text, int kind, string detail)
    {
        Assert.Equal(new RunStatus((RunKind)kind, detail), RunStatus.Parse(text));
    }

    [Fact]
    public void TheInvitationalParlorIsOfferedOnlyAfterItsQuest()
    {
        Assert.Equal([195u], Unlock.Entries(Modes.Gambit, Done(434, 437)).Select(e => e.Condition));
        Assert.Equal([195u, 756u], Unlock.Entries(Modes.Gambit, Done(434, 437, 4030)).Select(e => e.Condition));
        Assert.Equal(8, Unlock.Entries(Modes.Tenpai, Done(434, 3201)).Length);
    }

    [Fact]
    public void ASavedEntryThatIsNoLongerOfferedFallsBackToTheFirst()
    {
        var gambit = Unlock.Entries(Modes.Gambit, Done(434, 437));
        Assert.Equal(195u, Unlock.Pick(756, gambit).Condition);
        Assert.Equal(195u, Unlock.Pick(0, gambit).Condition);
        Assert.Equal(767u, Unlock.Pick(767, Unlock.Entries(Modes.Tenpai, Done(3201))).Condition);
    }

    [Fact]
    public void ChangingTheTableKeepsTheMatchLengthAndChangingTheLengthKeepsTheTable()
    {
        var all = Unlock.Entries(Modes.Tenpai, Done(3201));
        Assert.Equal(768u, Unlock.Switch(all, Unlock.Pick(767, all), kind: 2, quick: null).Condition);
        Assert.Equal(644u, Unlock.Switch(all, Unlock.Pick(767, all), kind: null, quick: false).Condition);
        var gambit = Unlock.Entries(Modes.Gambit, Done(437, 4030));
        Assert.Equal(756u, Unlock.Switch(gambit, Unlock.Pick(195, gambit), kind: 1, quick: null).Condition);
    }

    [Fact]
    public void AChainStaysOursUntilItEndsAndALaterRunIsSomeoneElses()
    {
        var chain = new ChainOwner();
        Assert.False(chain.Ours);
        chain.Played(true);
        chain.Observe(RunKind.Running);
        chain.Observe(RunKind.Waiting);
        Assert.True(chain.Ours);
        chain.Observe(RunKind.Done);
        Assert.True(chain.Ours);
        chain.Observe(RunKind.Running);
        Assert.False(chain.Ours);
    }

    [Fact]
    public void AChainRefusedOnItsFirstFrameIsNeverMistakenForTheNextOne()
    {
        var chain = new ChainOwner();
        chain.Played(true);
        chain.Observe(RunKind.Failed);
        Assert.True(chain.Ours);
        chain.Observe(RunKind.Running);
        Assert.False(chain.Ours);
        chain.Played(false);
        Assert.False(chain.Ours);
        chain.Played(true);
        chain.Observe(RunKind.Idle);
        chain.Observe(RunKind.Running);
        Assert.True(chain.Ours);
        chain.Stopped();
        Assert.False(chain.Ours);
    }
}
