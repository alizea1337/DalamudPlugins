using System;
using System.Collections.Generic;
using Provenance.Modules.Cosmic.Logic;

namespace Provenance.Modules.Cosmic;

/// <summary>What the Cosmic Exploration loop works toward.</summary>
public enum CosmicGoal
{
    /// <summary>Earn a set number of Cosmocredits.</summary>
    Cosmocredits,
    /// <summary>Earn what the shopping list costs, then buy it.</summary>
    ShoppingList,
    /// <summary>Keep going until stopped (or the time limit).</summary>
    UntilStopped,
    /// <summary>Raise the ticked classes' cosmic tools to the target stage, upgrading them at Researchingway.</summary>
    Tools,
    /// <summary>Raise the ticked classes' cosmic class score to the target.</summary>
    ClassScore,
    ClassLevel,
    /// <summary>Do the ticked missions on gold (all those not yet on gold start ticked), taking others while none is on the board.</summary>
    SelectedMissions,
}

/// <summary>The extras the loop may take on, picked on the Cosmic Exploration page.</summary>
[Flags]
public enum CosmicExtra
{
    None = 0,
    CriticalMissions = 1 << 0,
    RedAlerts = 1 << 1,
    ChainedMissions = 1 << 2,
    WeatherTimeMissions = 1 << 3,
    TwoClassMissions = 1 << 4,
    MasterMissions = 1 << 5,
    CosmicFortunes = 1 << 6,
    MechOps = 1 << 7,
    MateriaAtCap = 1 << 8,
    ArtifactSearch = 1 << 9,
}

/// <summary>Something on the Cosmic Exploration shopping list.</summary>
[Serializable]
public sealed class CosmicWish
{
    public uint ItemId { get; set; }
    public int Count { get; set; } = 1;
}

[Serializable]
public sealed class CosmicSettings
{
    /// <summary>The planet the loop works on (Logic.Planet), or -1: the one you're on, else the newest unlocked.</summary>
    public int Planet { get; set; } = -1;
    /// <summary>ClassJob rows the loop may use.</summary>
    public List<uint> Classes { get; set; } = new();
    public CosmicGoal Goal { get; set; } = CosmicGoal.Cosmocredits;
    /// <summary>For the Cosmocredits goal: stop once you have this many.</summary>
    public int CreditsTarget { get; set; } = 10000;
    /// <summary>Stop after this many minutes, whatever the goal (0: no limit).</summary>
    public int TimeLimitMinutes { get; set; }
    /// <summary>Take nothing above class A: no EX or EX+ missions, even when they'd reach gold.</summary>
    public bool NoExMissions { get; set; }
    public CosmicExtra Extras { get; set; } = CosmicExtra.CriticalMissions | CosmicExtra.RedAlerts | CosmicExtra.ChainedMissions | CosmicExtra.WeatherTimeMissions;
    public CosmicToolHistory ToolHistory { get; set; } = new();
    /// <summary>The "Selected missions" goal's ticks (only the player's changes; see <see cref="MissionSelection"/>).</summary>
    public MissionSelection Selection { get; set; } = new();
    public List<CosmicWish> Shopping { get; set; } = new();
    public Core.Logic.Run.ExchangeBalance? PendingPurchase { get; set; }
    public ulong PurchaseOwner { get; set; }
    public bool PendingArtifactModule { get; set; }
    public List<Logic.ArtifactModule> ArtifactModules { get; set; } = new();
    /// <summary>The plan's food and medicine suggestion was taken: use the crafting food and medicine while they last.</summary>
    public bool UseConsumables { get; set; }
    /// <summary>Which way <see cref="Records"/> were learned; older ones are dropped on load (they stopped after one craft).</summary>
    public int RecordsVersion { get; set; }
    /// <summary>What runs of each mission came to (keyed by WKSMissionUnit row).</summary>
    public Dictionary<uint, Logic.MissionRecord> Records { get; set; } = new();

