using System;
using Provenance.Modules.Sightseeing.Logic;
using Xunit;

namespace Provenance.Tests;

public class ClassReturnTests
{
    private static readonly DateTime T0 = new(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc);
    private const uint Miner = 16, Paladin = 19, Warrior = 21;

    private static ClassReturn Return() => new(Miner, 7, Paladin, T0);
    private static ReturnView On(uint job, bool safe = true) => new(job, safe, true, false, true);

    [Fact]
    public void PutsTheSavedGearsetOnOnceSafeAndChecksTheClassAfterwards()
    {
        var r = Return();
        Assert.Equal(7, r.Gearset);
        Assert.Equal(ReturnDo.Wait, r.Next(On(Paladin, safe: false), T0));
        Assert.Equal(ReturnDo.Equip, r.Next(On(Paladin), T0.AddSeconds(1)));
        r.Pressed(T0.AddSeconds(1));
        Assert.Equal(ReturnDo.Wait, r.Next(On(Paladin), T0.AddSeconds(2)));
        Assert.Equal(ReturnDo.Done, r.Next(On(Miner), T0.AddSeconds(2)));
    }

    [Fact]
    public void APressThatDidntTakeIsTriedAgainThenThePlayerIsTold()
    {
        var r = Return();
        for (var i = 0; i < ClassReturn.MaxPresses; i++)
        {
            var at = T0.AddSeconds(i * 3);
            Assert.Equal(ReturnDo.Equip, r.Next(On(Paladin), at));
            r.Pressed(at);
        }
        Assert.Equal(ReturnDo.Tell, r.Next(On(Paladin), T0.AddSeconds(20)));
    }

    [Fact]
    public void NoSafeMomentWithinTheLimitTellsThePlayer()
    {
        var r = Return();
        Assert.Equal(ReturnDo.Wait, r.Next(On(Paladin, safe: false), T0.AddMinutes(2)));
        Assert.Equal(ReturnDo.Tell, r.Next(On(Paladin, safe: false), T0 + ClassReturn.Limit));
    }

    [Fact]
    public void AnotherCharacterAnotherRunOrALostGearsetTellsThePlayer()
    {
        Assert.Equal(ReturnDo.Tell, Return().Next(On(Paladin) with { SameCharacter = false }, T0));
        Assert.Equal(ReturnDo.Tell, Return().Next(On(Paladin) with { OtherRun = true }, T0));
        Assert.Equal(ReturnDo.Tell, Return().Next(On(Paladin) with { GearsetHolds = false }, T0));
    }

    [Fact]
    public void TheLimitRunsFromTheHandOverNotFromTheChange()
    {
        var r = Return();
        r.HandedOver(T0.AddMinutes(10));
        Assert.Equal(ReturnDo.Equip, r.Next(On(Paladin), T0.AddMinutes(11)));
        var waiting = Return();
        waiting.HandedOver(T0.AddMinutes(10));
        Assert.Equal(ReturnDo.Wait, waiting.Next(On(Paladin, safe: false), T0.AddMinutes(10) + ClassReturn.Limit - TimeSpan.FromSeconds(1)));
        Assert.Equal(ReturnDo.Tell, waiting.Next(On(Paladin, safe: false), T0.AddMinutes(10) + ClassReturn.Limit));
    }

    [Fact]
    public void ALostGearsetIsSaidSoTheMessageCanNameIt()
    {
        var lost = Return();
        lost.Next(On(Paladin) with { GearsetHolds = false }, T0);
        Assert.True(lost.GearsetGone);
        var other = Return();
        other.Next(On(Paladin) with { OtherRun = true }, T0);
        Assert.False(other.GearsetGone);
    }

    [Fact]
    public void AClassThePlayerChangedToThemselvesIsLeftAlone()
        => Assert.Equal(ReturnDo.Drop, Return().Next(On(Warrior), T0));
}
