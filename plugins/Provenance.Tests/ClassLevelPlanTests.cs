using Newtonsoft.Json;
using Provenance.Core.Logic.Character;
using Xunit;

namespace Provenance.Tests;

public sealed class ClassLevelPlanTests
{
    [Theory]
    [InlineData(20, 100, true, true, false)]
    [InlineData(50, 50, true, true, true)]
    [InlineData(50, 50, false, false, true)]
    [InlineData(20, 100, false, false, false)]
    [InlineData(19, 100, false, true, false)]
    public void The_level_plan_shows_open_quests_even_at_its_target_or_expansion_cap(
        int level, int accountCap, bool open, bool expected, bool targetAboveCap)
    {
        var goal = new ClassLevelPlan { Target = targetAboveCap ? 60 : 20 };
        foreach (var state in open ? new[] { GuildQuestState.Available, GuildQuestState.Accepted }
                                  : new[] { GuildQuestState.NeedsLevel, GuildQuestState.NeedsQuest, GuildQuestState.Complete })
            Assert.Equal(expected, goal.ShowQuest(level, accountCap, state));
    }

    [Fact]
    public void Reloaded_goal_reassesses_the_next_activity_as_a_class_unlocks_or_levels_up()
    {
        var p = new CharacterProfile { LevelPlan = new() { Job = 9, Target = 20 } };
        var goal = JsonConvert.DeserializeObject<CharacterProfile>(JsonConvert.SerializeObject(p))!.LevelPlan;
        Assert.Equal(9u, goal.Job);
        Assert.Equal(LevelPlanStep.UnlockClass, goal.Next(0, GuildQuestState.Available, true));
        Assert.Equal(LevelPlanStep.GuildQuest, goal.Next(5, GuildQuestState.Available, true));
        Assert.Equal(LevelPlanStep.Activity, goal.Next(8, GuildQuestState.NeedsLevel, true));
        Assert.Equal(LevelPlanStep.Log, goal.Next(8, GuildQuestState.NeedsLevel, false));
        Assert.Equal(LevelPlanStep.Done, goal.Next(20, GuildQuestState.Accepted, true));
        goal.Target = 100;
        Assert.Equal(LevelPlanStep.Expansion, goal.Next(70, GuildQuestState.Available, true, 70));
        Assert.Equal(LevelPlanStep.GuildQuest, goal.Next(69, GuildQuestState.Available, true, 70));
        Assert.Equal(0, JsonConvert.DeserializeObject<CharacterProfile>("{}")!.LevelPlan.Target);
    }
}