    /// <summary>Miners' and botanists' missions: gathering points found in mission areas the shipped routes don't cover (map marker row → point ids; their positions are learned with the order run's).</summary>
    public Dictionary<uint, List<uint>> MarkerPoints { get; set; } = new();
    /// <summary>Fishers' missions: the place to stand that last worked in a mission area (map marker row → x, y, z), tried first next time.</summary>
    public Dictionary<uint, float[]> MarkerStands { get; set; } = new();
    /// <summary>Attempts a mission's gathering point last opened with, per class (16, 17), for the score estimate.</summary>
    public Dictionary<uint, int> GatherAttempts { get; set; } = new();
    /// <summary>The boon chance last seen on a mission's gathering points, without the Gifts (WKSMissionUnit row → percent).</summary>
    public Dictionary<uint, int> BoonSeen { get; set; } = new();

    /// <summary>For the tool and class score goals: how much each class matters (ClassJob row → weight; higher goes first).</summary>
    public Dictionary<uint, int> Weights { get; set; } = new();
    /// <summary>For the tool goal: the stage to raise the tools to (0 the first prototype … 19 the final tool).</summary>
    public int ToolTarget { get; set; } = Logic.CosmicTools.FinalStage;
    /// <summary>For the class score goal: the score to raise each class to.</summary>
    public int ScoreTarget { get; set; } = Logic.CosmicTools.ScoreTitle;
    public int LevelTarget { get; set; } = Logic.CosmicGoals.LastLevel;
    /// <summary>Apply to pilot in a mech operation. Otherwise join on the ground without spending a licence.</summary>
    public bool ApplyAsPilot { get; set; }
    public bool BuyPilotLicence { get; set; }
    /// <summary>Paid application requests issued for operations which may still be open, across characters and planets.</summary>
    public List<Logic.PilotLicencePurchase> PilotPurchases { get; set; } = new();
    /// <summary>Upgrade a tool at Researchingway as soon as it has the research (off: the run stops and says so).</summary>
    public bool UpgradeTools { get; set; } = true;
    /// <summary>Upgrade tools that have materia melded too (off: the run stops first and asks).</summary>
    public bool UpgradeWithMateria { get; set; }

    /// <summary>
    /// Food and medicine are used: the plan's suggestion was taken, or the goal is the cosmic tools or class score
    /// (there the ones picked on the Character page are used while they last).
    /// </summary>
    public bool EatsConsumables => UseConsumables || Goal is CosmicGoal.Tools or CosmicGoal.ClassScore;

    /// <summary>A class's weight (50 when it hasn't been set).</summary>
    public int Weight(uint classJob) => Weights.TryGetValue(classJob, out var w) ? w : DefaultWeight;
    public const int DefaultWeight = 50;

    public bool Has(CosmicExtra extra) => extra != CosmicExtra.None && (Extras & extra) == extra;

    /// <summary>The special kinds the ticked extras let in (two-class when its extra is on; its second class is checked per mission).</summary>
    public MissionKind EnabledKinds()
    {
        var kinds = MissionKind.None;
        if (Has(CosmicExtra.ChainedMissions)) kinds |= MissionKind.Chained;
        if (Has(CosmicExtra.WeatherTimeMissions)) kinds |= MissionKind.Weather | MissionKind.Time;
        if (Has(CosmicExtra.MasterMissions)) kinds |= MissionKind.Master;
        if (Has(CosmicExtra.TwoClassMissions)) kinds |= MissionKind.TwoClass;
        return kinds;
    }

    /// <summary>Why these settings leave a mission's kind out, or null when they let it in.</summary>
    /// <param name="extrasOverridden">A mission ticked under "Selected missions": taken whatever the extras say.</param>
    public string? KindProblem(CosmicMission mission, bool extrasOverridden = false)
        => CosmicBoard.KindProblem(mission, EnabledKinds(), NoExMissions, Classes, extrasOverridden);

    public bool Allows(CosmicMission mission) => KindProblem(mission) == null;
}
