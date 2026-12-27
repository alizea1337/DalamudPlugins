using System;
using Provenance.Core.Logic.Gathering;
using Xunit;

namespace Provenance.Tests;

/// <summary>Repairs between gathering points and fishing holes (owner, 2026-12-27).</summary>
public class FieldRepairTests
{
    private static readonly DateTime Now = new(2026, 12, 27, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(20, 19.9f, true)]
    [InlineData(20, 20f, false)]
    [InlineData(0, 0f, false)] // 0: repairs are off
    public void Gear_is_repaired_once_a_piece_is_below_the_setting(int threshold, float condition, bool due)
        => Assert.Equal(due, new FieldRepair().Due(threshold, condition, Now));

    [Fact]
    public void A_repair_that_failed_is_left_alone_for_a_while_so_the_gathering_goes_on()
    {
        var repair = new FieldRepair();
        repair.Failed(Now);

        Assert.False(repair.Due(20, 5, Now.AddMinutes(29)));
        Assert.True(repair.Due(20, 5, Now.AddMinutes(30)));
    }
}
