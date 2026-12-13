using Provenance.Core.Logic.Character;
using Xunit;

namespace Provenance.Tests;

public class AchievementLoadTests
{
    private const ulong Alice = 11, Bob = 22;

    [Fact]
    public void AsksOnceWhileAListWaitsForTheData()
    {
        var load = new AchievementLoad();
        load.Shown(0);
        Assert.True(load.ShouldRequest(Alice, AchievementDataState.Invalid, safe: true, now: 10));
        Assert.False(load.ShouldRequest(Alice, AchievementDataState.Invalid, safe: true, now: 20));
    }

    [Fact]
    public void NeverAsksWithoutAListOnScreen()
    {
        var load = new AchievementLoad();
        Assert.False(load.ShouldRequest(Alice, AchievementDataState.Invalid, safe: true, now: 10));
        load.Shown(0);
        Assert.False(load.ShouldRequest(Alice, AchievementDataState.Invalid, safe: true, now: 5000));
    }

    [Fact]
    public void WaitsForASafeMomentAndNeverAsksWhatTheGameHasOrIsFetching()
    {
        var load = new AchievementLoad();
        load.Shown(0);
        Assert.False(load.ShouldRequest(Alice, AchievementDataState.Invalid, safe: false, now: 10));
        Assert.False(load.ShouldRequest(Alice, AchievementDataState.Requested, safe: true, now: 10));
        Assert.False(load.ShouldRequest(Alice, AchievementDataState.Loaded, safe: true, now: 10));
        Assert.False(load.ShouldRequest(0, AchievementDataState.Invalid, safe: true, now: 10));
        Assert.True(load.ShouldRequest(Alice, AchievementDataState.Invalid, safe: true, now: 10));
    }

    [Fact]
    public void AnotherCharacterGetsItsOwnRequest()
    {
        var load = new AchievementLoad();
        load.Shown(0);
        Assert.True(load.ShouldRequest(Alice, AchievementDataState.Invalid, safe: true, now: 10));
        Assert.True(load.ShouldRequest(Bob, AchievementDataState.Invalid, safe: true, now: 10));
        Assert.False(load.ShouldRequest(Alice, AchievementDataState.Invalid, safe: true, now: 10));
    }

    [Fact]
    public void AFeatureThatNeedsTheDataAsksThroughTheSameFlag()
    {
        var load = new AchievementLoad();
        load.Needed(0);
        Assert.False(load.HintDue(5000));
        Assert.True(load.ShouldRequest(Alice, AchievementDataState.Invalid, safe: true, now: 10));
        load.Shown(20);
        Assert.False(load.ShouldRequest(Alice, AchievementDataState.Invalid, safe: true, now: 20));
    }

    [Fact]
    public void AfterTheGameHadTheDataALaterLossMayAskAgain()
    {
        var load = new AchievementLoad();
        load.Shown(0);
        Assert.True(load.ShouldRequest(Alice, AchievementDataState.Invalid, safe: true, now: 10));
        Assert.False(load.ShouldRequest(Alice, AchievementDataState.Loaded, safe: true, now: 20));
        Assert.True(load.ShouldRequest(Alice, AchievementDataState.Invalid, safe: true, now: 30));
    }

    [Fact]
    public void ARetryRearmsOnlyThatCharacter()
    {
        var load = new AchievementLoad();
        load.Shown(0);
        Assert.True(load.ShouldRequest(Alice, AchievementDataState.Invalid, safe: true, now: 10));
        Assert.True(load.ShouldRequest(Bob, AchievementDataState.Invalid, safe: true, now: 10));
        load.Retry(Alice);
        Assert.True(load.ShouldRequest(Alice, AchievementDataState.Invalid, safe: true, now: 20));
        Assert.False(load.ShouldRequest(Bob, AchievementDataState.Invalid, safe: true, now: 20));
    }

    [Fact]
    public void AskedTellsWhetherTheRequestWentOut()
    {
        var load = new AchievementLoad();
        load.Shown(0);
        Assert.False(load.Asked(Alice));
        load.ShouldRequest(Alice, AchievementDataState.Invalid, safe: true, now: 10);
        Assert.True(load.Asked(Alice));
    }

    [Fact]
    public void LoggingOutLetsTheNextLoginAskAgain()
    {
        var load = new AchievementLoad();
        load.Shown(0);
        Assert.True(load.ShouldRequest(Alice, AchievementDataState.Invalid, safe: true, now: 10));
        load.LoggedOut();
        Assert.True(load.ShouldRequest(Alice, AchievementDataState.Invalid, safe: true, now: 20));
    }

    [Fact]
    public void TheHintWaitsAFewSecondsAfterTheListAppears()
    {
        var load = new AchievementLoad();
        load.Shown(0);
        Assert.False(load.HintDue(1000));
        load.Shown(1000);
        load.Shown(2000);
        load.Shown(3000);
        Assert.True(load.HintDue(3000));
    }

    [Fact]
    public void ReopeningTheListStartsTheWaitAgain()
    {
        var load = new AchievementLoad();
        for (var t = 0; t <= 3000; t += 500) load.Shown(t);
        Assert.True(load.HintDue(3000));
        load.Shown(60_000);
        Assert.False(load.HintDue(60_000));
    }

    [Fact]
    public void TheTallyCountsOnlyWhenEveryStateIsKnown()
    {
        Assert.Equal((2, 4), AchievementLoad.Tally(new bool?[] { true, false, true, false }));
        Assert.Null(AchievementLoad.Tally(new bool?[] { true, null }));
        Assert.Null(AchievementLoad.Tally(new bool?[0]));
    }
}
