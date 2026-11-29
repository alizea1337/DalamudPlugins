using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.Game.WKS;
using Provenance.Core.Cosmic;

namespace Provenance.Integrations;

/// <summary>
/// Cosmic Exploration in the game: which planet you're on and which are open, the mission under way and its score,
/// the mission board, and taking, reporting and abandoning missions. Board handling follows what ECommons' window
/// wrappers expose; taking and reporting call the game's own mission module (FFXIVClientStructs).
/// </summary>
internal static unsafe class Cosmic
{
    /// <summary>The quest that opens each planet (Questionable's quest paths name them).</summary>
    private static readonly uint[] UnlockQuests = { 5253, 5409, 5448, 5483 };

    public static Planet? CurrentPlanet => Planets.OfTerritory(Services.ClientState.TerritoryType);

    public static bool Unlocked(Planet p) => QuestManager.IsQuestComplete(65536 + UnlockQuests[(int)p]);

    /// <summary>The newest planet you can go to, or null when Cosmic Exploration isn't open yet.</summary>
    public static Planet? Newest => Planets.All.Reverse().Cast<Planet?>().FirstOrDefault(p => Unlocked(p!.Value));

    /// <summary>The unlock quest's name, for the planet picker: "Go Forth, Brave Explorers".</summary>
    public static string UnlockQuestName(Planet p)
        => Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Quest>().GetRowOrDefault(65536 + UnlockQuests[(int)p])?.Name.ExtractText() ?? "its quest";

    private static WKSManager* Manager => WKSManager.Instance();

    /// <summary>The game's Cosmic Exploration state is there (it's loaded on the planets): rank unlocks and missions done can be read.</summary>
    public static bool Loaded => Manager != null;

    /// <summary>The mission under way (WKSMissionUnit row), or 0.</summary>
    public static uint ActiveMission => Manager == null ? 0u : Manager->State.CurrentMission.MissionUnitRowId;
    public static uint Score => Manager == null ? 0u : Manager->State.CurrentMission.ScoreUInt;

    /// <summary>Golds in a row on this planet (the gold count), or -1 while unknown.</summary>
    public static int GoldStreak => Manager == null || !Manager->IsLoaded ? -1 : Manager->State.ConsecutiveGoldCount;

    /// <summary>The tier the mission under way has reached so far.</summary>
    public static Tier Rank => Manager == null ? Tier.None : (int)Manager->State.CurrentMission.Rank switch
    {
        1 => Tier.Bronze,
        2 => Tier.Silver,
        3 => Tier.Gold,
        _ => Tier.None,
    };

    /// <summary>The mission under way failed (its time ran out below bronze, as the game counts it).</summary>
    public static bool Failed => Manager != null && (int)Manager->State.CurrentMission.Rank == 4;

    /// <summary>The mission's collected counters (what they count isn't known yet: logged for the first runs).</summary>
    public static (int Total, int Individual) Collected
        => Manager == null ? (0, 0) : (Manager->State.CurrentMission.CollectedTotal, Manager->State.CurrentMission.CollectedIndividual);

    /// <summary>
    /// Seconds the mission under way has left by the game's own clock: the end time of its timer in the planet's
    /// content director (where ICE reads it too, checked against the installed FFXIVClientStructs) against the server
    /// time. Null when it can't be read or doesn't fit the mission's time limit; the run then counts from when it took it.
    /// </summary>
    public static double? GameSecondsLeft(int timeLimitSeconds)
    {
        var ui = UIState.Instance();
        if (ui == null || ActiveMission == 0) return null;
        var director = ui->MassivePcContentTodo.Director;
        if (director == null) return null;
        var sets = director->MassivePcContentTodos;
        if (sets.Length < 2) return null;
        var todos = sets[1];
        var count = todos.LongCount;
        if (count <= 0 || count > 16) return null;
        var now = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.GetServerTime();
        // The mission's timer is the second entry of the second set; any other enabled one with an end time will do.
        for (var pass = 0; pass < 2; pass++)
            for (long i = 0; i < count; i++)
            {
                if (pass == 0 && i != 1 || pass == 1 && i == 1) continue;
                ref var t = ref todos[i];
                if (!t.Enabled || t.EndTimestamp <= 0) continue;
                if (Core.Cosmic.StellarGathering.SecondsLeft(t.EndTimestamp, now, timeLimitSeconds) is { } left) return left;
            }
        return null;
    }

