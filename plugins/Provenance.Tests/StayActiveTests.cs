using System;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

public class StayActiveTests
{
    private static readonly DateTime Start = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);

    private static StayActiveView Working => new(Enabled: true, LoggedIn: true, Loading: false, Working: true, MovedByUs: null);

    private static bool Present() => false;

    [Fact]
    public void WhileARunWorksTheTimersAreResetOnceASecond()
    {
        var keeper = new StayActive();
        var resets = 0;
        foreach (var ms in new[] { 0, 16, 32, 990, 1000, 1500, 2001 })
            if (keeper.Due(Start.AddMilliseconds(ms), Working, Present)) resets++;
        Assert.Equal(3, resets);
    }

    [Fact]
    public void NothingIsResetWhenTheSettingIsOff()
    {
        var keeper = new StayActive();
        for (var i = 0; i < 10; i++) Assert.False(keeper.Due(Start.AddSeconds(i), Working with { Enabled = false }, Present));
    }

    [Fact]
    public void NothingIsResetWhileLoggedOutOrLoading()
    {
        var keeper = new StayActive();
        Assert.False(keeper.Due(Start, Working with { LoggedIn = false }, Present));
        Assert.False(keeper.Due(Start.AddSeconds(1), Working with { Loading = true }, Present));
        Assert.True(keeper.Due(Start.AddSeconds(2), Working, Present));
    }

    [Fact]
    public void AnIdlePlayerIsLeftToTheGamesOwnTimer()
    {
        var keeper = new StayActive();
        for (var i = 0; i < 600; i++) Assert.False(keeper.Due(Start.AddSeconds(i), Working with { Working = false }, Present));
    }

    [Fact]
    public void ProvenancesOwnMovementCountsForAFewSecondsAfterItMovedTheCharacter()
    {
        var keeper = new StayActive();
        var idle = Working with { Working = false };
        Assert.True(keeper.Due(Start.AddSeconds(1), idle with { MovedByUs = Start.AddMilliseconds(900) }, Present));
        Assert.True(keeper.Due(Start.AddSeconds(2), idle with { MovedByUs = Start.AddMilliseconds(900) }, Present));
        Assert.False(keeper.Due(Start.AddSeconds(5), idle with { MovedByUs = Start.AddMilliseconds(900) }, Present));
    }

    [Fact]
    public void ACharacterAlreadyAwayIsNeverTouchedAndWorkResumesOnceTheyAreBack()
    {
        var keeper = new StayActive();
        for (var i = 0; i < 60; i++) Assert.False(keeper.Due(Start.AddSeconds(i), Working, () => true));
        Assert.True(keeper.Due(Start.AddSeconds(60), Working, Present));
    }

    [Fact]
    public void WhetherTheCharacterIsAwayIsOnlyAskedWhenAResetIsOtherwiseDue()
    {
        var keeper = new StayActive();
        var asked = 0;
        bool Away()
        {
            asked++;
            return false;
        }
        // Sixty frames in one second of work: asked once. An idle player, the setting off, logged out: never.
        for (var frame = 0; frame < 60; frame++) keeper.Due(Start.AddMilliseconds(frame * 16), Working, Away);
        Assert.Equal(1, asked);
        for (var i = 1; i < 30; i++)
        {
            keeper.Due(Start.AddSeconds(i), Working with { Working = false }, Away);
            keeper.Due(Start.AddSeconds(i), Working with { Enabled = false }, Away);
            keeper.Due(Start.AddSeconds(i), Working with { LoggedIn = false }, Away);
        }
        Assert.Equal(1, asked);
    }

    [Fact]
    public void TimersThatReadAsRealCountsOfSecondsLookReal()
    {
        Assert.True(StayActive.TimersLookReal(afkTimer: 12.5f, inputTimer: 3f, contentInputTimer: 0f));
        Assert.True(StayActive.TimersLookReal(afkTimer: -1f, inputTimer: 4000f, contentInputTimer: 0f));
        Assert.False(StayActive.TimersLookReal(afkTimer: float.NaN, inputTimer: 3f, contentInputTimer: 0f));
        Assert.False(StayActive.TimersLookReal(afkTimer: 0f, inputTimer: float.PositiveInfinity, contentInputTimer: 0f));
        Assert.False(StayActive.TimersLookReal(afkTimer: 0f, inputTimer: 0f, contentInputTimer: 3.4e38f));
    }

    [Fact]
    public void TheAwayStatusOrANegativeAutomaticCountdownMeansAway()
    {
        // Online status "Away from Keyboard" (the player's /afk or the game's own): away, whatever the countdown says.
        Assert.True(StayActive.Away(afkStatus: true, autoAfkLimit: 300, afkTimer: 12));
        Assert.True(StayActive.Away(afkStatus: true, autoAfkLimit: -1, afkTimer: 0));
        // The automatic countdown runs negative once the game has marked the character away.
        Assert.True(StayActive.Away(afkStatus: false, autoAfkLimit: 300, afkTimer: -1));
        Assert.False(StayActive.Away(afkStatus: false, autoAfkLimit: 300, afkTimer: 120));
        Assert.False(StayActive.Away(afkStatus: false, autoAfkLimit: 300, afkTimer: 0));
        // With the automatic Away turned off, the countdown says nothing about being away.
        Assert.False(StayActive.Away(afkStatus: false, autoAfkLimit: -1, afkTimer: -1));
    }

    [Fact]
    public void AStationaryRunKeepsTheCharacterPresentAndAPauseLetsTheCountdownResume()
    {
        var keeper = new StayActive();
        var now = Start;
        var idleSeconds = 299;
        var working = true;

        void Second()
        {
            now = now.AddSeconds(1);
            idleSeconds++;
            if (keeper.Due(now, Working with { Working = working }, Present)) idleSeconds = 0;
        }

        for (var i = 0; i < 900; i++)
        {
            Second();
            Assert.True(idleSeconds < 300);
        }
        working = false;
        for (var i = 0; i < 60; i++) Second();
        Assert.Equal(60, idleSeconds);
        working = true;
        Second();
        Assert.Equal(0, idleSeconds);
        working = false;
        for (var i = 0; i < 300; i++) Second();
        Assert.Equal(300, idleSeconds);
    }
}
