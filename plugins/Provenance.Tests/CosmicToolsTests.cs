using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Modules.Cosmic.Logic;
using Xunit;

namespace Provenance.Tests;

public class CosmicToolsTests
{
    [Theory]
    [InlineData(UpgradeBox.Unticked, false, ToolConfirmation.Tick)]
    [InlineData(UpgradeBox.Unticked, true, ToolConfirmation.Tick)]
    [InlineData(UpgradeBox.Ticked, false, ToolConfirmation.Wait)]
    [InlineData(UpgradeBox.Ticked, true, ToolConfirmation.Confirm)]
    [InlineData(UpgradeBox.Hidden, false, ToolConfirmation.Wait)]
    [InlineData(UpgradeBox.Hidden, true, ToolConfirmation.Confirm)]
    [InlineData(UpgradeBox.Unavailable, true, ToolConfirmation.Wait)]
    public void ResearchingwaysKnownQuestionWaitsForTheTickAndAnAvailableYes(
        UpgradeBox box, bool yesReady, ToolConfirmation expected)
        => Assert.Equal(expected, CosmicTools.Confirmation(box, yesReady));

    /// <summary>The first stages of the game's table (WKSCosmoToolDataAmount row 1), types I to VII.</summary>
    private static readonly ToolTable Table = new(
        new[]
        {
            new[] { 0, 0, 0, 0, 0, 0, 0 },
            new[] { 200, 0, 0, 0, 0, 0, 0 },
            new[] { 500, 0, 0, 0, 0, 0, 0 },
            new[] { 700, 300, 0, 0, 0, 0, 0 },
            new[] { 1000, 800, 0, 0, 0, 0, 0 },
            new[] { 1300, 1200, 500, 0, 0, 0, 0 },
        },
        new[]
        {
            new[] { 500, 0, 0, 0, 0, 0, 0 },
            new[] { 800, 0, 0, 0, 0, 0, 0 },
            new[] { 1000, 1000, 0, 0, 0, 0, 0 },
            new[] { 1500, 1500, 0, 0, 0, 0, 0 },
            new[] { 2000, 2000, 1500, 0, 0, 0, 0 },
            new[] { 2500, 2500, 2000, 0, 0, 0, 0 },
        });

    private static ToolProgress Tool(int held, params int[] current)
        => new(8, held, 5, current.Concat(new int[CosmicTools.Types]).Take(CosmicTools.Types).ToArray());

    private static ResearchGain[] Pays(params (int Type, int Amount)[] gains) => gains.Select(g => new ResearchGain(8, g.Type, g.Amount)).ToArray();

    [Fact]
    public void ReadyOnceEveryTypeMeetsTheNextStage()
    {
        Assert.False(CosmicTools.Ready(Tool(2, 700, 299), Table));
        Assert.True(CosmicTools.Ready(Tool(2, 700, 300), Table));
        // The next stage isn't open yet (a later planet opens it): not ready, however much research there is.
        Assert.False(CosmicTools.Ready(Tool(2, 700, 300) with { Unlocked = 2 }, Table));
    }

    [Fact]
    public void ResearchForTheNextStageCountsInFullAndLaterOnlyAsATieBreaker()
    {
        // Stage 2 held, 600 of type I: 100 more needed for stage 3, then 300 more for stage 4.
        var tool = Tool(2, 600, 0);
        // 100 at gold = 500 type I: 100 for the next stage, 300 for later at a tenth (30); the rest is over what stage 4 needs.
        Assert.Equal(100 + 30, CosmicTools.Useful(tool, Table, 4, Pays((1, 100)), 5), 6);
        // With the target at stage 3 only the next stage's 100 counts.
        Assert.Equal(100, CosmicTools.Useful(tool, Table, 3, Pays((1, 100)), 5));
    }

    [Fact]
    public void ResearchOverTheCapIsWorthNothing()
    {
        // Stage 1 holds at most 800 type I; 790 held leaves room for 10, all of it only needed for later stages (a tenth).
        Assert.Equal(1, CosmicTools.Useful(Tool(1, 790), Table, 5, Pays((1, 50)), 5), 6);
        // Type II can't be held at stage 1 at all.
        Assert.Equal(0, CosmicTools.Useful(Tool(1, 0), Table, 5, Pays((2, 50)), 5));
    }

