using Provenance.Core.Logic.Gathering;
using Xunit;

namespace Provenance.Tests;

public class NodeBonusTextTests
{
    [Fact]
    public void Flat_yield_bonus_names_the_stat_threshold()
        => Assert.Equal(new[] { "+1 yield at Gathering stat 34 or more" }, NodeBonusText.Lines(new[] { new NodeBonusRow(14, 34, 0, 14, 1, 0) }));

    [Fact]
    public void Boon_bonus_is_a_percentage_on_perception()
        => Assert.Equal(new[] { "+40% boon chance at Perception stat 1,200 or more" }, NodeBonusText.Lines(new[] { new NodeBonusRow(15, 1200, 0, 22, 40, 0) }));

    [Fact]
    public void Scaled_bonus_gives_both_ends()
        => Assert.Equal(new[] { "+20% to +60% boon chance as Perception stat rises from 3,139 to 4,049" },
            NodeBonusText.Lines(new[] { new NodeBonusRow(15, 3139, 4049, 23, 20, 60) }));

    [Fact]
    public void Integrity_goes_by_max_gp()
        => Assert.Equal(new[] { "+1 to +2 integrity as max GP rises from 591 to 621" },
            NodeBonusText.Lines(new[] { new NodeBonusRow(19, 591, 621, 19, 1, 2) }));

    [Fact]
    public void Unknown_rows_and_empty_rows_are_left_out_and_repeats_shown_once()
    {
        var rows = new[]
        {
            new NodeBonusRow(0, 0, 0, 0, 0, 0), new NodeBonusRow(3, 30, 0, 18, 1, 0), new NodeBonusRow(14, 34, 0, 14, 1, 0), new NodeBonusRow(14, 34, 0, 14, 1, 0),
        };
        Assert.Equal(new[] { "+1 yield at Gathering stat 34 or more" }, NodeBonusText.Lines(rows));
    }

    [Fact]
    public void Lines_come_in_a_fixed_order_yield_integrity_boon()
    {
        var rows = new[] { new NodeBonusRow(15, 100, 0, 22, 10, 0), new NodeBonusRow(19, 500, 0, 18, 1, 0), new NodeBonusRow(14, 100, 0, 14, 1, 0) };
        var lines = NodeBonusText.Lines(rows);
        Assert.Collection(lines, a => Assert.Contains("yield", a), b => Assert.Contains("integrity", b), c => Assert.Contains("boon", c));
    }
}
