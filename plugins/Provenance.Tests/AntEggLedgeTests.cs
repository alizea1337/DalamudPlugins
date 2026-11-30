using System;
using System.Numerics;
using Provenance.Core.Logic.Gathering;
using Xunit;

namespace Provenance.Tests;

public sealed class AntEggLedgeTests
{
    [Fact]
    public void The_bank_is_an_offset_only_for_the_recorded_egg_point_and_position()
    {
        var actor = new Vector3(263.7f, -15.7f, 659.7f);
        Assert.Equal(new Vector3(265f, -18.2f, 662.8f), AntEggLedge.StandFor(33003, actor));
        Assert.Null(AntEggLedge.StandFor(33004, actor));
        Assert.Null(AntEggLedge.StandFor(33003, actor + 2f * Vector3.UnitZ));
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(null, true, false)]
    [InlineData(true, false, false)]
    public void The_rocky_spawn_can_open_from_the_bank_only_with_game_reach_and_clear_sight(bool? allowed, bool clear, bool expected)
    {
        var actor = new Vector3(263.7f, -15.7f, 659.7f);
        var feet = new Vector3(265f, -18.2f, 662.8f);

        Assert.Equal(expected, AntEggLedge.CanOpen(33003, actor, feet, true, () => allowed, (from, to) =>
        {
            Assert.Equal(feet + Vector3.UnitY, from);
            Assert.Equal(actor + Vector3.UnitY, to);
            return clear;
        }));
    }

    [Fact]
    public void Other_nodes_in_flight_or_short_of_the_bank_keep_the_normal_gathering_margin()
    {
        var actor = new Vector3(263.7f, -15.7f, 659.7f);
        var bank = new Vector3(265f, -18.2f, 662.8f);
        var landing = new Vector3(263.980f, -18.876f, 666.020f);
        static bool? UnexpectedCheck() => throw new InvalidOperationException("The game should only be asked at the measured bank.");
        static bool Clear(Vector3 from, Vector3 to) => true;

        Assert.False(AntEggLedge.CanOpen(33004, actor, bank, true, UnexpectedCheck, Clear));
        Assert.False(AntEggLedge.CanOpen(33003, actor + 5 * Vector3.UnitY, bank, true, UnexpectedCheck, Clear));
        Assert.False(AntEggLedge.CanOpen(33003, actor, bank, false, UnexpectedCheck, Clear));
        Assert.False(AntEggLedge.CanOpen(33003, actor, bank + 0.51f * Vector3.UnitZ, true, UnexpectedCheck, Clear));
        Assert.False(AntEggLedge.CanOpen(33003, actor, landing, true, UnexpectedCheck, Clear));
    }
}
