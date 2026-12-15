using System.Collections.Generic;
using System.Linq;
using Provenance.Modules.Levequests.Logic;
using Xunit;

namespace Provenance.Tests;

public sealed class LeveStartTests
{
    private const uint Cul = 15, Crp = 8;
    private static readonly Dictionary<(uint, bool), int> NoneReserved = new();

    private static LeveInfo Leve(uint id, uint job, int sets, int cost, params LeveSlot[] slots) => new(id, job, 50, slots, sets, cost, 1000, 100);
    private static BagStack Stack(int key, uint item, int count, bool hq = false, bool locked = false) => new(key, item, hq, count, locked);

    [Fact]
    public void Coffee_biscuits_for_two_of_three_sets_refuse_to_start_and_name_what_is_missing()
    {
        // CUL 1477: three per set, three sets; the bags hold six.
        var leve = Leve(1477, Cul, 3, 1, new LeveSlot(4000, 3, false));
        var start = LeveStart.Check(leve, sets: 3, [Stack(1, 4000, 6)], NoneReserved);

        Assert.False(start.CanStart);
        Assert.Equal(3, start.Missing[4000]);
    }

    [Fact]
    public void Coffee_biscuits_for_all_three_sets_start_and_reserve_nine()
    {
        var leve = Leve(1477, Cul, 3, 1, new LeveSlot(4000, 3, false));
        var start = LeveStart.Check(leve, sets: 3, [Stack(1, 4000, 5), Stack(2, 4000, 4)], NoneReserved);

        Assert.True(start.CanStart);
        Assert.Empty(start.Missing);
        Assert.Equal(9, start.Reserve[(4000, false)]);
    }

    [Fact]
    public void Three_identical_rods_with_one_protected_copy_are_one_short()
    {
        // CRP 918: three identical slots; three copies in the bags, one of them protected (a gearset's).
        var leve = Leve(918, Crp, 1, 10, new LeveSlot(5000, 1, false), new LeveSlot(5000, 1, false), new LeveSlot(5000, 1, false));
        var bags = new[] { Stack(1, 5000, 1, locked: true), Stack(2, 5000, 1), Stack(3, 5000, 1) };

        var start = LeveStart.Check(leve, sets: 1, bags, NoneReserved);

        Assert.False(start.CanStart);
        Assert.Equal(1, start.Missing[5000]);
    }

    [Fact]
    public void Three_identical_rods_with_a_fourth_copy_start_without_the_protected_one()
    {
        var leve = Leve(918, Crp, 1, 10, new LeveSlot(5000, 1, false), new LeveSlot(5000, 1, false), new LeveSlot(5000, 1, false));
        var bags = new[] { Stack(1, 5000, 1, locked: true), Stack(2, 5000, 1), Stack(3, 5000, 1), Stack(4, 5000, 1) };

        var start = LeveStart.Check(leve, sets: 1, bags, NoneReserved);

        Assert.True(start.CanStart);
        Assert.Equal(3, start.Reserve[(5000, false)]);
    }

    [Fact]
    public void What_another_activity_holds_counts_as_missing()
    {
        var leve = Leve(1477, Cul, 1, 1, new LeveSlot(4000, 3, false));
        var start = LeveStart.Check(leve, sets: 1, [Stack(1, 4000, 3)], new Dictionary<(uint, bool), int> { [(4000, false)] = 1 });

        Assert.False(start.CanStart);
        Assert.Equal(1, start.Missing[4000]);
    }

    [Fact]
    public void Normal_copies_go_first_and_high_quality_fills_the_rest()
    {
        var leve = Leve(1477, Cul, 1, 1, new LeveSlot(4000, 3, false));
        var start = LeveStart.Check(leve, sets: 1, [Stack(1, 4000, 2, hq: true), Stack(2, 4000, 2)], NoneReserved);

        Assert.True(start.CanStart);
        Assert.Equal(2, start.Reserve[(4000, false)]);
        Assert.Equal(1, start.Reserve[(4000, true)]);
    }
}
