using System.Collections.Generic;
using Provenance.Core.Logic.Character;
using Xunit;

namespace Provenance.Tests;

public sealed class ClassQuestProgressTests
{
    private static GuildQuest Quest(uint id, int level, params uint[] prior) =>
        new(id, $"quest {id}", level, prior, "guildmaster", "guild", 0);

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
