using System;
using System.Collections.Generic;
using System.Linq;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Cosmic.Logic;

/// <summary>Cosmic Exploration's planets, in the game's own order (WKSManager's planet index).</summary>
public enum Planet : byte
{
    SinusArdorum = 0,
    Phaenna = 1,
    Oizys = 2,
    Auxesia = 3,
}

public static class Planets
{
    public static readonly Planet[] All = { Planet.SinusArdorum, Planet.Phaenna, Planet.Oizys, Planet.Auxesia };

    /// <summary>Cosmocredits: earned on every planet, spent at the Cosmocredit Exchange on every planet.</summary>
    public const uint Cosmocredit = 45690;
    public const int CosmocreditCap = 30000;
    /// <summary>Each planet's own credits cap here; they only buy Cosmic Fortunes draws, on their own planet.</summary>
    public const int PlanetCreditCap = 10000;

    public static string Name(this Planet p) => p switch
    {
        Planet.SinusArdorum => "Sinus Ardorum",
        Planet.Phaenna => "Phaenna",
        Planet.Oizys => "Oizys",
        _ => "Auxesia",
    };

    /// <summary>TerritoryType row of the planet.</summary>
    public static uint Territory(this Planet p) => p switch
    {
        Planet.SinusArdorum => 1237,
        Planet.Phaenna => 1291,
        Planet.Oizys => 1310,
        _ => 1319,
    };

    /// <summary>Dronebits cap here; they buy Drone Modules (Oizys and Auxesia only).</summary>
    public const int DronebitCap = 5000;

    /// <summary>The planet's dronebits (Oizys, Auxesia), or 0 where there are none.</summary>
    public static uint Dronebit(this Planet p) => p switch
    {
        Planet.Oizys => 49170,
        Planet.Auxesia => 49171,
        _ => 0,
    };

    /// <summary>The planet's own credit (Lunar Credit on Sinus Ardorum).</summary>
    public static uint CreditItem(this Planet p) => p switch
    {
        Planet.SinusArdorum => 45691,
        Planet.Phaenna => 48146,
        Planet.Oizys => 48147,
        _ => 48148,
    };

    public static uint ExplorationToken(this Planet p) => p switch
    {
        Planet.Phaenna => 47594,
        Planet.Oizys => 49802,
        Planet.Auxesia => 52092,
        _ => 0,
    };

    public static Planet? OfTerritory(uint territory)
    {
        foreach (var p in All)
            if (p.Territory() == territory) return p;
        return null;
    }

    /// <summary>The planet a WKSMissionUnit row belongs to: missions sit in one block of rows per planet.</summary>
    public static Planet OfMission(uint missionId) => missionId switch
    {
        <= 544 => Planet.SinusArdorum,
        <= 1039 => Planet.Phaenna,
        <= 1369 => Planet.Oizys,
        _ => Planet.Auxesia,
    };
}

/// <summary>A mission's class (the game's LevelGroup): D to A, and A's harder EX and EX+.</summary>
public enum MissionRank : byte
{
    D = 1,
    C = 2,
    B = 3,
    A = 4,
    EX = 5,
    EXPlus = 6,
}

public static class MissionRanks
{
    public static string Label(this MissionRank r) => r switch
    {
        MissionRank.EX => "EX",
        MissionRank.EXPlus => "EX+",
        _ => r.ToString(),
    };

    /// <summary>The class level a rank opens at (it also needs missions of the rank below, see <see cref="CosmicPicker.RankOpen"/>).</summary>
    public static int Level(this MissionRank r) => r switch
    {
        MissionRank.D => 10,
        MissionRank.C => 50,
        MissionRank.B => 90,
        _ => 100,
    };
}

/// <summary>What sets a mission apart from a basic one; the extras on the Cosmic Exploration page pick which the loop takes.</summary>
[Flags]
public enum MissionKind
{
    None = 0,
    /// <summary>Only during a red alert.</summary>
    Critical = 1 << 0,
    /// <summary>Opens once the one before it in its chain is done.</summary>
    Chained = 1 << 1,
    /// <summary>Only in certain weather.</summary>
    Weather = 1 << 2,
    /// <summary>Only at certain Eorzea times.</summary>
    Time = 1 << 3,
    /// <summary>Tool Mastery (Auxesia).</summary>
    Master = 1 << 4,
    /// <summary>A gatherer collects what a crafter then makes (Sinus Ardorum).</summary>
    TwoClass = 1 << 5,
}

