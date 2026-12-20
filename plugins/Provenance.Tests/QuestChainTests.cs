using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Quests;
using Xunit;

namespace Provenance.Tests;

public class QuestChainTests
{
    private const uint Row = 0x10000;

    // ------------------------------------------------------------------ the IPC's arguments

    [Fact]
    public void A_request_of_offered_quests_becomes_their_quest_rows_in_the_order_given()
    {
        Assert.Equal(new[] { Row + 434, Row + 3201 }, QuestChainRequest.Rows(new uint[] { 434, 3201 }));
    }

    [Theory]
    [InlineData(new uint[0])]
    [InlineData(new uint[] { 434, 999 })]
    [InlineData(new uint[] { 0 })]
    [InlineData(new uint[] { 434 + Row })]
    public void A_request_that_is_empty_or_names_a_quest_not_offered_is_refused(uint[] ids)
    {
        Assert.Null(QuestChainRequest.Rows(ids));
    }

    [Fact]
    public void A_missing_or_overlong_request_is_refused()
    {
        Assert.Null(QuestChainRequest.Rows(null));
        Assert.Null(QuestChainRequest.Rows(Enumerable.Repeat(434u, QuestChainRequest.MaxQuests + 1).ToArray()));
    }

    [Fact]
    public void A_quest_named_twice_is_played_once()
    {
        Assert.Equal(new[] { Row + 434, Row + 437 }, QuestChainRequest.Rows(new uint[] { 434, 437, 434 }));
    }

    [Fact]
    public void Open_and_inviting_waits_for_the_triple_triad_trial_the_sheet_doesnt_name()
    {
        Assert.Equal(new[] { Row + 437 }, QuestChainRequest.ExtraPrerequisites[Row + 4030]);
    }

    [Theory]
    [InlineData("Gambit", "Gambit")]
    [InlineData("  Tenpai \n", "Tenpai")]
    [InlineData("Gam\u0007bit", "Gambit")]
    [InlineData(null, "")]
    [InlineData("   ", "")]
    public void The_requester_name_is_trimmed_and_cleaned(string? raw, string expected)
    {
        Assert.Equal(expected, QuestChainRequest.Requester(raw));
    }

    [Fact]
    public void A_long_requester_name_is_cut()
    {
        Assert.Equal(QuestChainRequest.MaxRequesterLength, QuestChainRequest.Requester(new string('x', 200)).Length);
    }

    // ------------------------------------------------------------------ the chain

    private static readonly ChainPrerequisite[] Envoys =
    {
        new(Row + 507, "The Gridanian Envoy", true), new(Row + 528, "The Ul'dahn Envoy", true), new(Row + 546, "The Lominsan Envoy", true),
    };

    private static readonly ChainQuest Saucer = new(Row + 434, "It Could Happen to You", Envoys, AnyOne: true, Level: 15);
    private static readonly ChainQuest Triad = new(Row + 437, "Triple Triad Trial", new[] { new ChainPrerequisite(Row + 434, "It Could Happen to You") }, false, 15);
    private static readonly ChainQuest Mahjong = new(Row + 3201, "Every Little Thing She Does Is Mahjong", new[] { new ChainPrerequisite(Row + 434, "It Could Happen to You") }, false, 15);
    private static readonly ChainQuest Open = new(Row + 4030, "Open and Inviting", Array.Empty<ChainPrerequisite>(), false, 1);

    private static ChainVerdict Verdict(IReadOnlyList<ChainQuest> chain, ISet<uint> done, ISet<uint>? accepted = null, int level = 50)
        => QuestChain.Verdict(chain, done.Contains, r => accepted?.Contains(r) == true, level);

    [Fact]
    public void A_quest_given_before_its_prerequisite_is_played_after_it()
    {
        Assert.Equal(new[] { Saucer, Triad }, QuestChain.Order(new[] { Triad, Saucer }));
    }

    [Fact]
    public void Quests_that_dont_depend_on_each_other_keep_the_order_given()
    {
        Assert.Equal(new[] { Saucer, Mahjong, Open, Triad }, QuestChain.Order(new[] { Saucer, Mahjong, Open, Triad }));
    }

    [Fact]
    public void The_first_quest_not_yet_complete_is_next()
    {
        var v = Verdict(new[] { Saucer, Triad }, new HashSet<uint> { Row + 528, Row + 434 });
        Assert.Equal(ChainBlock.None, v.Block);
        Assert.Equal(1, v.Next);
    }

    [Fact]
    public void A_chain_whose_quests_are_all_complete_is_done()
    {
        Assert.Equal(ChainBlock.AllDone, Verdict(new[] { Saucer, Triad }, new HashSet<uint> { Row + 434, Row + 437 }).Block);
    }

