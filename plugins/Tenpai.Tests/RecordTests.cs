using TableUI.Logic;
using Tenpai.Logic;
using Xunit;

public class RecordTests
{
    private const long Day = 86400;
    private const long Now = 1_800_000_000;

    [Fact]
    public void SevenDaysMeansTheLastSevenTimesTwentyFourHoursUpToNow()
    {
        Assert.True(Records.Within(Now - 7 * Day, Now, 7));
        Assert.False(Records.Within(Now - 7 * Day - 1, Now, 7));
        Assert.True(Records.Within(Now, Now, 7));
        // All time keeps everything, however old.
        Assert.True(Records.Within(1, Now, 0));
    }

    [Fact]
    public void ALineWrittenIsReadBackTheSame()
    {
        var match = new MahjongMatch { Character = 42, At = Now, Duty = 767, Ranked = true, Autoplay = true, End = 1, Placement = 2, Points = 31200, RatingBefore = 1633 };
        var line = Records.Line(match);
        Assert.Equal(match, Records.Parse<MahjongMatch>(line));
        Assert.DoesNotContain('\n', line);
    }

    [Fact]
    public void AValueThatWasNotReadStaysUnreadInsteadOfBecomingZero()
    {
        var line = Records.Line(new MahjongMatch { Character = 42, At = Now });
        var back = Records.Parse<MahjongMatch>(line)!;
        Assert.Null(back.Placement);
        Assert.Null(back.Points);
        Assert.Null(back.Hands);
        Assert.DoesNotContain("\"p\"", line);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{\"v\":1,\"c\":42,\"t\":18000")]
    [InlineData("{\"v\":9,\"c\":42,\"t\":1800000000}")]
    [InlineData("{\"v\":1,\"c\":0,\"t\":1800000000}")]
    [InlineData("{\"v\":1,\"c\":42,\"t\":0}")]
    [InlineData("{\"v\":1,\"c\":42,\"t\":1800000000,\"p\":\"first\"}")]
    [InlineData("[1,2,3]")]
    public void ACorruptOrUnknownLineIsSkipped(string line)
    {
        Assert.Null(Records.Parse<MahjongMatch>(line));
    }

    [Fact]
    public void ClearingRemovesOnlyThisCharactersLinesAndKeepsEverythingElseAsItWas()
    {
        string mine = Records.Line(new MahjongMatch { Character = 42, At = Now });
        string theirs = Records.Line(new MahjongMatch { Character = 7, At = Now });
        string[] lines = [mine, "garbage", theirs, "", mine, "{\"v\":9,\"c\":42,\"t\":5}"];
        Assert.Equal(["garbage", theirs, "", "{\"v\":9,\"c\":42,\"t\":5}"], Records.Without<MahjongMatch>(lines, 42));
    }
}

public class MahjongStatsTests
{
    private const long Day = 86400;
    private const long Now = 1_800_000_000;

    private static MahjongMatch Match(long daysAgo, bool ranked = true, bool autoplay = false, int? place = null, int? points = null,
        int? before = null, int? after = null, int minute = 0) =>
        new() { Character = 42, At = Now - daysAgo * Day + minute * 60, Ranked = ranked, Autoplay = autoplay, Placement = place, Points = points, RatingBefore = before, RatingAfter = after };

    [Fact]
    public void OnlyMatchesInThePeriodCountAndRankedAndAutoplayAreCountedApart()
    {
        MahjongMatch[] matches = [Match(20), Match(3, ranked: false, autoplay: true), Match(2, autoplay: true), Match(1)];
        var week = MahjongStats.Summarise(matches, Now, 7);
        Assert.Equal(3, week.Matches);
        Assert.Equal(2, week.Ranked);
        Assert.Equal(1, week.Unranked);
        Assert.Equal(2, week.Autoplay);
        Assert.Equal(1, week.Player);
        Assert.Equal(4, MahjongStats.Summarise(matches, Now, 0).Matches);
    }

    [Fact]
    public void AveragesCountOnlyTheMatchesWhereTheValueWasRead()
    {
        MahjongMatch[] matches = [Match(1, place: 1, points: 40000), Match(1, place: 4, points: 10000), Match(1), Match(1, place: 2)];
        var summary = MahjongStats.Summarise(matches, Now, 7);
        Assert.Equal(7 / 3.0, summary.AveragePlace!.Value, 6);
        Assert.Equal(25000, summary.AveragePoints!.Value, 6);
        Assert.Equal([1, 1, 0, 1], summary.Places);
        var none = MahjongStats.Summarise([Match(1)], Now, 7);
        Assert.Null(none.AveragePlace);
        Assert.Null(none.AveragePoints);
    }

    [Fact]
    public void TheRatingRunsFromTheFirstReadingToTheLastAndEachMatchBetweenCounts()
    {
        MahjongMatch[] matches = [Match(3, before: 1600), Match(2, before: 1620), Match(1, before: 1610, after: 1650)];
        var rating = MahjongStats.Summarise(matches, Now, 7).Rating!;
        Assert.Equal(1600, rating.Start);
        Assert.Equal(1650, rating.End);
        Assert.Equal(50, rating.Change);
        Assert.Equal(50 / 3.0, rating.PerMatch!.Value, 6);
        Assert.Equal([1600, 1620, 1610, 1650], rating.Trend);
    }

    [Fact]
    public void ARatingReadOnlyAtTheStartOfEachMatchCountsTheMatchesBetweenTheReadings()
    {
        MahjongMatch[] matches = [Match(2, before: 1600), Match(1, before: 1640)];
        var rating = MahjongStats.Summarise(matches, Now, 7).Rating!;
        Assert.Equal(40, rating.Change);
        Assert.Equal(40.0, rating.PerMatch!.Value, 6);
    }

    [Fact]
    public void OneReadingGivesTheRatingButNoChangeOrTrendAndUnrankedMatchesLeaveItAlone()
    {
        MahjongMatch[] matches = [Match(2, ranked: false, before: 1200), Match(1, before: 1600)];
        var rating = MahjongStats.Summarise(matches, Now, 7).Rating!;
        Assert.Equal(1600, rating.Start);
        Assert.Equal(1600, rating.End);
        Assert.Null(rating.PerMatch);
        Assert.Empty(rating.Trend);
        Assert.Null(MahjongStats.Summarise([Match(1)], Now, 7).Rating);
    }

    [Fact]
    public void HandValuesStayHiddenUntilTheyWereRead()
    {
        Assert.Null(MahjongStats.Summarise([Match(1)], Now, 7).Hands);
        MahjongMatch read = Match(1) with { Hands = 8, Ron = 1, Tsumo = 1, DealIns = 2, Riichi = 4, Pon = 3, Chi = 1, Kan = 0 };
        var hands = MahjongStats.Summarise([read, Match(1)], Now, 7).Hands!;
        Assert.Equal(8, hands.Hands);
        Assert.Equal(0.25, hands.WinRate, 6);
        Assert.Equal(1, hands.Ron);
        Assert.Equal(1, hands.Tsumo);
        Assert.Equal(0.25, hands.DealInRate, 6);
        Assert.Equal(0.5, hands.RiichiRate, 6);
        Assert.Equal((3, 1, 0), (hands.Pon, hands.Chi, hands.Kan));
    }

    [Fact]
    public void RankedIsTheNoviceAndAdvancedEntriesOnly()
    {
        Assert.True(MahjongStats.IsRanked(643));
        Assert.True(MahjongStats.IsRanked(767));
        Assert.False(MahjongStats.IsRanked(645));
        Assert.False(MahjongStats.IsRanked(0));
    }
}
