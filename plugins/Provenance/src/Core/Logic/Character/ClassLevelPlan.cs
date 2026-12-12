namespace Provenance.Core.Logic.Character;

internal enum LevelPlanStep { Done, Expansion, UnlockClass, GuildQuest, Activity, Log }

public sealed class ClassLevelPlan
{
    public uint Job { get; set; }
    /// <summary>Zero when the player has not set a target.</summary>
    public int Target { get; set; }
    public const int LevelCap = 100;

    internal bool ShowQuest(int level, int accountCap, GuildQuestState state)
        => state is GuildQuestState.Available or GuildQuestState.Accepted || (level < Target && level < accountCap);

    internal LevelPlanStep Next(int level, GuildQuestState quest, bool activityAvailable, int accountCap = LevelCap)
    {
        if (level >= Target) return LevelPlanStep.Done;
        if (level >= accountCap) return LevelPlanStep.Expansion;
        if (level == 0) return LevelPlanStep.UnlockClass;
        if (quest is GuildQuestState.Accepted or GuildQuestState.Available) return LevelPlanStep.GuildQuest;
        return activityAvailable ? LevelPlanStep.Activity : LevelPlanStep.Log;
    }
}
