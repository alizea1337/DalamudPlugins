using System.Collections.Generic;
using Provenance.Core.Logic.Character;
using Xunit;

namespace Provenance.Tests;

public sealed class ClassQuestProgressTests
{
    private static GuildQuest Quest(uint id, int level, params uint[] prior) =>
        new(id, $"quest {id}", level, prior, "guildmaster", "guild", 0);

    [Fact]
    public void The_intro_can_unlock_an_untrained_class_but_its_general_prerequisite_still_applies()
    {
        GuildQuest[] quests = [Quest(1, 1, 90) with { AnyClass = true }];
        Assert.Equal(GuildQuestState.NeedsQuest, GuildQuestProgress.Read(quests, 0, _ => false, _ => false).State);
        Assert.Equal(GuildQuestState.Available, GuildQuestProgress.Read(quests, 0, _ => false, id => id == 90).State);
    }

    [Fact]
    public void An_accepted_later_quest_wins_and_an_unrelated_accepted_quest_is_ignored()
    {
        GuildQuest[] quests = [Quest(1, 1), Quest(2, 5), Quest(3, 10)];
        var accepted = new HashSet<uint> { 2, 999 };
        Assert.Equal(2u, GuildQuestProgress.Read(quests, 10, accepted.Contains, _ => false).Quest!.Id);
        accepted.Remove(2);
        Assert.Equal(1u, GuildQuestProgress.Read(quests, 10, accepted.Contains, _ => false).Quest!.Id);
    }

    [Theory]
    [InlineData(8u, 8u)]
    [InlineData(14u, 14u)]
    [InlineData(18u, 18u)]
    [InlineData(37u, 8u)]
    public void A_crafter_or_gatherer_starts_on_its_own_quest_line(uint currentJob, uint expected)
        => Assert.Equal(expected, GuildQuestProgress.DefaultJob(currentJob));

    [Theory]
    [InlineData(164u, 0u)]
    [InlineData(165u, 8u)]
    [InlineData(172u, 15u)]
    [InlineData(175u, 18u)]
    [InlineData(176u, 0u)]
    public void Journal_genres_map_to_the_right_class(uint genre, uint job)
        => Assert.Equal(job, GuildQuestProgress.JobForGenre(genre));

    [Theory]
    [InlineData(65741u)]
    [InlineData(65745u)]
    [InlineData(65790u)]
    [InlineData(65810u)]
    [InlineData(65828u)]
    [InlineData(66071u)]
    [InlineData(66113u)]
    [InlineData(66146u)]
    public void Only_the_verified_starter_deliveries_offer_to_prepare_one_item(uint quest)
    {
        Assert.True(GuildQuestProgress.SingleDelivery(quest, 123, 123));
        Assert.False(GuildQuestProgress.SingleDelivery(quest, 123, 456));
        Assert.False(GuildQuestProgress.SingleDelivery(quest, 0, 0));
        Assert.False(GuildQuestProgress.SingleDelivery(65675, 123, 123)); // To Be the Wood needs several shields.
    }

    [Fact]
    public void The_journal_takes_precedence_and_a_completed_quest_advances_to_the_next_gate()
    {
        GuildQuest[] quests = [Quest(1, 1, 70), Quest(2, 5, 1, 90), Quest(3, 10, 2)];
        var done = new HashSet<uint> { 1, 70 };
        var accepted = new HashSet<uint> { 2 };
        GuildQuestProgress Read(int level) => GuildQuestProgress.Read(quests, level, accepted.Contains, done.Contains);
        Assert.Equal((GuildQuestState.Accepted, 2u), (Read(1).State, Read(1).Quest!.Id));
        accepted.Clear();
        Assert.Equal(GuildQuestState.NeedsLevel, Read(1).State);
        Assert.Equal(90u, Read(5).MissingQuest);
        done.Add(90);
        Assert.Equal(GuildQuestState.Available, Read(5).State);
        done.Add(2);
        Assert.Equal(3u, Read(10).Quest!.Id);
        done.Add(3);
        Assert.Equal(GuildQuestState.Complete, Read(10).State);
    }
}
