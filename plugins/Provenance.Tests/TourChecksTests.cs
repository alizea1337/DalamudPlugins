using System.Linq;
using Provenance.Core.Logic.Run;
using Provenance.Core.Logic.Tour;
using Xunit;

namespace Provenance.Tests;

public class TourChecksTests
{
    /// <summary>A player with everything important set.</summary>
    private static readonly SetupFacts AllSet = new()
    {
        Vnav = PluginPresence.Loaded,
        PauseOthers = true,
        CharacterChecked = true,
        CraftersWithGearset = 8,
        GatherersWithGearset = 3,
        CombatJob = "Paladin",
        CraftPlaces = 1,
        CraftFood = true,
        GatherFood = true,
        Safety = new SafetySnapshot
        {
            StopWhenMoved = true, StopForGameMaster = true, StopWhenPlayerAppears = true, StopForHiddenPlayer = true,
            NearbyYalms = 15, DeclineTrades = true, TradesOnlyDuringRuns = true, MaxRunMinutes = 240, MaxGil = 500_000,
        },
    };

    // ------------------------------------------------------------------ what's missing

    [Fact]
    public void NothingIsMissingWhenEverythingImportantIsSet()
        => Assert.Empty(TourChecks.Missing(AllSet));

    [Fact]
    public void AFreshPlayerMissesTheCharacterCheckACombatJobAndACraftingPlace()
        => Assert.Equal(new[] { "a character check", "a combat job", "a crafting place" },
            TourChecks.Missing(AllSet with { CharacterChecked = false, CraftersWithGearset = 0, GatherersWithGearset = 0, CombatJob = null, CraftPlaces = 0,
                JobsWithoutGearset = new[] { "CRP" } }));

    [Fact]
    public void KeepingCraftWhereItsSafeMeansNoCraftingPlaceIsMissing()
        => Assert.Empty(TourChecks.Missing(AllSet with { CraftPlaces = 0, KeptSafeCrafting = true }));

    [Theory]
    [InlineData(PluginPresence.NotInstalled)]
    [InlineData(PluginPresence.Disabled)]
    public void VnavmeshNotLoadedIsMissing(PluginPresence vnav)
        => Assert.Equal(new[] { "the vnavmesh plugin" }, TourChecks.Missing(AllSet with { Vnav = vnav }));

    [Fact]
    public void YesAlreadyLoadedWithPausingOffIsMissing()
        => Assert.Equal(new[] { "pausing YesAlready" },
            TourChecks.Missing(AllSet with { PauseOthers = false, Others = new OtherPluginState(true, false, null, false, null) }));

    [Fact]
    public void BothLoadedWithPausingOffNamesBoth()
        => Assert.Equal(new[] { "pausing YesAlready and TextAdvance" },
            TourChecks.Missing(AllSet with { PauseOthers = false, Others = new OtherPluginState(true, true, true, false, null) }));

    [Fact]
    public void PausingOffDoesntMatterWhenNeitherIsLoaded()
        => Assert.Empty(TourChecks.Missing(AllSet with { PauseOthers = false }));

    [Fact]
    public void EachUnlockedJobWithoutAGearsetIsMissing()
    {
        Assert.Equal(new[] { "a gearset for CUL" }, TourChecks.Missing(AllSet with { JobsWithoutGearset = new[] { "CUL" } }));
        Assert.Equal(new[] { "gearsets for CUL, ALC and MIN" }, TourChecks.Missing(AllSet with { JobsWithoutGearset = new[] { "CUL", "ALC", "MIN" } }));
    }

    [Fact]
    public void TheSummaryNamesTheJobsWithoutAGearset()
    {
        var line = TourChecks.Summary(AllSet with { JobsWithoutGearset = new[] { "CUL", "ALC", "MIN" } }).Single(l => l.Part == "Character");
        Assert.Equal(SummaryTone.Missing, line.Tone);
        Assert.Equal("No gearset for CUL, ALC, MIN", line.Text);
    }

    [Fact]
    public void FoodIsNeverImportantEnoughToWarnAbout()
        => Assert.Empty(TourChecks.Missing(AllSet with { CraftFood = false, GatherFood = false }));

    // ------------------------------------------------------------------ the skip warning

    [Fact]
    public void TheSkipWarningListsWhatsMissingAndWhereTheTourIs()
        => Assert.Equal("You haven't set: a combat job, a crafting place. Runs may stop early or not do what you expect. "
                        + "You can take the tour later under Settings › General.",
            TourChecks.SkipWarning(AllSet with { CombatJob = null, CraftPlaces = 0 }));

    [Fact]
    public void TheSkipWarningSaysSoWhenNothingIsMissing()
        => Assert.Equal("Everything important is set. You can take the tour later under Settings › General.",
            TourChecks.SkipWarning(AllSet));

    // ------------------------------------------------------------------ the summary at the end

    [Theory]
    [InlineData(false, "Nearest of 3 places when reachable")]
    [InlineData(true, "Random choice from 3 places when reachable")]
    public void Crafting_summary_uses_the_orders_place_setting(bool random, string text)
        => Assert.Equal(text, TourChecks.Summary(AllSet with { CraftPlaces = 3, RandomOrderCraftingPlace = random })
            .Single(l => l.Part == "Crafting").Text);

    [Fact]
    public void TheSummaryShowsEachPartSetWhenAllIsSet()
    {
        var lines = TourChecks.Summary(AllSet);
        Assert.Equal(new[] { "Plugins", "Character", "Combat job", "Crafting", "Food", "Safety" }, lines.Select(l => l.Part));
        Assert.All(lines, l => Assert.Equal(SummaryTone.Set, l.Tone));
        Assert.Equal("Paladin", lines.Single(l => l.Part == "Combat job").Text);
        Assert.Equal("4 stops on, a 4-hour time limit, at most 500,000 gil", lines.Single(l => l.Part == "Safety").Text);
    }

