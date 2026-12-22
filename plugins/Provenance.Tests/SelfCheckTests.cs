using System;
using System.Linq;
using Provenance.Core.Logic.Diagnostics;
using Xunit;

namespace Provenance.Tests;

public class SelfCheckTests
{
    private static readonly CheckItem Walk = CheckItem.Broken("Own navigation", CheckKind.Signature, "walking input",
        "the walking hook wasn't found", "own navigation is off until it's fixed");

    [Fact]
    public void ABrokenItemReadsAsOnePlainSentenceNamingTheFeature()
    {
        Assert.Equal("Own navigation: the walking hook wasn't found; own navigation is off until it's fixed.", Walk.Sentence);
    }

    [Fact]
    public void ABrokenTableSaysHowToRebuildIt()
    {
        var table = CheckItem.Broken("Cosmic Exploration", CheckKind.Table, "cosmicscores.json",
            "3 missions in the game aren't in the table", "the class score goal doesn't know them", "rebuild with tools/CosmicScores");
        Assert.Equal("Cosmic Exploration: 3 missions in the game aren't in the table; the class score goal doesn't know them. Rebuild needed: rebuild with tools/CosmicScores",
            table.Sentence);
    }

    [Fact]
    public void TheSummaryCountsOkBrokenAndToCheckWhenSeen()
    {
        var result = new SelfCheckResult(new[]
        {
            CheckItem.Ok("Fishing", CheckKind.Hook, "casting"),
            CheckItem.Ok("Fishing", CheckKind.Hook, "the bite"),
            Walk,
            CheckItem.WhenSeen("Crafting", "RecipeNote"),
        }, TimeSpan.FromSeconds(1.24));
        Assert.Equal("Self-check: 2 ok, 1 broken, 1 to check when seen (1.2 s).", result.Summary);
        Assert.Equal(2, result.Ok);
        Assert.Equal(1, result.Broken);
        Assert.Equal(1, result.WhenSeen);
    }

    [Fact]
    public void ChatSaysAllIsWellWhenNothingIsBroken()
    {
        var result = new SelfCheckResult(new[] { CheckItem.Ok("Fishing", CheckKind.Hook, "casting") }, TimeSpan.Zero);
        Assert.Equal(new[] { "Self-check: 1 ok, 0 broken, 0 to check when seen (0.0 s).", "Nothing broken. The full list is in the debug log." },
            result.ChatLines());
    }

    [Fact]
    public void ChatListsEachBrokenSentenceOnceAfterTheSummary()
    {
        var result = new SelfCheckResult(new[] { Walk, Walk with { What = "flying input" } }, TimeSpan.Zero);
        var lines = result.ChatLines();
        Assert.Equal(2, lines.Count);
        Assert.Equal(Walk.Sentence, lines[1]);
    }

    [Fact]
    public void ManyProblemsOfOneFeatureAreSaidInOneLine()
    {
        var a = CheckItem.Broken("Crafting", CheckKind.Function, "ActionManager.UseAction", "the game function ActionManager.UseAction wasn't found",
            "crafting stops with an error where it needs it");
        var b = a with { What = "ActionManager.GetActionStatus", Problem = "the game function ActionManager.GetActionStatus wasn't found" };
        var result = new SelfCheckResult(new[] { a, b }, TimeSpan.Zero);
        Assert.Equal("Crafting: 2 problems (the game function ActionManager.UseAction wasn't found, and 1 more); crafting stops with an error where it needs it.",
            result.ChatLines()[1]);
    }

    [Fact]
    public void ChatStopsAfterAFewLinesAndPointsAtTheLog()
    {
        var items = Enumerable.Range(1, 12).Select(i => CheckItem.Broken($"Feature {i}", CheckKind.Data, "Sheet", "it broke", "it's off")).ToList();
        var lines = new SelfCheckResult(items, TimeSpan.Zero).ChatLines(most: 5);
        Assert.Equal(7, lines.Count);
        Assert.Equal("… and 7 more; the full list is in the debug log (/prov bugreport has it too).", lines[^1]);
    }

    [Fact]
    public void TheFullListPutsTheBrokenFirstAndGroupsByFeature()
    {
        var result = new SelfCheckResult(new[]
        {
            CheckItem.Ok("Fishing", CheckKind.Hook, "casting"),
            CheckItem.WhenSeen("Crafting", "RecipeNote"),
            Walk,
        }, TimeSpan.Zero);
        var lines = result.Lines().ToList();
        Assert.Equal("[broken] Own navigation · signature · walking input: " + Walk.Sentence, lines[0]);
        Assert.Contains("[ok] Fishing · hook · casting", lines);
        Assert.Contains("[when seen] Crafting · window · RecipeNote", lines);
    }

