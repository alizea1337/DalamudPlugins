namespace Provenance.Modules.Cosmic.Logic;

/// <summary>
/// What a stellar mission's objective scores, from its WKSMissionToDo's WKSMissionText row (the line the mission
/// window shows under the objective). Crafting missions have none of these. The miner's and botanist's kinds come
/// first, the fisher's own (<c>Fish…</c>) after them.
/// </summary>
public enum GatherGoal : byte
{
    /// <summary>A crafting mission, or a text row this table doesn't know.</summary>
    None,
    /// <summary>123–138: a gatherer or fisher brings what a crafter then makes (handled by the two-class path).</summary>
    TwoClass,
    /// <summary>103: gather the items from a limited number of gathering points; the number of items is scored.</summary>
    LimitedPoints,
    /// <summary>104: gather the items as quickly as possible; the time left is scored (10 points a second).</summary>
    TimeAttack,
    /// <summary>105: gather the items within the time limit; the number of items is scored.</summary>
    Items,
    /// <summary>106: chains are scored.</summary>
    Chains,
    /// <summary>107: Gatherer's Boon is scored.</summary>
    Boons,
    /// <summary>108: chains and Gatherer's Boon are scored.</summary>
    ChainsAndBoons,
    /// <summary>109: collectables; collectability is scored.</summary>
    Collectables,
    /// <summary>111: items and collectables; the number of items and collectability are scored.</summary>
    CollectablesAndItems,
    /// <summary>110 (as quickly as possible) and 112 (within the time limit): reduced items are scored.</summary>
    Reduction,
    /// <summary>312–314: a miner's or botanist's Tool Mastery mission (three objectives, each with its own score).</summary>
    ToolMastery,
    /// <summary>139, 141 and 144: a red alert's mission (gather or catch, then deliver), gold or nothing.</summary>
    Critical,
    /// <summary>113: catch a variety of fish (so many different ones) as quickly as possible; the time left is scored.</summary>
    FishVariety,
    /// <summary>114: catch the fish named (and how many of each) as quickly as possible; the time left is scored.</summary>
    FishSpecified,
    /// <summary>115: catch so many fish of any kind as quickly as possible; the time left is scored.</summary>
    FishAny,
    /// <summary>116: catch so many different fish with the limited bait the mission hands out.</summary>
    FishVarietyLimitedBait,
    /// <summary>117: the largest fish, with limited bait; size is scored.</summary>
    FishLargestLimitedBait,
    /// <summary>120: the largest fish within the time limit; size is scored.</summary>
    FishLargest,
    /// <summary>118: collectables with limited bait; collectability is scored.</summary>
    FishCollectablesLimitedBait,
    /// <summary>122: collectables within the time limit; collectability is scored.</summary>
    FishCollectables,
    /// <summary>119: the size of the fish caught is scored.</summary>
    FishSize,
    /// <summary>121: the number and size of the fish caught are scored.</summary>
    FishNumberAndSize,
    /// <summary>315–317: a fisher's Tool Mastery mission (three objectives, each with its own score).</summary>
    FishToolMastery,
}

/// <summary>Reading <see cref="GatherGoal"/> from the game data, and which of them the loop does.</summary>
public static class GatherGoals
{
    /// <summary>The goal of an objective by its WKSMissionText row; <see cref="GatherGoal.None"/> for crafting and unknown rows.</summary>
    public static GatherGoal FromText(uint textRow) => textRow switch
    {
        103 => GatherGoal.LimitedPoints,
        104 => GatherGoal.TimeAttack,
        105 => GatherGoal.Items,
        106 => GatherGoal.Chains,
        107 => GatherGoal.Boons,
        108 => GatherGoal.ChainsAndBoons,
        109 => GatherGoal.Collectables,
        110 or 112 => GatherGoal.Reduction,
        111 => GatherGoal.CollectablesAndItems,
        113 => GatherGoal.FishVariety,
        114 => GatherGoal.FishSpecified,
        115 => GatherGoal.FishAny,
        116 => GatherGoal.FishVarietyLimitedBait,
        117 => GatherGoal.FishLargestLimitedBait,
        118 => GatherGoal.FishCollectablesLimitedBait,
        119 => GatherGoal.FishSize,
        120 => GatherGoal.FishLargest,
        121 => GatherGoal.FishNumberAndSize,
        122 => GatherGoal.FishCollectables,
        >= 123 and <= 138 => GatherGoal.TwoClass,
        139 or 141 or 144 => GatherGoal.Critical,
        >= 312 and <= 314 => GatherGoal.ToolMastery,
        >= 315 and <= 317 => GatherGoal.FishToolMastery,
        _ => GatherGoal.None,
    };