    [Fact]
    public void TheTypeTheNextStageLacksBeatsMoreOfTypesItHas()
    {
        // Stage 3 held; stage 4 needs 1000 type I (there) and 800 type II (100 short). A mission paying lots of type I
        // (only needed for stage 5) is worth less than one paying a little of the type II stage 4 still lacks.
        var lacking = Tool(3, 1000, 700);
        var plenty = CosmicTools.Useful(lacking, Table, 5, Pays((1, 60)), 5);
        var needed = CosmicTools.Useful(lacking, Table, 5, Pays((2, 20)), 5);
        Assert.Equal(30, plenty, 6);
        Assert.Equal(100, needed, 6);
    }

    [Fact]
    public void WithTheNextStageDoneLaterResearchStillCountsALittle()
    {
        // Everything stage 4 needs is there: research for stage 5 is what's left, at a tenth.
        Assert.Equal(30, CosmicTools.Useful(Tool(3, 1000, 800), Table, 5, Pays((1, 60)), 5), 6);
    }

    [Fact]
    public void OtherClassesResearchAndADoneToolCountForNothing()
    {
        var other = new[] { new ResearchGain(9, 1, 100) };
        Assert.Equal(0, CosmicTools.Useful(Tool(2, 0), Table, 5, other, 5));
        Assert.Equal(0, CosmicTools.Useful(Tool(4, 0), Table, 4, Pays((1, 100)), 5));
    }

    [Fact]
    public void TheHighestWeightGoesFirstAndEqualWeightsRiseTogether()
    {
        var classes = new[]
        {
            new WeightedClass(8, 50, 5, false, null),
            new WeightedClass(9, 50, 3, false, null),
            new WeightedClass(10, 100, 9, false, null),
        };
        Assert.Equal(10u, CosmicTools.Next(classes)!.ClassJob);
        var withoutTop = classes.Select(c => c.ClassJob == 10 ? c with { Done = true } : c);
        // Of the two at 50, the one further behind.
        Assert.Equal(9u, CosmicTools.Next(withoutTop)!.ClassJob);
    }

    [Fact]
    public void BlockedAndDoneClassesAreSkipped()
    {
        var classes = new[]
        {
            new WeightedClass(8, 100, 1, false, "the next tool opens on Phaenna"),
            new WeightedClass(9, 50, 1, true, null),
        };
        Assert.Null(CosmicTools.Next(classes));
    }

    [Fact]
    public void ThePlanetStaysUnlessAnotherPaysClearlyMore()
    {
        var value = new Dictionary<Planet, double> { [Planet.SinusArdorum] = 100, [Planet.Phaenna] = 120 };
        Assert.Equal(Planet.SinusArdorum, CosmicTools.BestPlanet(Planet.SinusArdorum, value));
        value[Planet.Phaenna] = 130;
        Assert.Equal(Planet.Phaenna, CosmicTools.BestPlanet(Planet.SinusArdorum, value));
        // Nothing useful here: go where there is.
        value[Planet.SinusArdorum] = 0;
        value[Planet.Phaenna] = 10;
        Assert.Equal(Planet.Phaenna, CosmicTools.BestPlanet(Planet.SinusArdorum, value));
        Assert.Null(CosmicTools.BestPlanet(null, new Dictionary<Planet, double> { [Planet.Oizys] = 0 }));
    }

    private static CosmicMission Mission(uint id, int credits, int score = 0, params ResearchGain[] research)
        => new(id, "m" + id, Planet.SinusArdorum, 8, 0, MissionRank.A, MissionKind.None, 0, 80, 100,
            new[] { new MissionStep(1, 2, 3, 1, 1) }, 3, 10, new[] { new MissionTarget(2, 1) }, StellarAction.None, 0,
            new MissionReward(credits, 0, 0) { Score = score, Research = research });

    [Fact]
    public void RankingFollowsTheGoalsValue()
    {
        var rich = Mission(1, 100, 10);
        var scoring = Mission(2, 10, 50);
        var gold = new Judgement(Tier.Gold, Basis.Estimated, "", 60);
        var byCredits = CosmicPicker.Rank(new[] { rich, scoring }, _ => gold, _ => null);
        Assert.Equal(1u, byCredits.Best!.Mission.Id);
        var byScore = CosmicPicker.Rank(new[] { rich, scoring }, _ => gold, _ => null, (m, t, r) => CosmicPicker.Score(m, t, r));
        Assert.Equal(2u, byScore.Best!.Mission.Id);
        Assert.Equal(250, byScore.Best.Value);
    }

