using System;
using System.Collections.Generic;
using System.Linq;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Cosmic.Logic;

public static class CosmicGoals
{
    public const int FirstLevel = 10;
    public const int LastLevel = 100;

    public static bool BoardAllows(MissionKind mission, MissionKind enabled)
        => (mission & MissionKind.Critical) == 0 && (mission & ~enabled) == 0;

    public static string? AdoptionProblem(CosmicMission mission, IReadOnlyCollection<uint> classes, bool kindAllowed, bool advancesGoal)
    {
        if (!classes.Contains(mission.ClassJob) || mission.SecondClassJob != 0 && !classes.Contains(mission.SecondClassJob))
            return L("Its class is outside the classes selected for this run.");
        if (!kindAllowed) return L("Its mission type is disabled for this run.");
        return advancesGoal ? null : L("It cannot advance the selected goal.");
    }

    public static bool OwnsMission(uint active, uint approvedAtStart, uint accepted)
        => active != 0 && (active == approvedAtStart || active == accepted);

    public static bool AdvancesLevel(CosmicMission mission, int level, int target)
        => !Level(mission.ClassJob, 0, level, target).Done && ExperienceWeight(mission.Reward.ExperienceModifiers, level, Tier.Bronze) > 0;

    public static bool FundsPurchase(CosmicMission mission, uint currency, int cost, int balance)
    {
        if (currency == 0 || cost <= balance) return false;
        if (currency == Planets.Cosmocredit) return mission.Reward.Cosmocredits > 0;
        if (currency == mission.Planet.ExplorationToken()) return TokenYield(mission.Reward, currency, Tier.Bronze) > 0;
        return currency == mission.Planet.Dronebit() && !mission.Mastery && !mission.Is(MissionKind.Critical)
            && CosmicPicker.KeepsStreak(mission.Rank);
    }

    public static WeightedClass Level(uint job, int weight, int level, int target)
        => new(job, weight, level, level >= Math.Clamp(target, FirstLevel, LastLevel),
            level < FirstLevel ? L("needs level 10 to take stellar missions") : null);

    // D, C and B ranks open at 10, 50 and 90. The sheet supplies one EXP modifier for each level band.
    public static int ExperienceWeight(IReadOnlyList<int> modifiers, int level, Tier tier)
    {
        if (tier == Tier.None || level < FirstLevel || level >= LastLevel || modifiers.Count != 3) return 0;
        return modifiers[level < MissionRank.C.Level() ? 0 : level < MissionRank.B.Level() ? 1 : 2];
    }

    public static int TokenYield(MissionReward reward, uint token, Tier tier)
        => token != 0 && reward.TokenItem == token && tier != Tier.None ? reward.Tokens : 0;
}