    /// <summary>A miner's or botanist's own mission kind the loop does now.</summary>
    public static bool Supported(this GatherGoal goal) => goal is GatherGoal.LimitedPoints or GatherGoal.TimeAttack or GatherGoal.Items
        or GatherGoal.Chains or GatherGoal.Boons or GatherGoal.ChainsAndBoons or GatherGoal.Collectables or GatherGoal.CollectablesAndItems;

    /// <summary>Scored by chains (Solid Reason / Ageless Words for more attempts).</summary>
    public static bool ScoresChains(this GatherGoal goal) => goal is GatherGoal.Chains or GatherGoal.ChainsAndBoons;

    /// <summary>Scored by Gatherer's Boon (the Gifts for a better chance).</summary>
    public static bool ScoresBoons(this GatherGoal goal) => goal is GatherGoal.Boons or GatherGoal.ChainsAndBoons;

    /// <summary>The score can be worked out ahead from the character's GP and stats (chains and boons); the rest is learned by trying.</summary>
    public static bool Estimable(this GatherGoal goal) => goal.ScoresChains() || goal.ScoresBoons();

    /// <summary>Has collectables to gather (the collectable window opens on its gathering points).</summary>
    public static bool HasCollectables(this GatherGoal goal) => goal is GatherGoal.Collectables or GatherGoal.CollectablesAndItems;

    /// <summary>A fisher's own mission kind (113–122 and Tool Mastery's 315–317); red alerts and two-class missions aren't.</summary>
    public static bool IsFishing(this GatherGoal goal) => goal is >= GatherGoal.FishVariety and <= GatherGoal.FishToolMastery;

    /// <summary>A fisher's own mission kind the loop does now (everything but Tool Mastery).</summary>
    public static bool FisherSupported(this GatherGoal goal) => goal.IsFishing() && goal != GatherGoal.FishToolMastery;

    /// <summary>The time left is scored (10 points a second): a gatherer's time attack, and the fisher's three "as quickly as possible" kinds.</summary>
    public static bool ScoresTime(this GatherGoal goal) => goal is GatherGoal.TimeAttack or GatherGoal.FishVariety or GatherGoal.FishSpecified or GatherGoal.FishAny;

    /// <summary>A fisher's kind with limited bait: the mission's bait runs out, and with it the mission.</summary>
    public static bool LimitedBait(this GatherGoal goal) => goal is GatherGoal.FishVarietyLimitedBait or GatherGoal.FishLargestLimitedBait or GatherGoal.FishCollectablesLimitedBait;

    /// <summary>A fisher's kind that scores the size of the fish (larger fish, more points).</summary>
    public static bool ScoresSize(this GatherGoal goal) => goal is GatherGoal.FishLargestLimitedBait or GatherGoal.FishLargest or GatherGoal.FishSize or GatherGoal.FishNumberAndSize;

    /// <summary>A fisher's collectable kind: Collect is on and the catch is kept as a collectable.</summary>
    public static bool FishCollectables(this GatherGoal goal) => goal is GatherGoal.FishCollectablesLimitedBait or GatherGoal.FishCollectables;

    /// <summary>A fisher's variety kind: each kind of fish counts once.</summary>
    public static bool CountsVariety(this GatherGoal goal) => goal is GatherGoal.FishVariety or GatherGoal.FishVarietyLimitedBait;

    /// <summary>Why the loop doesn't take a gatherer's or fisher's own mission of this kind, for the Cosmic Exploration page; null when it does.</summary>
    public static string? SkipReason(this GatherGoal goal) => goal switch
    {
        GatherGoal.Reduction => "Reduction missions come in a later version",
        GatherGoal.ToolMastery => "Tool Mastery missions for gatherers come in a later version",
        GatherGoal.FishToolMastery => "Tool Mastery missions for fishers come in a later version",
        GatherGoal.Critical => "Red alert missions are left out: they end in gold or nothing",
        GatherGoal.None => "Not a gathering mission",
        _ => null,
    };
}
