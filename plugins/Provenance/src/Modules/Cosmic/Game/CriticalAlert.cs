using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Game.WKS;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using Provenance.Core.Game;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Modules.Cosmic.Logic;

namespace Provenance.Modules.Cosmic.Game;

internal sealed record CriticalAlert(int EventId, int Variant, CriticalDemand Demand, IReadOnlySet<uint> Missions)
{
    private const uint CollectionScript = 721819;
    private const string CollectionText = "custom/009/CtsWksEmergencyAccessObj_00923";
    private static readonly Dictionary<(uint, ushort), HashSet<uint>> Groups = new();

    public static unsafe bool Ready
    {
        get
        {
            if (!Services.Framework.IsInFrameworkUpdateThread || !Services.ClientState.IsLoggedIn || !Services.PlayerState.IsLoaded ||
                Services.Objects.LocalPlayer is not { IsDead: false } || Services.Condition[ConditionFlag.BetweenAreas] ||
                Services.Condition[ConditionFlag.BetweenAreas51]) return false;
            var manager = WKSManager.Instance();
            return manager != null && manager->IsLoaded;
        }
    }

    public static unsafe CriticalAlert? Read()
    {
        if (!Ready || Cosmic.CurrentPlanet is not { } planet) return null;
        var agent = AgentWKSAnnounce.Instance();
        if (agent == null || agent->Data == null) return null;
        var d = agent->Data;
        if (d->State != 2 || d->EmergencyInfoRowId != (int)planet + 1 || d->EndTime <= GameState.ServerTime()) return null;
        var key = ((uint)d->EmergencyInfoRowId, (ushort)d->EmergencyInfoSubRowId);
        if (!Groups.TryGetValue(key, out var units))
        {
            var info = Services.Data.GetSubrowExcelSheet<WKSEmergencyInfo>().GetSubrowOrDefault(key.Item1, key.Item2);
            if (info == null) return null;
            var table = Services.Data.GetSubrowExcelSheet<WKSEmergencyMission>();
            var groups = Services.Data.GetSubrowExcelSheet<WKSEmergencyMissionGroup>();
            if (!table.HasRow(info.Value.WKSEmergencyMissionRowId)) return null;
            units = [];
            foreach (var group in table.GetRow(info.Value.WKSEmergencyMissionRowId))
                if (groups.HasRow(group.WKSEmergencyMissionGroupRowId))
                    foreach (var e in groups.GetRow(group.WKSEmergencyMissionGroupRowId))
                        if (e.WKSMissionUnit.RowId != 0) units.Add(e.WKSMissionUnit.RowId);
            Groups.Add(key, units);
        }
        return new(d->EmergencyInfoRowId, d->EmergencyInfoSubRowId,
            new(d->State, d->EndTime, d->ClassJobTypeFlags, d->EmergencyProgress[0], d->EmergencyProgressRequired[0],
                d->EmergencyProgress[1], d->EmergencyProgressRequired[1]), units);
    }

    public static unsafe bool Offered(uint unitId, uint job)
    {
        if (!Ready || !Cosmic.BoardOpen || Cosmic.BoardTab != 2 || GameState.CurrentJob != job) return false;
        var a = AgentWKSMission.Instance();
        if (a == null || a->Data == null || a->Data->IsMissionLog || a->Data->MissionList.LongCount is < 1 or > 128) return false;
        foreach (var e in a->Data->MissionList)
            if (e.MissionUnitId == unitId && e.MissionGroup == 15 &&
                (e.Flags & (AgentWKSMission.MissionFlags.Locked | AgentWKSMission.MissionFlags.ConditionLocked)) == 0) return true;
        return false;
    }

    public static CriticalIdentity? Identity(CosmicMission mission)
    {
        if (!Ready || !Services.PlayerState.IsLoaded || Cosmic.ActiveMission != mission.Id || Cosmic.CurrentPlanet != mission.Planet ||
            GameState.CurrentJob != mission.ClassJob || Cosmic.MissionEndTimestamp is not { } ends) return null;
        return new(mission.Id, Services.ClientState.TerritoryType, mission.ClassJob, Services.PlayerState.ContentId, ends);
    }

    public static bool CanRelease(CosmicMission mission) => Ready && !Scene.Busy && !Cosmic.Busy &&
        Cosmic.ActiveMission == mission.Id && Cosmic.CurrentPlanet == mission.Planet && GameState.CurrentJob == mission.ClassJob &&
        !Cosmic.GatheringWindowOpen && !Interact.IsOpen("Talk") && !Interact.IsOpen("SelectYesno") && !Interact.IsOpen("SelectString") &&
        !Interact.IsOpen("Synthesis");

    public static unsafe void ShowMissions()
    {
        if (!Ready || Scene.Busy || Cosmic.Busy || Cosmic.ActiveMission != 0 || Interact.IsOpen("SelectYesno") ||
            Interact.IsOpen("SelectString") || Interact.IsOpen("Talk")) return;
        var window = Interact.Ready("WKSMission");
        if (window == null) { Cosmic.OpenBoard(); return; }
        if (Cosmic.BoardTab == 2) return;
        var board = new AddonMaster.WKSMission((nint)window);
        if (Interact.ButtonReady(board.CriticalMissionsButton)) board.CriticalMissions();
    }

    public static MissionMarker? Destination(CosmicMission m) =>
        m.Is(MissionKind.Critical) && m.Objectives is [{ }, { Text: 144, Type: 10, Marker: { } marker }] ? marker : null;

    public static IGameObject? CollectionPoint(MissionMarker site)
    {
        if (!Ready) return null;
        return Services.Objects.Where(o => o.ObjectKind == ObjectKind.EventObj && o.IsTargetable && o.BaseId is 2014616 or 2014618 &&
                Vector2.Distance(new(o.Position.X, o.Position.Z), new(site.X, site.Z)) <= 40 &&
                Services.Data.GetExcelSheet<EObj>().GetRowOrDefault(o.BaseId)?.Data.RowId == CollectionScript)
            .OrderBy(o => Vector2.DistanceSquared(new(o.Position.X, o.Position.Z), new(site.X, site.Z))).FirstOrDefault();
    }

    // Both EObjs have exactly this script. Only its text in our own object's exchange is advanced.
    public static unsafe int Dialogue(ulong ownedObject)
    {
        if (Services.Targets.Target?.GameObjectId != ownedObject) return -1;
        var talk = Interact.Ready("Talk");
        if (talk == null || talk->UldManager.NodeList == null || talk->UldManager.NodeListCount is 0 or > 128) return -1;
        var text = Services.Data.GetExcelSheet<RawRow>(name: CollectionText);
        for (var n = 0; n < talk->UldManager.NodeListCount; n++)
        {
            var node = talk->UldManager.NodeList[n];
            if (node == null || node->Type != NodeType.Text || !node->IsVisible()) continue;
            var line = ((AtkTextNode*)node)->NodeText.ToString();
            for (uint id = 0; id <= 3; id++)
                if (text.GetRowOrDefault(id) is { } row && MenuText.Same(line, row.ReadStringColumn(1).ExtractText())) return (int)id;
        }
        return -1;
    }

    public static unsafe bool ReportReady(uint unit)
    {
        if (!Ready || Scene.Busy || Cosmic.Busy || Cosmic.ActiveMission != unit) return false;
        var info = Interact.Ready("WKSMissionInfomation");
        if (info == null) { Cosmic.OpenBoard(); return false; }
        var panel = new AddonMaster.WKSMissionInfomation((nint)info);
        if (!Interact.ButtonReady(panel.ReportResultsButton)) return false;
        panel.Report();
        return true;
    }
}