/// <summary>The special action a mission lends (a duty action for gatherers).</summary>
public enum StellarAction : byte
{
    None,
    MaterialMiracle,
    SteadyHand,
    /// <summary>Collector's Stellar Standard (gatherers' collectables): the next Brazen or Meticulous works better.</summary>
    CollectorsStandard,
    /// <summary>Greater Reach (gatherers, Oizys and Auxesia): lights up on chain 4, 8, 12 and 16; no fixed count of uses.</summary>
    GreaterReach,
    /// <summary>Stellar Hookset (fishers' number-and-size and collectable missions): a hookset that negates Inefficient Hooking and raises the fish's rating; no fixed count of uses (60 s recast).</summary>
    StellarHookset,
    /// <summary>The charged hookset supplied on Auxesia's Tool Mastery fishing missions.</summary>
    MasteryHookset,
    /// <summary>Multihook (fishers, Oizys and Auxesia): a chance to land the next catch twice; a few charges, not while mooching.</summary>
    Multihook,
}

/// <param name="IngredientId">The one ingredient a mission recipe takes (the mission's Cosmic Containers, or an earlier step's result).</param>
public sealed record MissionStep(uint RecipeId, uint ItemId, uint IngredientId, int IngredientAmount, int Yield);

/// <summary>An item the objective asks for, and how many.</summary>
public sealed record MissionTarget(uint ItemId, int Count);

/// <summary>Bait a fishing mission hands out, and how much (<see cref="UnlimitedCount"/> and up: as much as the mission takes).</summary>
public sealed record MissionBait(uint ItemId, int Count)
{
    /// <summary>The count the game gives bait that doesn't run out.</summary>
    public const int UnlimitedCount = 999;

    public bool Unlimited => Count >= UnlimitedCount;
}

/// <summary>Where a mission happens: the middle of its map marker in world coordinates (x, z), and how far it reaches.</summary>
public sealed record MissionMarker(float X, float Z, float Radius);

/// <summary>
/// One objective of a mission (a WKSMissionToDo row). Most missions have one; Tool Mastery missions have three in a row
/// (each with its own score to reach) and a red alert's missions two (gather, then deliver).
/// </summary>
/// <param name="Text">Its WKSMissionText row, which says what is scored (<see cref="GatherGoals.FromText"/>).</param>
/// <param name="Type">The game's MissionType (1 items or score, 3 chains, 4 boons, 5 both, 8 time attack, 10 red alert, …).</param>
/// <param name="Bronze">The score for bronze; 0 where bronze is bringing the items asked for.</param>
/// <param name="MapMarker">Its WKSMissionMapMarker row (the key of the shipped gathering routes), or 0.</param>
/// <param name="ScoredItems">The items whose number or collectability is scored, where the objective names them.</param>
/// <param name="ActionCharges">Uses of <paramref name="Action"/>; 0 where it has no fixed count (Greater Reach, Stellar Hookset).</param>
public sealed record MissionObjective(
    uint Text,
    GatherGoal Goal,
    int Type,
    int Bronze,
    uint MapMarker,
    MissionMarker? Marker,
    IReadOnlyList<MissionTarget> Targets,
    IReadOnlyList<uint> ScoredItems,
    StellarAction Action,
    int ActionCharges)
{
    /// <summary>Time awarded for reaching this Tool Mastery threshold (WKSMissionToDoRecover).</summary>
    public int BonusSeconds { get; init; }
    /// <summary>A fisher's variety kinds: how many different fish (WKSMissionToDo's RequiredFishVariety, <c>Unknown9</c> in Dalamud's Lumina).</summary>
    public int FishVariety { get; init; }

    /// <summary>A fisher's "so many fish" kind: how many (RequiredFishQuantity, <c>Unknown17</c> in Dalamud's Lumina).</summary>
    public int FishCount { get; init; }

    /// <summary>
    /// The objective's own fishing hole (a FishingSpot row from 10040 up, with fish no other mission has), or 0 when it
    /// couldn't be told (see <see cref="MissionSpots"/>).
    /// </summary>
    public uint FishingSpot { get; init; }

    /// <summary>The fish living at <see cref="FishingSpot"/> (its FishingSpot row's items); empty when unknown.</summary>
    public IReadOnlyList<uint> AreaFish { get; init; } = Array.Empty<uint>();
}