    [Fact]
    public void ImportantGapsAreAmberAndFoodIsOnlyOptional()
    {
        var lines = TourChecks.Summary(AllSet with { CharacterChecked = false, CombatJob = null, CraftPlaces = 0, CraftFood = false, GatherFood = false });
        Assert.Equal(SummaryTone.Missing, lines.Single(l => l.Part == "Character").Tone);
        Assert.Equal(SummaryTone.Missing, lines.Single(l => l.Part == "Combat job").Tone);
        Assert.Equal(SummaryTone.Missing, lines.Single(l => l.Part == "Crafting").Tone);
        Assert.Equal(SummaryTone.Optional, lines.Single(l => l.Part == "Food").Tone);
    }

    [Fact]
    public void CraftingWhereItsSafeOnPurposeReadsAsSet()
    {
        var line = TourChecks.Summary(AllSet with { CraftPlaces = 0, KeptSafeCrafting = true }).Single(l => l.Part == "Crafting");
        Assert.Equal(SummaryTone.Set, line.Tone);
        Assert.Equal("Where it's safe", line.Text);
    }

    [Fact]
    public void NoLimitsAreSaidPlainly()
        => Assert.Equal("4 stops on, no time or gil limit",
            TourChecks.Summary(AllSet with { Safety = AllSet.Safety with { MaxRunMinutes = 0, MaxGil = 0 } }).Single(l => l.Part == "Safety").Text);

    // ------------------------------------------------------------------ the safety words

    [Fact]
    public void TheOwnersRecommendedSafetyReadsPlainly()
        => Assert.Equal(new[]
        {
            "stop when the character is moved, a game master is around or a hidden player is close by (within 50 yalms)",
            "refuse trade requests during runs",
        }, TourChecks.SafetyWords(Recommended.Safety));

    [Fact]
    public void LimitsAreNamedWhenSet()
        => Assert.Equal(new[] { "refuse trade requests", "a 90-minute time limit", "a 20,000 gil limit" },
            TourChecks.SafetyWords(new SafetySnapshot { DeclineTrades = true, MaxRunMinutes = 90, MaxGil = 20_000 }));

    [Fact]
    public void NothingOnSaysNothing()
        => Assert.Empty(TourChecks.SafetyWords(default));

    [Fact]
    public void TheStopsAreCounted()
        => Assert.Equal(2, new SafetySnapshot { StopWhenMoved = true, StopForHiddenPlayer = true }.StopsOn);

    // ------------------------------------------------------------------ the plugin lines

    [Fact]
    public void EveryPluginHasALineEvenWhenNotLoaded()
    {
        var lines = TourChecks.PluginLines(AllSet);
        Assert.Equal(new[] { "vnavmesh", "YesAlready", "TextAdvance", "Questionable" }, lines.Select(l => l.Plugin));
        Assert.All(lines, l => Assert.True(l.Ok));
    }

    [Fact]
    public void VnavmeshMissingIsACross()
    {
        var line = TourChecks.PluginLines(AllSet with { Vnav = PluginPresence.NotInstalled })[0];
        Assert.False(line.Ok);
        Assert.Equal("not installed", line.State);
    }

    [Theory]
    [InlineData(PluginPresence.NotInstalled)]
    [InlineData(PluginPresence.Disabled)]
    public void WithOwnNavigationVnavmeshIsNotMissing(PluginPresence vnav)
    {
        var facts = AllSet with { Vnav = vnav, OwnNavigation = true };
        Assert.Empty(TourChecks.Missing(facts));
        var plugins = TourChecks.Summary(facts).Single(l => l.Part == "Plugins");
        Assert.Equal(SummaryTone.Set, plugins.Tone);
        Assert.DoesNotContain("vnavmesh", plugins.Text);
        var line = TourChecks.PluginLines(facts)[0];
        Assert.True(line.Ok);
        Assert.Equal("not needed", line.State);
    }

    [Fact]
    public void WithOwnNavigationPluginsNotPausedAreStillMissing()
        => Assert.Equal(SummaryTone.Missing,
            TourChecks.Summary(AllSet with { OwnNavigation = true, PauseOthers = false, Others = new OtherPluginState(true, false, null, false, null) })
                .Single(l => l.Part == "Plugins").Tone);

    [Fact]
    public void APluginInTheWayIsACrossAndAPausedOneATick()
    {
        var loaded = new OtherPluginState(true, true, true, true, true);
        var off = TourChecks.PluginLines(AllSet with { Others = loaded, PauseOthers = false });
        Assert.False(off.Single(l => l.Plugin == "YesAlready").Ok);
        Assert.False(off.Single(l => l.Plugin == "TextAdvance").Ok);
        Assert.False(off.Single(l => l.Plugin == "Questionable").Ok);

        var on = TourChecks.PluginLines(AllSet with { Others = loaded with { QuestionableRunning = false }, PauseOthers = true });
        Assert.True(on.Single(l => l.Plugin == "YesAlready").Ok);
        Assert.True(on.Single(l => l.Plugin == "TextAdvance").Ok);
        Assert.True(on.Single(l => l.Plugin == "Questionable").Ok);
    }

    [Fact]
    public void TextAdvanceSwitchedOffIsntInTheWay()
        => Assert.True(TourChecks.PluginLines(AllSet with { PauseOthers = false, Others = new OtherPluginState(false, true, false, false, null) })
            .Single(l => l.Plugin == "TextAdvance").Ok);
}
