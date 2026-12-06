using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using ECommons.Automation.UIInput;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.Game.WKS;
using Provenance.Core.Game;
using Provenance.Modules.Cosmic.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Cosmic.Game;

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
        => Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Quest>().GetRowOrDefault(65536 + UnlockQuests[(int)p])?.Name.ExtractText() ?? L("its quest");

    private static WKSManager* Manager => WKSManager.Instance();

    /// <summary>The game's Cosmic Exploration state is there (it's loaded on the planets): rank unlocks and missions done can be read.</summary>
    public static bool Loaded => Manager != null;
    public static bool MissionReadable => Manager != null && Manager->IsLoaded && Manager->TerritoryId == Services.ClientState.TerritoryType;

    /// <summary>The mission under way (WKSMissionUnit row), or 0.</summary>
    public static uint ActiveMission => Manager == null ? 0u : Manager->State.CurrentMission.MissionUnitRowId;
    public static uint Score => Manager == null ? 0u : Manager->State.CurrentMission.ScoreUInt;

    /// <summary>Golds in a row on this planet (the gold count), or -1 while unknown.</summary>
    public static int GoldStreak => Manager == null || !Manager->IsLoaded ? -1 : Manager->State.ConsecutiveGoldCount;

    /// <summary>The tier the mission under way has reached so far.</summary>
    public static Tier Rank
    {
        get
        {
            if (Manager == null) return Tier.None;
            var rank = Manager->State.CurrentMission.Rank;
            switch (rank)
            {
                case WKSMissionModule.MissionRank.Bronze: return Tier.Bronze;
                case WKSMissionModule.MissionRank.Silver: return Tier.Silver;
                case WKSMissionModule.MissionRank.Gold: return Tier.Gold;
                case WKSMissionModule.MissionRank.None:
                case WKSMissionModule.MissionRank.Failed:
                    return Tier.None;
                default:
                    if (unexpectedRankNoted != (int)rank)
                    {
                        unexpectedRankNoted = (int)rank;
                        DebugLog.Write("cosmic", $"unexpected mission rank {(int)rank} (mission {ActiveMission}); counted as no medal");
                    }
                    return Tier.None;
            }
        }
    }

    private static int unexpectedRankNoted = -1;

    /// <summary>The mission under way failed (as the game counts it).</summary>
    public static bool Failed => Manager != null && Manager->State.CurrentMission.Rank == WKSMissionModule.MissionRank.Failed;

    /// <summary>The mission's collected counters (what they count isn't known yet: logged for the first runs).</summary>
    public static (int Total, int Individual) Collected
        => Manager == null ? (0, 0) : (Manager->State.CurrentMission.CollectedTotal, Manager->State.CurrentMission.CollectedIndividual);

    /// <summary>
    /// Seconds the mission under way has left, and from where: the game's timer (<see cref="GameSecondsLeft"/>) while it
    /// agrees with the local clock, else the local clock counted from <paramref name="since"/> (<paramref name="exact"/>:
    /// when the mission was taken; otherwise when the run took it up). See <see cref="StellarGathering.PickSecondsLeft"/>.
    /// </summary>
    public static (double? Seconds, string Source) SecondsLeft(int timeLimitSeconds, DateTime? since, bool exact)
    {
        double? local = since is { } at && timeLimitSeconds > 0 ? timeLimitSeconds - (DateTime.UtcNow - at).TotalSeconds : null;
        return StellarGathering.PickSecondsLeft(GameSecondsLeft(timeLimitSeconds), local, exact);
    }

    public static (double? Seconds, string Source) SecondsLeft(CosmicMission mission, DateTime? since, bool exact)
        => SecondsLeft(mission.TimeLimitAt(ActiveMission == mission.Id ? Score : 0), since, exact);

    /// <summary>
    /// Seconds the mission under way has left by the game's own clock: the end time of its timer in the planet's
    /// content director (the second entry of its second list, where ICE reads it too, checked against the installed
    /// FFXIVClientStructs) against the server time. Null when it can't be read or doesn't fit the mission's time limit.
    /// </summary>
    public static double? GameSecondsLeft(int timeLimitSeconds)
        => MissionEndTimestamp is { } end ? StellarGathering.SecondsLeft(end,
            FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.GetServerTime(), timeLimitSeconds) : null;

    /// <summary>The native server deadline for the active mission, shared by its timer and registration identity checks.</summary>
    public static long? MissionEndTimestamp
    {
        get
        {
            var ui = UIState.Instance();
            if (ui == null || ActiveMission == 0) return null;
            var director = ui->MassivePcContentTodo.Director;
            if (director == null) return null;
            var sets = director->MassivePcContentTodos;
            if (sets.Length < 2) return null;
            var todos = sets[1];
            var count = todos.LongCount;
            if (count < 2 || count > 16) return null;
            ref var t = ref todos[1];
            return t.Enabled && t.EndTimestamp > 0 ? t.EndTimestamp : null;
        }
    }

    /// <summary>The gathering windows are open ("Gathering", "GatheringMasterpiece").</summary>
    public static bool GatheringWindowOpen => Interact.IsOpen("Gathering") || Interact.IsOpen("GatheringMasterpiece");

    /// <summary>Gathering, fishing (the rod out), casting, mid-action, in an event or a cutscene, or between areas.</summary>
    public static bool Busy
    {
        get
        {
            var c = Services.Condition;
            return c[ConditionFlag.Gathering] || c[ConditionFlag.ExecutingGatheringAction] || c[ConditionFlag.Fishing] || c[ConditionFlag.Casting] || c[ConditionFlag.ExecutingCraftingAction]
                   || c[ConditionFlag.OccupiedInEvent] || c[ConditionFlag.OccupiedInQuestEvent] || c[ConditionFlag.OccupiedInCutSceneEvent] || c[ConditionFlag.BetweenAreas];
        }
    }

    /// <summary>The active mission has qualified for its reward, including the first Tool Mastery threshold.</summary>
    public static bool CanReport(CosmicMission mission) => ActiveMission == mission.Id
        && (mission.Mastery ? mission.MasteryStage(Score) > 0 : Rank >= Tier.Bronze);

    /// <summary>The game or mission condition that presently prevents reporting.</summary>
    public static string? ReportBlocker(bool gatherer, CosmicMission? mission = null)
    {
        if (mission != null && ActiveMission != mission.Id) return L("the active mission changed");
        if (mission is { Mastery: true })
            return AbandonBlocker(gatherer) ?? (CanReport(mission) ? null : L("the first mastery score target has not been reached"));
        return StellarGathering.ReportBlocker(GatheringWindowOpen, Busy, Scene.Busy, Rank, gatherer);
    }

    /// <summary>Why the mission can't be abandoned now, or null.</summary>
    public static string? AbandonBlocker(bool gatherer)
        => StellarGathering.AbandonBlocker(GatheringWindowOpen, Busy, Scene.Busy, gatherer);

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
    public static bool Report(bool gatherer, CosmicMission? mission = null)
    {
        if (Manager == null || Manager->MissionModule == null || ReportBlocker(gatherer, mission) != null) return false;
        Manager->MissionModule->ReportMission();
        return true;
    }

    /// <summary>Abandons the mission under way; false (nothing sent) while <see cref="AbandonBlocker"/> says why not.</summary>
    public static bool Abandon(bool gatherer)
    {
        if (Manager == null || Manager->MissionModule == null || AbandonBlocker(gatherer) != null) return false;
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

    /// <summary>
    /// Clicks a board tab's button (17 basic, 18 provisional, 19 critical, 20 Tool Mastery: the window's four tab buttons
    /// in a row). False when the board isn't open or that tab's button isn't there to click (Tool Mastery only shows on
    /// Auxesia). A click is the player's own way in, so it doesn't wait for the game's scene to settle.
    /// </summary>
    public static bool ShowTab(BoardTab tab)
    {
        var board = Interact.Ready("WKSMission");
        if (board == null) return false;
        var button = board->GetComponentButtonById(17 + (uint)tab);
        if (!Interact.ButtonReady(button)) return false;
        button->ClickAddonButton(board);
        return true;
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