    [Fact]
    public void A_prerequisite_earlier_in_the_chain_counts_as_coming()
    {
        var v = Verdict(new[] { Saucer, Triad }, new HashSet<uint> { Row + 507 });
        Assert.Equal(ChainBlock.None, v.Block);
        Assert.Equal(0, v.Next);
    }

    [Fact]
    public void Without_any_of_the_main_scenario_quests_before_it_the_chain_stops_and_names_them()
    {
        var v = Verdict(new[] { Saucer, Triad }, new HashSet<uint>());
        Assert.Equal(ChainBlock.Prerequisite, v.Block);
        Assert.Equal(0, v.Next);
        Assert.Equal(Envoys, v.Missing);
        Assert.Equal("\"It Could Happen to You\" needs one of these quests completed first: The Gridanian Envoy (main scenario), "
                     + "The Ul'dahn Envoy (main scenario), The Lominsan Envoy (main scenario).", QuestChain.Reason(v, new[] { Saucer, Triad }));
    }

    [Fact]
    public void A_missing_prerequisite_of_a_later_quest_stops_the_chain_before_it_starts()
    {
        var later = Triad with { Previous = new[] { new ChainPrerequisite(Row + 66, "Somewhere Else") } };
        var v = Verdict(new[] { Saucer, later }, new HashSet<uint> { Row + 507 });
        Assert.Equal(ChainBlock.Prerequisite, v.Block);
        Assert.Equal(1, v.Next);
        Assert.Equal("\"Triple Triad Trial\" needs the quest before it, \"Somewhere Else\", completed first.",
            QuestChain.Reason(v, new[] { Saucer, later }));
    }

    [Fact]
    public void A_missing_main_scenario_quest_is_named_as_one()
    {
        var later = Triad with { Previous = new[] { new ChainPrerequisite(Row + 66, "Somewhere Else", MainScenario: true) } };
        var v = Verdict(new[] { Saucer, later }, new HashSet<uint> { Row + 507 });
        Assert.Equal("\"Triple Triad Trial\" needs the main scenario quest \"Somewhere Else\" completed first.",
            QuestChain.Reason(v, new[] { Saucer, later }));
    }

    [Theory]
    [InlineData(0u, true)]
    [InlineData(1u, true)]
    [InlineData(3u, false)]
    public void The_main_scenario_is_journal_sections_0_and_1(uint section, bool main)
        => Assert.Equal(main, ChainPrerequisite.MainScenarioSection(section));

    [Fact]
    public void A_quest_already_in_the_journal_is_played_whatever_its_requirements()
    {
        var v = Verdict(new[] { Saucer }, new HashSet<uint>(), accepted: new HashSet<uint> { Row + 434 }, level: 1);
        Assert.Equal(ChainBlock.None, v.Block);
    }

    [Fact]
    public void A_class_below_the_quests_level_stops_the_chain_with_the_level()
    {
        var v = Verdict(new[] { Saucer }, new HashSet<uint> { Row + 507 }, level: 10);
        Assert.Equal(ChainBlock.Level, v.Block);
        Assert.Equal("\"It Could Happen to You\" needs level 15 on the class you're on. Change to a class at level 15 or higher, then start again.",
            QuestChain.Reason(v, new[] { Saucer }));
    }

    [Fact]
    public void A_chain_that_can_go_on_or_is_done_has_no_reason()
    {
        Assert.Null(QuestChain.Reason(Verdict(new[] { Open }, new HashSet<uint>()), new[] { Open }));
        Assert.Null(QuestChain.Reason(Verdict(new[] { Open }, new HashSet<uint> { Row + 4030 }), new[] { Open }));
    }

    // ------------------------------------------------------------------ the IPC's status

    [Theory]
    [InlineData(QuestChainState.Idle, "", "idle")]
    [InlineData(QuestChainState.Running, "Triple Triad Trial – Talking to the Triple Triad master", "running: Triple Triad Trial – Talking to the Triple Triad master")]
    [InlineData(QuestChainState.Waiting, "Answer the question yourself.", "waiting: Answer the question yourself.")]
    [InlineData(QuestChainState.Done, "", "done")]
    [InlineData(QuestChainState.Failed, "Stopped.", "failed: Stopped.")]
    [InlineData(QuestChainState.Failed, "line one\nline two", "failed: line one line two")]
    public void The_status_starts_with_a_fixed_english_word_then_the_detail_on_one_line(QuestChainState state, string detail, string expected)
    {
        Assert.Equal(expected, QuestChainStatus.Text(state, detail));
    }
}
