using TableUI.Logic;
using Tenpai.Logic;
using Xunit;

public class ReadoutTests
{
    [Theory]
    [InlineData("25000", 25000)]
    [InlineData("25,000", 25000)]
    [InlineData("25.000", 25000)]
    [InlineData("-1200", -1200)]
    [InlineData("−1,200", -1200)]
    [InlineData(" 0 ", 0)]
    [InlineData("+3,400", 3400)]
    public void APanelScoreIsAWholeNumber(string shown, int value)
    {
        Assert.Equal(value, Readout.Number(shown));
    }

    [Theory]
    [InlineData("")]
    [InlineData("East 1")]
    [InlineData("25,00")]
    [InlineData("1,2345")]
    [InlineData("12-3")]
    [InlineData("99999999999")]
    public void TextThatIsNotJustANumberIsNotAScore(string shown)
    {
        Assert.Null(Readout.Number(shown));
    }

    [Fact]
    public void ARatingIsReadAfterTheSheetsLabelInEitherLanguage()
    {
        Assert.Equal(1633, Readout.Labelled("Rtg: 1633", "Rtg: "));
        Assert.Equal(1633, Readout.Labelled("RTG: 1,633", "Rtg: "));
        Assert.Equal(1580, Readout.Labelled("Wtg.: 1580", "Wtg.: "));
        Assert.Equal(1702, Readout.Labelled("Rating: 1702", "Rating: "));
        Assert.Null(Readout.Labelled("Rank 3", "Rtg: "));
        Assert.Null(Readout.Labelled("Rtg: ", "Rtg: "));
        Assert.Null(Readout.Labelled("1633", ""));
    }

    [Fact]
    public void TheProbeLogsNumbersAndTheGamesOwnLabelsButHidesAnyOtherText()
    {
        var labels = Readout.Labels(["Rtg: ", "East 1", "Time remaining: :"]);
        Assert.Equal("25,000", Readout.Safe("25,000", labels));
        Assert.Equal("Rtg: 1633", Readout.Safe("Rtg: 1633", labels));
        Assert.Equal("East 1", Readout.Safe("East 1", labels));
        Assert.Equal("Time remaining: 0:12", Readout.Safe("Time remaining: 0:12", labels));
        Assert.Equal("(text, 11 chars)", Readout.Safe("Aldo Mint 3", labels));
        Assert.Equal("(text, 9 chars)", Readout.Safe("Aldo Mint", labels));
    }

    [Fact]
    public void PlacementIsHowManyScoredMorePlusOneAndUnknownOnATie()
    {
        Assert.Equal(1, MahjongStats.Placement(40000, [20000, 25000, 15000]));
        Assert.Equal(3, MahjongStats.Placement(20000, [40000, 25000, 15000]));
        Assert.Equal(4, MahjongStats.Placement(-100, [40000, 25000, 35100]));
        Assert.Null(MahjongStats.Placement(25000, [25000, 30000, 20000]));
        Assert.Null(MahjongStats.Placement(25000, [30000, 20000]));
    }
}

public sealed class ProbeKeyTests
{
    [Fact]
    public void AMovedWindowOrTheDutyClockIsNoNewProbeLine()
    {
        string a = "#44/13/3=025000@1001,697; #15=Time remaining until new hand: 79 \nminutes@1925,443; #94=Time until next hand: 0:29@1220,883; ";
        string b = "#44/13/3=025000@860,687; #15=Time remaining until new hand: 78 \nminutes@1784,429; #94=Time until next hand: 0:27@1220,883; ";
        Assert.Equal(TableUI.Logic.Readout.ProbeKey(a, "15"), TableUI.Logic.Readout.ProbeKey(b, "15"));
        Assert.NotEqual(TableUI.Logic.Readout.ProbeKey(a, "15"), TableUI.Logic.Readout.ProbeKey(a.Replace("025000", "024191"), "15"));
        Assert.DoesNotContain("79", TableUI.Logic.Readout.ProbeKey(a, "15"));
    }
}
