using System;
using Provenance.Modules.Sightseeing.Logic;
using Xunit;

namespace Provenance.Tests;

public class ClassReturnTests
{
    private static readonly DateTime T0 = new(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Settled = T0 + ClassReturn.Settle;
    private const uint Carpenter = 8, Miner = 16, Paladin = 19, Warrior = 21;

    /// <summary>A run that started on Miner in gearset 7 and is over at T0.</summary>
    private static ClassReturn Ended(uint job = Miner, int gearset = 7)
    {
        var r = new ClassReturn(job, gearset);
        r.HandedOver(T0);
        return r;
    }

    private static ReturnView On(uint job, bool safe = true) => new(true, job, safe, true, false, true);

    [Fact]
    public void NothingHappensWhileTheRunIsStillOn()
        => Assert.Equal(ReturnDo.Wait, new ClassReturn(Miner, 7).Next(On(Paladin), T0.AddMinutes(30)));

    [Fact]
    public void PutsTheStartingGearsetOnOnceSafeAndChecksTheClassAfterwards()
    {
        var r = Ended();
        Assert.Equal(ReturnDo.Wait, r.Next(On(Paladin, safe: false), Settled));
        Assert.Equal(ReturnDo.Equip, r.Next(On(Paladin), Settled.AddSeconds(1)));
        r.Pressed(Settled.AddSeconds(1));
        Assert.Equal(ReturnDo.Wait, r.Next(On(Paladin), Settled.AddSeconds(2)));
        Assert.Equal(ReturnDo.Done, r.Next(On(Miner), Settled.AddSeconds(2)));
    }

    [Fact]
    public void AClassNeverChangedEndsWithNothingPressed()
    {
        var r = Ended();
        Assert.Equal(ReturnDo.Done, r.Next(On(Miner), Settled));
        Assert.Equal(0, r.Presses);
    }

    [Fact]
    public void AResumedQuestPlayedOnItsAcceptClassStillGoesBack()
    {
        // Resumed on Miner (nothing pressed by the run); the engine put on the class the quest was accepted as.
        var r = Ended();
        Assert.Equal(ReturnDo.Equip, r.Next(On(Paladin), Settled));
    }

    [Fact]
    public void AnEndWhileAChangeIsOnItsWayWaitsForItToLand()
    {
        // The run pressed Paladin's gearset just before it ended: the class is still Miner for a moment.
        var r = Ended();
        Assert.Equal(ReturnDo.Wait, r.Next(On(Miner), T0.AddSeconds(1)));
        Assert.Equal(ReturnDo.Equip, r.Next(On(Paladin), Settled));
    }

    [Fact]
    public void AStopMidFightOnACrafterPutsTheCrafterBackOnceTheFightIsOver()
    {
        // Accepted as Carpenter; the engine fought on Warrior and the player stopped it in the fight.
        var r = Ended(Carpenter, 2);
        Assert.Equal(ReturnDo.Wait, r.Next(On(Warrior, safe: false), Settled));
        Assert.Equal(ReturnDo.Equip, r.Next(On(Warrior), Settled.AddSeconds(20)));
        r.Pressed(Settled.AddSeconds(20));
        Assert.Equal(ReturnDo.Done, r.Next(On(Carpenter), Settled.AddSeconds(21)));
    }

    [Fact]
    public void AClassThePlayerChangesToAfterTheEndIsLeftAlone()
    {
        var r = Ended();
        Assert.Equal(ReturnDo.Wait, r.Next(On(Paladin, safe: false), Settled));
        Assert.Equal(ReturnDo.Drop, r.Next(On(Warrior), Settled.AddSeconds(5)));
    }

    [Fact]
    public void APressThatDidntTakeIsTriedAgainThenThePlayerIsTold()
    {
        var r = Ended();
        for (var i = 0; i < ClassReturn.MaxPresses; i++)
        {
            var at = Settled.AddSeconds(i * 4);
            Assert.Equal(ReturnDo.Equip, r.Next(On(Paladin), at));
            r.Pressed(at);
        }
        Assert.Equal(ReturnDo.Tell, r.Next(On(Paladin), Settled.AddSeconds(20)));
    }

    [Fact]
    public void NoSafeMomentWithinTheLimitFromTheEndTellsThePlayer()
    {
        var late = new ClassReturn(Miner, 7);
        late.HandedOver(T0.AddMinutes(10));
        Assert.Equal(ReturnDo.Wait, late.Next(On(Paladin, safe: false), T0.AddMinutes(10) + ClassReturn.Limit - TimeSpan.FromSeconds(1)));
        Assert.Equal(ReturnDo.Tell, late.Next(On(Paladin, safe: false), T0.AddMinutes(10) + ClassReturn.Limit));
    }

    [Fact]
    public void TheLimitStopsWhileLoggedOutAndStartsAgainAtTheLogin()
    {
        var r = Ended();
        Assert.Equal(ReturnDo.Wait, r.Next(default, T0.AddMinutes(1)));
        Assert.Equal(ReturnDo.Wait, r.Next(default, T0.AddMinutes(20)));
        var back = T0.AddMinutes(20);
        Assert.Equal(ReturnDo.Wait, r.Next(On(Paladin), back));
        Assert.Equal(ReturnDo.Equip, r.Next(On(Paladin), back + ClassReturn.Settle));
    }

    [Fact]
    public void AnotherCharacterAnotherRunOrNoGearsetTellsThePlayer()
    {
        Assert.Equal(ReturnDo.Tell, Ended().Next(On(Paladin) with { SameCharacter = false }, Settled));
        var other = Ended();
        Assert.Equal(ReturnDo.Tell, other.Next(On(Paladin) with { OtherRun = true }, Settled));
        Assert.False(other.NoGearset);
        var lost = Ended();
        Assert.Equal(ReturnDo.Tell, lost.Next(On(Paladin) with { GearsetHolds = false }, Settled));
        Assert.True(lost.NoGearset);
        var none = Ended(gearset: -1);
        Assert.Equal(ReturnDo.Tell, none.Next(On(Paladin), Settled));
        Assert.True(none.NoGearset);
        Assert.Equal(ReturnDo.Done, Ended(gearset: -1).Next(On(Miner), Settled));
    }
}
