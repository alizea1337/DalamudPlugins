using System;
using System.Collections.Generic;

namespace Provenance.Modules.Cosmic.Logic;

public static class CosmicGoals
{
    public const int FirstLevel = 10;
    public const int LastLevel = 100;

    public static WeightedClass Level(uint job, int weight, int level, int target)
        => new(job, weight, level, level >= Math.Clamp(target, FirstLevel, LastLevel),
            level < FirstLevel ? "needs level 10 to take stellar missions" : null);

    // D, C and B ranks open at 10, 50 and 90. The sheet supplies one EXP modifier for each level band.
    public static int ExperienceWeight(IReadOnlyList<int> modifiers, int level, Tier tier)
    {
        if (tier == Tier.None || level < FirstLevel || level >= LastLevel || modifiers.Count != 3) return 0;
        return modifiers[level < MissionRank.C.Level() ? 0 : level < MissionRank.B.Level() ? 1 : 2];
    }

    public static int TokenYield(MissionReward reward, uint token, Tier tier)
        => token != 0 && reward.TokenItem == token && tier != Tier.None ? reward.Tokens : 0;
}
