using System;
using System.Collections.Generic;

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
}

/// <param name="IngredientId">The one ingredient a mission recipe takes (the mission's Cosmic Containers, or an earlier step's result).</param>
public sealed record MissionStep(uint RecipeId, uint ItemId, uint IngredientId, int IngredientAmount, int Yield);

/// <summary>An item the objective asks for, and how many.</summary>
public sealed record MissionTarget(uint ItemId, int Count);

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
    int ActionCharges);

/// <summary>Research data a mission pays towards a class's cosmic tool, at bronze (silver pays four times, gold five).</summary>
/// <param name="ClassJob">The class whose tool gets it (8 Carpenter … 18 Fisher).</param>
/// <param name="Type">The research type, 1 to 7 (I to VII).</param>
public sealed record ResearchGain(uint ClassJob, int Type, int Amount);

/// <param name="Cosmocredits">Base amounts: a better score pays more (learned per mission, see <see cref="MissionRecord"/>).</param>
/// <param name="TokenItem">Exploration Tokens on later planets' harder missions, or 0.</param>
public sealed record MissionReward(int Cosmocredits, int PlanetCredits, int Dronebits, uint TokenItem = 0, int Tokens = 0)
{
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
/// <param name="Bait">The bait a fishing mission hands out, or 0.</param>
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

    /// <summary>The first objective, or null.</summary>
    public MissionObjective? Objective => Objectives is { Count: > 0 } o ? o[0] : null;

    /// <summary>What the mission scores (from its first objective); <see cref="GatherGoal.None"/> for crafting missions.</summary>
    public GatherGoal Goal => IsCraft ? GatherGoal.None : Objective?.Goal ?? GatherGoal.None;

    /// <summary>The score for bronze (first objective); 0 where bronze is bringing the items asked for.</summary>
    public int Bronze => Objective?.Bronze ?? 0;

    /// <summary>The WKSMissionMapMarker row of the first objective (the shipped routes' key), or 0.</summary>
    public uint MapMarker => Objective?.MapMarker ?? 0;

    /// <summary>The items the first objective scores, where it names them.</summary>
    public IReadOnlyList<uint> ScoredItems => Objective?.ScoredItems ?? Array.Empty<uint>();

    /// <summary>A miner's or botanist's own mission (not two-class) of a kind the loop does.</summary>
    public bool IsGatherMission => ClassJob is 16 or 17 && SecondClassJob == 0 && Goal.Supported();

    /// <summary>The tier a mission score comes to here (bronze from <see cref="Bronze"/>, or from any score above 0 when it's 0).</summary>
    public Tier TierOf(int score) => MissionScore.TierOf(score, Bronze, Silver, Gold);

    /// <summary>The recipe whose result the objective counts.</summary>
    public MissionStep? Final => Steps.Count == 0 ? null : Steps[^1];

    public bool Is(MissionKind kind) => (Kinds & kind) != 0;

    /// <summary>"B: Data Entry Paper".</summary>
    public string Label => $"{Rank.Label()}: {Name}";
}