    [Fact]
    public void LearnedScoreReplacesTheTable()
    {
        var m = Mission(1, 100, 10);
        var record = new MissionRecord();
        Assert.Equal(50, CosmicPicker.Score(m, Tier.Gold, record));
        record.Add(Tier.Gold, 500, 60, 0, 70);
        record.Add(Tier.Gold, 500, 60, 0, 90);
        Assert.Equal(80, CosmicPicker.Score(m, Tier.Gold, record));
        // A record kept from before scores were learned (no score arrays) still works.
        var old = new MissionRecord { Score = null!, ScoreRuns = null! };
        Assert.Equal(50, CosmicPicker.Score(m, Tier.Gold, old));
        old.Add(Tier.Gold, 1, 1, 0, 60);
        Assert.Equal(60, CosmicPicker.Score(m, Tier.Gold, old));
    }

    [Fact]
    public void ForToolsASilverMissionThatBringsWhatIsNeededBeatsGoldOnesThatDont()
    {
        var needed = Mission(1, 10, 0, new ResearchGain(8, 2, 30));
        var nothing = Mission(2, 50, 0, new ResearchGain(8, 1, 30));
        var silver = new Judgement(Tier.Silver, Basis.Estimated, "", 60);
        var gold = new Judgement(Tier.Gold, Basis.Estimated, "", 60);
        var tool = Tool(3, 1000, 700);
        Func<CosmicMission, Tier, MissionRecord?, double> worth = (m, t, _) => CosmicTools.Useful(tool, Table, 5, m.Reward.Research, CosmicPicker.Multiplier(t));
        Judgement? Judge(CosmicMission m) => m.Id == 1 ? silver : gold;
        // Gold first (the Cosmocredits way) would take the gold mission that brings no type II.
        Assert.Equal(2u, CosmicPicker.Rank(new[] { needed, nothing }, Judge, _ => null, worth).Best!.Mission.Id);
        Assert.Equal(1u, CosmicPicker.Rank(new[] { needed, nothing }, Judge, _ => null, worth, anyTier: true).Best!.Mission.Id);
    }

    [Fact]
    public void TheGoldCountMakesClassAWorthMoreAndBreakingItCosts()
    {
        var a = Mission(1, 100) with { Rank = MissionRank.A };
        var b = Mission(2, 110) with { Rank = MissionRank.B };
        // A count of 3 going: the next class A gold is the fourth, +15%.
        Assert.Equal(500 * 1.15, CosmicPicker.CreditsWithStreak(a, Tier.Gold, null, 3, 500), 6);
        // Class B ends the count: its 550 less what the next class A gold's bonus would have been (500 x 15%).
        Assert.Equal(550 - 75, CosmicPicker.CreditsWithStreak(b, Tier.Gold, null, 3, 500), 6);
        // No count going: plain Cosmocredits.
        Assert.Equal(550, CosmicPicker.CreditsWithStreak(b, Tier.Gold, null, 0, 500), 6);
        Assert.Equal(0.30, CosmicPicker.StreakBonus(6), 6);
    }

    [Fact]
    public void ForToolsEvenBronzeBeatsGoldWhenOnlyItPaysTheTypeStillMissing()
    {
        var needed = Mission(1, 10, 0, new ResearchGain(8, 2, 30));
        var nothing = Mission(2, 50, 0, new ResearchGain(8, 1, 30));
        var tool = Tool(3, 1000, 700);
        Func<CosmicMission, Tier, MissionRecord?, double> worth = (m, t, _) => CosmicTools.Useful(tool, Table, 4, m.Reward.Research, CosmicPicker.Multiplier(t));
        Judgement? Judge(CosmicMission m) => new(m.Id == 1 ? Tier.Bronze : Tier.Gold, Basis.Estimated, "", 60);
        var ranking = CosmicPicker.Rank(new[] { needed, nothing }, Judge, _ => null, worth, anyTier: true);
        Assert.Equal(1u, ranking.Best!.Mission.Id);
        // The gold one brings nothing towards stage 4: left out, with why.
        Assert.Contains(ranking.Skipped, x => x.Mission.Id == 2);
    }
}