/// <summary>Research data a mission pays towards a class's cosmic tool, at bronze (silver pays four times, gold five).</summary>
/// <param name="ClassJob">The class whose tool gets it (8 Carpenter … 18 Fisher).</param>
/// <param name="Type">The research type, 1 to 7 (I to VII).</param>
public sealed record ResearchGain(uint ClassJob, int Type, int Amount);

/// <param name="Cosmocredits">Base amounts: a better score pays more (learned per mission, see <see cref="MissionRecord"/>).</param>
/// <param name="TokenItem">Exploration Tokens on later planets' harder missions, or 0.</param>
public sealed record MissionReward(int Cosmocredits, int PlanetCredits, int Dronebits, uint TokenItem = 0, int Tokens = 0)
{
    public IReadOnlyList<int> ExperienceModifiers { get; init; } = Array.Empty<int>();

    /// <summary>The research data it pays, per class and type (none on missions that pay none).</summary>
    public IReadOnlyList<ResearchGain> Research { get; init; } = Array.Empty<ResearchGain>();

    /// <summary>Cosmic class score at bronze, from measured runs (the game data doesn't say); 0 when unknown.</summary>
    public int Score { get; init; }
}

/// <summary>A stellar mission (WKSMissionUnit row) with what the loop needs to judge and do it.</summary>
/// <param name="ClassJob">ClassJob row (8 Carpenter … 18 Fisher); <paramref name="SecondClassJob"/> on two-class missions.</param>
/// <param name="Silver">Score for silver; <paramref name="Gold"/> for gold. Bronze is finishing at all.</param>
/// <param name="Steps">The recipes in crafting order, the ones in between first; empty for gatherers.</param>
/// <param name="Targets">What the objective asks for: one item mostly, three different ones on some missions.</param>
/// <param name="Previous">The mission before it in its chain, or 0.</param>
/// <param name="Marker">Where gatherers (and fishers) work, from the mission's map marker; null for crafting missions.</param>
/// <param name="Bait">The bait a fishing mission hands out, or 0 (the last one listed when it hands out two; see <see cref="Baits"/>).</param>
/// <param name="Objectives">Every objective in order (empty when the data had none); the first decides <see cref="Goal"/>.</param>
public sealed record CosmicMission(
    uint Id,
    string Name,
    Planet Planet,
    uint ClassJob,
    uint SecondClassJob,
    MissionRank Rank,
    MissionKind Kinds,
    int TimeLimitSeconds,
    int Silver,
    int Gold,
    IReadOnlyList<MissionStep> Steps,
    uint SuppliedItem,
    int SuppliedCount,
    IReadOnlyList<MissionTarget> Targets,
    StellarAction Action,
    int ActionCharges,
    MissionReward Reward,
    uint Previous = 0,
    MissionMarker? Marker = null,
    uint Bait = 0,
    IReadOnlyList<MissionObjective>? Objectives = null)
{
    public bool IsCraft => Steps.Count > 0;

    /// <summary>Every bait a fishing mission hands out, in the order listed, with how much; empty for other missions.</summary>
    public IReadOnlyList<MissionBait> Baits { get; init; } = Array.Empty<MissionBait>();

    /// <summary>The first objective, or null.</summary>
    public MissionObjective? Objective => Objectives is { Count: > 0 } o ? o[0] : null;

    /// <summary>What the mission scores (from its first objective); <see cref="GatherGoal.None"/> for crafting missions.</summary>
    public GatherGoal Goal => IsCraft ? GatherGoal.None : Objective?.Goal ?? GatherGoal.None;

    public bool Mastery => Goal is GatherGoal.ToolMastery or GatherGoal.FishToolMastery
        || IsCraft && Is(MissionKind.Master) && Objective?.Text == 309;

    /// <summary>The highest <see cref="MasteryStage"/>: both mastery score targets reached.</summary>
    public const int TopMasteryStage = 2;
    public bool MasteryStagesKnown => Objectives is { Count: 3 } stages && stages.All(o => o.Text == stages[0].Text)
        && stages[0].Bronze > 0 && stages[1].Bronze > stages[0].Bronze && stages[2].Bronze == 0;

    /// <summary>Two score thresholds grant time, action charges and GP. The third stage runs for the remaining time.</summary>
    public int MasteryStage(uint score) => !Mastery || !MasteryStagesKnown ? 0
        : score >= Objectives![1].Bronze ? 2 : score >= Objectives[0].Bronze ? 1 : 0;
    public int TimeLimitAt(uint score) => TimeLimitSeconds + (Mastery ? Objectives?.Take(MasteryStage(score)).Sum(o => o.BonusSeconds) ?? 0 : 0);

    /// <summary>The gathering or fishing technique scored throughout all three stages.</summary>
    public GatherGoal WorkGoal => Objective?.Text switch
    {
        312 => GatherGoal.Items, 313 => GatherGoal.ChainsAndBoons, 314 => GatherGoal.CollectablesAndItems,
        315 => GatherGoal.FishNumberAndSize, 316 => GatherGoal.FishCollectables, 317 => GatherGoal.FishLargest,
        _ => Goal,
    };

    /// <remarks>A crafter's Master row needs the mastery objective (text 309); a gatherer's keeps the old rule (only broken stages).</remarks>
    public string? WorkProblem => Mastery && !MasteryStagesKnown || IsCraft && Is(MissionKind.Master) && !Mastery
            ? L("Its three Tool Mastery stages are missing or inconsistent")
        : Goal == GatherGoal.Reduction && Targets.Count != 1 ? L("Its reduced item is missing from the mission data") : null;

    /// <summary>The score for bronze (first objective); 0 where bronze is bringing the items asked for.</summary>
    public int Bronze => Objective?.Bronze ?? 0;

    /// <summary>The WKSMissionMapMarker row of the first objective (the shipped routes' key), or 0.</summary>
    public uint MapMarker => Objective?.MapMarker ?? 0;

    /// <summary>The items the first objective scores, where it names them.</summary>
    public IReadOnlyList<uint> ScoredItems => Objective?.ScoredItems ?? Array.Empty<uint>();

    /// <summary>A miner's or botanist's own mission (not two-class) of a kind the loop does.</summary>
    public bool IsGatherMission => ClassJob is 16 or 17 && SecondClassJob == 0 && Goal.Supported() && WorkProblem == null;

    /// <summary>A fisher's own mission (not two-class, not a red alert) of a kind the loop does.</summary>
    public bool IsFisherMission => ClassJob == 18 && SecondClassJob == 0 && Goal.FisherSupported() && WorkProblem == null;

    /// <summary>A gatherer's or fisher's own mission the loop does: tried, measured and judged by its runs (<see cref="CosmicPicker.JudgeGatherer"/>, runs noted with <see cref="MissionRecord.AddGatherRun"/>).</summary>
    public bool IsOwnMission => IsGatherMission || IsFisherMission;

    /// <summary>A fisher's variety kinds: how many different fish (first objective).</summary>
    public int FishVariety => Objective?.FishVariety ?? 0;

    /// <summary>A fisher's "so many fish" kind: how many (first objective).</summary>
    public int FishCount => Objective?.FishCount ?? 0;

    /// <summary>The first objective's own fishing hole (FishingSpot row), or 0.</summary>
    public uint FishingSpot => Objective?.FishingSpot ?? 0;

    /// <summary>The fish living at the first objective's fishing hole; empty when unknown.</summary>
    public IReadOnlyList<uint> AreaFish => Objective?.AreaFish ?? Array.Empty<uint>();

    /// <summary>The bait a limited-bait mission hands out, all of it together; 0 when no bait runs out (or none is handed out).</summary>
    public int BaitBudget => Baits.Any(b => !b.Unlimited) ? Baits.Where(b => !b.Unlimited).Sum(b => b.Count) : 0;

    /// <summary>The tier a mission score comes to here (bronze from <see cref="Bronze"/>, or from any score above 0 when it's 0).</summary>
    public Tier TierOf(int score) => MissionScore.TierOf(score, Bronze, Silver, Gold);

    /// <summary>The recipe whose result the objective counts.</summary>
    public MissionStep? Final => Steps.Count == 0 ? null : Steps[^1];

    public bool Is(MissionKind kind) => (Kinds & kind) != 0;

    /// <summary>
    /// A mission name as the sheet has it, without the level-sync glyph or a repeated "EX: "/"EX+: " (the rank says it).
    /// A Tool Mastery title keeps its "Master: " (in every client language), which tells those rows apart.
    /// </summary>
    public static string CleanName(string name)
    {
        name = name.TrimStart('', ' ');
        foreach (var prefix in new[] { "EX+: ", "EX: " })
            if (name.StartsWith(prefix, StringComparison.Ordinal)) return name[prefix.Length..].Trim();
        return name.Trim();
    }

    /// <summary>"B: Data Entry Paper".</summary>
    public string Label => Is(MissionKind.Master) ? Name : $"{Rank.Label()}: {Name}";
}