    /// <summary>The gathering windows are open ("Gathering", "GatheringMasterpiece").</summary>
    public static bool GatheringWindowOpen => Interact.IsOpen("Gathering") || Interact.IsOpen("GatheringMasterpiece");

    /// <summary>Gathering, casting, mid-action, in an event or a cutscene, or between areas.</summary>
    public static bool Busy
    {
        get
        {
            var c = Services.Condition;
            return c[ConditionFlag.Gathering] || c[ConditionFlag.ExecutingGatheringAction] || c[ConditionFlag.Casting] || c[ConditionFlag.ExecutingCraftingAction]
                   || c[ConditionFlag.OccupiedInEvent] || c[ConditionFlag.OccupiedInQuestEvent] || c[ConditionFlag.OccupiedInCutSceneEvent] || c[ConditionFlag.BetweenAreas];
        }
    }

    /// <summary>Why the mission can't be reported now (a window open, busy, the game mid-scene, below bronze), or null.</summary>
    public static string? ReportBlocker()
        => Core.Cosmic.StellarGathering.ReportBlocker(GatheringWindowOpen, Busy, DeliveryWindow.SceneBusy, Rank);

    /// <summary>Why the mission can't be abandoned now, or null.</summary>
    public static string? AbandonBlocker()
        => Core.Cosmic.StellarGathering.AbandonBlocker(GatheringWindowOpen, Busy, DeliveryWindow.SceneBusy);

    public static bool Completed(uint mission) => Manager != null && Manager->IsMissionCompleted(mission);
    public static bool Golded(uint mission) => Manager != null && Manager->IsMissionGolded(mission);

    public static int Credits => GameState.CurrencyCount(Planets.Cosmocredit);

    public static bool Accept(uint mission)
    {
        if (Manager == null || Manager->MissionModule == null) return false;
        Manager->MissionModule->InitiateMission((ushort)mission);
        return true;
    }

    /// <summary>Reports the mission under way; false (nothing sent) while <see cref="ReportBlocker"/> says why not.</summary>
    public static bool Report()
    {
        if (Manager == null || Manager->MissionModule == null || ReportBlocker() != null) return false;
        Manager->MissionModule->ReportMission();
        return true;
    }

    /// <summary>Abandons the mission under way; false (nothing sent) while <see cref="AbandonBlocker"/> says why not.</summary>
    public static bool Abandon()
    {
        if (Manager == null || Manager->MissionModule == null || AbandonBlocker() != null) return false;
        Manager->MissionModule->AbandonMission();
        return true;
    }

    public static bool BoardOpen => Interact.Ready("WKSMission") != null;

    /// <summary>Opens the mission board from the planet's HUD. False when the HUD isn't there.</summary>
    public static bool OpenBoard()
    {
        var hud = Interact.Ready("WKSHud");
        if (hud == null) return false;
        new AddonMaster.WKSHud((nint)hud).Mission();
        return true;
    }

    /// <summary>Which board tab is showing: 0 basic, 1 provisional, 2 critical (as the window counts them).</summary>
    public static uint BoardTab
    {
        get
        {
            var board = Interact.Ready("WKSMission");
            return board == null ? uint.MaxValue : new AddonMaster.WKSMission((nint)board).CurrentTab;
        }
    }

    public static void ShowTab(bool provisional)
    {
        var board = Interact.Ready("WKSMission");
        if (board == null) return;
        var m = new AddonMaster.WKSMission((nint)board);
        if (provisional) m.ProvisionalMissions();
        else m.BasicMissions();
    }

    /// <summary>The missions the board lists on the tab showing (for the class it shows), or null when it isn't open.</summary>
    public static List<uint>? Board()
    {
        var board = Interact.Ready("WKSMission");
        if (board == null) return null;
        try
        {
            return new AddonMaster.WKSMission((nint)board).StellerMissions.Select(e => e.MissionId).Where(id => id != 0).ToList();
        }
        catch (Exception e)
        {
            Services.Log.Debug("Couldn't read the mission board: {Message}", e.Message);
            return new List<uint>();
        }
    }

    public static void CloseBoard() => Interact.Close("WKSMission");
}
