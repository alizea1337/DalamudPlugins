using Tenpai.Logic;
using Xunit;

namespace Tenpai.Tests;

public class RiskTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 3)]
    [InlineData(4, 0)]
    [InlineData(-1, 0)]
    public void TheGamesGemPartGivesItsRisk(int part, int risk) => Assert.Equal(risk, Risk.Level(part));

    private static Discard Move(int index) => new(index, 1, 4, [], false);

    [Fact]
    public void ALowerRiskDiscardIsTheFirstRankedOneTheGameMarksLower()
    {
        // Slot numbers differ from positions after a call: risks follow the number.
        Slot[] slots = [new(0, 76001), new(1, 76002), new(5, 76003), new(13, 76004)];
        int[] risks = new int[14];
        risks[0] = 3; risks[1] = 3; risks[5] = 1;
        Assert.Equal(3, Risk.Lower(slots, [Move(0), Move(1), Move(3), Move(2)], risks)!.Index);
        Assert.Equal(2, Risk.Lower(slots, [Move(0), Move(2), Move(3)], risks)!.Index);
        // Nothing to say when the advised tile is unmarked, or nothing ranked is lower.
        Assert.Null(Risk.Lower(slots, [Move(3), Move(0)], risks));
        Assert.Null(Risk.Lower(slots, [Move(0), Move(1)], risks));
        Assert.Null(Risk.Lower(slots, [], risks));
        Assert.Null(Risk.Lower(slots, [Move(0), Move(3)], []));
    }
}
