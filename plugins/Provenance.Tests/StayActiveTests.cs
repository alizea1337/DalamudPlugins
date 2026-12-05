using System;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

public class StayActiveTests
{
    private static readonly DateTime Start = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);

    private static StayActiveView Working => new(Enabled: true, LoggedIn: true, Loading: false, Working: true, MovedByUs: null, Away: false);

    [Fact]
    public void WhileARunWorksTheTimersAreResetOnceASecond()
    {
        var keeper = new StayActive();
        var resets = 0;
        foreach (var ms in new[] { 0, 16, 32, 990, 1000, 1500, 2001 })
            if (keeper.Due(Start.AddMilliseconds(ms), Working)) resets++;
        Assert.Equal(3, resets);
    }

    [Fact]
    public void NothingIsResetWhenTheSettingIsOff()
    {
        var keeper = new StayActive();
        for (var i = 0; i < 10; i++) Assert.False(keeper.Due(Start.AddSeconds(i), Working with { Enabled = false }));
    }

    [Fact]
    public void NothingIsResetWhileLoggedOutOrLoading()
    {
        var keeper = new StayActive();
        Assert.False(keeper.Due(Start, Working with { LoggedIn = false }));
        Assert.False(keeper.Due(Start.AddSeconds(1), Working with { Loading = true }));
        Assert.True(keeper.Due(Start.AddSeconds(2), Working));
    }

    [Fact]
    public void AnIdlePlayerIsLeftToTheGamesOwnTimer()
    {
        var keeper = new StayActive();
        for (var i = 0; i < 600; i++) Assert.False(keeper.Due(Start.AddSeconds(i), Working with { Working = false }));
    }

    [Fact]
    public void ProvenancesOwnMovementCountsForAFewSecondsAfterItMovedTheCharacter()
    {
        var keeper = new StayActive();
        var idle = Working with { Working = false };
        Assert.True(keeper.Due(Start.AddSeconds(1), idle with { MovedByUs = Start.AddMilliseconds(900) }));
        Assert.True(keeper.Due(Start.AddSeconds(2), idle with { MovedByUs = Start.AddMilliseconds(900) }));
        Assert.False(keeper.Due(Start.AddSeconds(5), idle with { MovedByUs = Start.AddMilliseconds(900) }));
    }

    [Fact]
    public void ACharacterAlreadyAwayIsNeverTouchedAndWorkResumesOnceTheyAreBack()
    {
        var keeper = new StayActive();
        for (var i = 0; i < 60; i++) Assert.False(keeper.Due(Start.AddSeconds(i), Working with { Away = true }));
        Assert.True(keeper.Due(Start.AddSeconds(60), Working));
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
            if (keeper.Due(now, Working with { Working = working })) idleSeconds = 0;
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