    [Fact]
    public void TheCountsPerKindSayHowManyOfEachAreOk()
    {
        var result = new SelfCheckResult(new[]
        {
            CheckItem.Ok("Fishing", CheckKind.Hook, "casting"),
            Walk,
            CheckItem.Ok("Own navigation", CheckKind.Signature, "flying input"),
            CheckItem.WhenSeen("Crafting", "RecipeNote"),
        }, TimeSpan.Zero);
        Assert.Equal("signatures 1 of 2 ok, hooks 1 of 1 ok, windows 1 to check when seen", result.Kinds);
    }

    [Theory]
    [InlineData("Provenance.Core.Game.Nav", "MoveHooks", "Own navigation")]
    [InlineData("Provenance.Core.Logic.Nav.Maps", "NavMaps", "Own navigation")]
    [InlineData("Provenance.Core.Game.Fishing", "RodHooks", "Fishing")]
    [InlineData("Provenance.Core.Workers.Fishing", "Spear", "Fishing")]
    [InlineData("Provenance.Core.Workers.Gathering", "Gatherer", "Gathering")]
    [InlineData("Provenance.Core.Workers", "Crafter", "Crafting")]
    [InlineData("Provenance.Core.Workers", "Crafter+<>c__DisplayClass1", "Crafting")]
    [InlineData("Provenance.Core.Workers", "RetainerRun", "Retainers")]
    [InlineData("Provenance.Core.Workers.Combat", "Fighter", "Monster drops")]
    [InlineData("Provenance.Modules.Cosmic.Run", "CosmicRun", "Cosmic Exploration")]
    [InlineData("Provenance.Modules.Tribes.Game", "QuestSteps", "Allied societies")]
    [InlineData("Provenance.Modules.Deliveries.Game", "DeliveryWindow", "Custom deliveries")]
    [InlineData("Provenance.Modules.Orders.Run", "RunEngine", "Order run")]
    [InlineData("Provenance.Core.Game", "Teleporter", "Travel")]
    [InlineData("Provenance.Core.Game", "AchievementWatch", "Achievement lists")]
    [InlineData("Provenance.Core.Data", "GameCatalog", "Plan and recipes")]
    [InlineData("Provenance", "Plugin", "Provenance")]
    public void CodeIsNamedByTheFeatureItServes(string ns, string type, string feature)
    {
        Assert.Equal(feature, CodeFeatures.Of(ns, type));
    }

    [Fact]
    public void ATableWithEveryIdInTheGameIsOk()
    {
        var item = TableCheck.Ids("Fishing", "fishspots.json", "fishing spots", new uint[] { 1, 2, 3 }, id => true, "the fishing spot data is out of date", "rebuild");
        Assert.Equal(CheckState.Ok, item.State);
        Assert.Equal("fishspots.json (3 fishing spots)", item.What);
    }

    [Fact]
    public void ATableWithIdsTheGameNoLongerHasNeedsARebuild()
    {
        var item = TableCheck.Ids("Fishing", "fishspots.json", "fishing spots", new uint[] { 1, 2, 3, 4, 5, 6, 7 }, id => id < 2, "the fishing spot data is out of date", "rebuild");
        Assert.Equal(CheckState.Broken, item.State);
        Assert.Equal("6 of 7 fishing spots aren't in the game any more (2, 3, 4, 5, 6, …)", item.Problem);
        Assert.Equal("rebuild", item.Fix);
    }

    [Fact]
    public void AnEmptyTableIsBroken()
    {
        var item = TableCheck.Ids("Fishing", "fishspots.json", "fishing spots", Array.Empty<uint>(), id => true, "off", "rebuild");
        Assert.Equal(CheckState.Broken, item.State);
        Assert.Equal("the table has no fishing spots (missing or unreadable)", item.Problem);
    }

    [Fact]
    public void GameRowsTheTableLacksAreBrokenToo()
    {
        var item = TableCheck.Covers("Cosmic Exploration", "cosmicscores.json", "missions", new uint[] { 1, 2, 3 }, new uint[] { 1, 2, 3, 9 }, "the goal can't count them", "rebuild");
        Assert.Equal(CheckState.Broken, item.State);
        Assert.Equal("the table lacks 1 of the game's missions (9)", item.Problem);
    }

    [Fact]
    public void AFareTheGameChangedIsNamedWithBothPrices()
    {
        (uint, int)[] shipped = [(7, 0), (131119, 40), (131120, 40)];
        Assert.Equal(CheckState.Ok, TableCheck.Fares("Own navigation", "links.json", shipped, warp => warp == 7 ? 0 : 40, "off", "rebuild").State);
        var item = TableCheck.Fares("Own navigation", "links.json", shipped, warp => warp switch { 7 => 25, 131119 => 60, _ => null }, "off", "rebuild");
        Assert.Equal(CheckState.Broken, item.State);
        // A warp the game no longer has is the ids' check's to name.
        Assert.Equal("the game charges another fare for 2 of 3 warps (7: 0 gil, now 25; 131119: 40 gil, now 60)", item.Problem);
    }
}
