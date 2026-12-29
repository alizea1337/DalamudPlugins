using System;
using Provenance.Core.Logic.Crafting;
using Xunit;

namespace Provenance.Tests;

/// <summary>After a change of class, repairs and materia wait until they would read the new class's gear.</summary>
public sealed class GearChangeTests
{
    // Main hand, off hand (HQ, saved as its id plus 1,000,000), head, an empty slot.
    private static readonly uint[] Saved = [100, 1_000_200, 300, 0];

    [Fact]
    public void Goes_on_at_once_when_all_of_the_new_gear_is_on()
    {
        Assert.True(GearChange.Settled(Saved, [100, 1_000_200, 300, 0], TimeSpan.Zero, out var allOn));
        Assert.True(allOn);
        // On at the last look, too.
        Assert.True(GearChange.Settled(Saved, [100, 1_000_200, 300, 0], TimeSpan.FromSeconds(0.8), out allOn));
        Assert.True(allOn);
    }

    [Fact]
    public void Gear_without_a_tool_isnt_the_new_gear()
        => Assert.False(GearChange.Settled([0, 200, 300, 0], [0, 200, 300, 0], TimeSpan.Zero, out _));

    [Theory]
    [InlineData(99u, 1_000_200u, 300u, 0u)]    // the old class's tool
    [InlineData(100u, 1_000_200u, 299u, 0u)]   // the new tool is on, the old class's hat still is too
    [InlineData(100u, 1_000_200u, 300u, 400u)] // an old piece in a slot the gearset leaves empty
    [InlineData(100u, 200u, 300u, 0u)]         // the NQ piece of the same item
    public void Gear_of_the_class_before_is_waited_out_for_eight_tenths_of_a_second(uint mainHand, uint offHand, uint head, uint last)
    {
        uint[] worn = [mainHand, offHand, head, last];
        Assert.False(GearChange.Settled(Saved, worn, TimeSpan.Zero, out _));
        Assert.False(GearChange.Settled(Saved, worn, TimeSpan.FromSeconds(0.7), out _));
        Assert.True(GearChange.Settled(Saved, worn, TimeSpan.FromSeconds(0.8), out var allOn));
        Assert.False(allOn);
    }

    [Fact]
    public void Gear_that_cant_be_compared_waits_the_whole_time()
    {
        Assert.False(GearChange.Settled([], [], TimeSpan.FromSeconds(0.7), out _));
        Assert.False(GearChange.Settled([0, 0, 0, 0], [100, 0, 0, 0], TimeSpan.FromSeconds(0.7), out _));
        Assert.True(GearChange.Settled([], [], TimeSpan.FromSeconds(0.8), out var allOn));
        Assert.False(allOn);
    }
}
