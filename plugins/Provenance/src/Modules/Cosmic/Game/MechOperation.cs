using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.Text.Evaluator;
using ECommons;
using ECommons.Automation.UIInput;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.WKS;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using Provenance.Core.Game;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Modules.Cosmic.Data;
using Provenance.Modules.Cosmic.Logic;
using Player = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Cosmic.Game;

internal sealed record MechSite(uint Id, string Name, Vector3 Entrance, uint Mount, uint[] MountActions, uint[] SupportActions,
    MechObjectives Objectives);
internal sealed record MechMark(uint Key, MechObject Object, Vector3 At);

internal static unsafe class MechOperation
{
    internal const string Counter = "custom/009/CtsWksMechaEntryTicketCounter_00932";

    private static WKSMechaEventModule* Module()
    {
        var m = WKSManager.Instance();
        if (m == null || !m->IsLoaded || m->TerritoryId != Services.ClientState.TerritoryType) return null;
        return m->MechaEventModule;
    }

    private static WKSMechaEvent* Current(WKSMechaEventModule* m)
    {
        if (m == null || !m->Flags.HasFlag(WKSEventModuleFlag.HasCurrentEvent) || m->CurrentEvent == null) return null;
        return m->CurrentEvent;
    }

    internal static MechEvent Read()
    {
        var m = Module(); var e = Current(m);
        if (e == null || e->WKSMechaEventDataRowId == 0) return default;
        long ends = e->EventEndTimestamp;
        if (ends == 0 && e->EventStartTimestamp > 0 &&
            Services.Data.GetExcelSheet<WKSMechaEventData>().GetRowOrDefault(e->WKSMechaEventDataRowId) is { Unknown51: > 0 and <= 1200 } eventRow)
            ends = (long)e->EventStartTimestamp + eventRow.Unknown51;
        return new(e->WKSMechaEventDataRowId, e->PilotRegistrationStartTimestamp, e->PilotRegistrationEndTimestamp,
            e->TeleportStartTimestamp == 0 ? e->EventStartTimestamp : e->TeleportStartTimestamp, ends, e->Flags.HasFlag(WKSMechaEventFlag.PilotRegistrationOpen),
            e->Flags.HasFlag(WKSMechaEventFlag.GroundSupportTeleportOpen), e->Flags.HasFlag(WKSMechaEventFlag.IsEventActive),
            m->Flags.HasFlag(WKSEventModuleFlag.IsJoined) || e->Flags.HasFlag(WKSMechaEventFlag.IsParticipating),
            m->Flags.HasFlag(WKSEventModuleFlag.PilotApplicationSubmitted), m->Flags.HasFlag(WKSEventModuleFlag.PilotApplicationAccepted));
    }

    internal static int Contribution()
    {
        var e = Current(Module());
        return e == null ? 0 : e->Contribution;
    }

    internal static string? PlayerOwns(bool enabled, bool pilot)
    {
        if (!Services.Framework.IsInFrameworkUpdateThread || !Services.ClientState.IsLoggedIn || Services.Objects.LocalPlayer == null)
            return null;
        var op = Read();
        return CosmicSideRules.PlayerOwns(op, GameState.ServerTime(), enabled, pilot)
            ? L("Your current mech operation or pilot application is waiting in the game.") : null;
    }

    internal static bool Piloting(MechSite site) => Services.Objects.LocalPlayer is { Address: not 0 } me &&
        ((Player*)me.Address)->Mount.MountId == site.Mount;

    internal static MechSite? Site(MechEvent op, Planet planet)
    {
        var data = Services.Data.GetExcelSheet<WKSMechaEventData>().GetRowOrDefault(op.Id);
        if (data is not { } d || d.Name.IsEmpty || Services.Data.GetExcelSheet<WKSTerritoryInfo>().GetRowOrDefault((uint)d.Unknown41) is not { } world ||
            world.TerritoryType.RowId != planet.Territory() || Services.Data.GetExcelSheet<Level>().GetRowOrDefault(d.Unknown21) is not { } entrance ||
            entrance.Territory.RowId != planet.Territory() || Services.Data.GetExcelSheet<Mount>().GetRowOrDefault(d.Unknown15) is not { } mount) return null;
        // The duty actions' own ActionTransient descriptions identify the corresponding ground-support objective.
        uint[] actions = op.Id switch
        {
            1 => [42150], 5 => [42258], 6 => [44925], 7 => [44926], 8 => [42065], 9 => [42066], 10 => [42252], 11 => [42256, 42257], _ => []
        };
        if (actions.Length == 0) return null;
        var objects = new List<MechObject>();
        var groups = Services.Data.GetSubrowExcelSheet<WKSMechaEventObjectGroup>();
        var rows = Services.Data.GetExcelSheet<WKSMechaEventObject>();
        foreach (var group in new[] { d.Unknown22, d.Unknown23, d.Unknown24, d.Unknown25 }.Where(i => i != 0 && groups.HasRow(i)))
            foreach (var member in groups.GetRow(group))
                if (member.Unknown0 > 0 && rows.GetRowOrDefault(member.Unknown0) is { Unknown1: > 0 } obj)
                    objects.Add(new(obj.Unknown0, (uint)obj.Unknown1, obj.Unknown3));
        var pilot = mount.MountAction.Value.Action.Where(a => a.RowId != 0).Select(a => a.RowId).ToArray();
        return new(op.Id, d.Name.ExtractText(), new(entrance.X, entrance.Y, entrance.Z), mount.RowId, pilot, actions, new(objects));
    }

    internal static CosmicNpc? CounterNpc(Planet planet)
    {
        // The current counter is named by WKSTerritoryInfo; on Sinus Ardorum its NPC changes as the hub develops.
        var row = Services.Data.GetExcelSheet<WKSTerritoryInfo>().FirstOrDefault(r => r.TerritoryType.RowId == planet.Territory());
        if (row.RowId == 0 || row.MechaEventNpc.RowId == 0) return null;
        var actor = row.MechaEventNpc.RowId;
        if (planet == Planet.SinusArdorum)
        {
            var known = new uint[] { actor, 1052597, 1052603, 1052604 };
            var live = Interact.Nearest(ObjectKind.EventNpc, id => known.Contains(id));
            if (live != null) return new(live.BaseId, planet.Territory(), live.Position);
        }
        Vector3 position = planet switch
        {
            Planet.SinusArdorum => new(42.19386f, 1, -42.49365f),
            Planet.Phaenna => new(318.3573f, 52.6123f, -414.1051f),
            Planet.Oizys => new(-198.3048f, 0.49999f, 116.975f),
            _ => new(284.183f, 205.6423f, 398.6631f)
        };
        return new(actor, planet.Territory(), position);
    }

    internal static bool HasFormula => Services.Objects.LocalPlayer?.StatusList.Any(s => s.StatusId == 5412) == true;

    internal static List<MechMark> Marks(MechSite site, bool pilot, MechStation station)
    {
        var result = new List<MechMark>();
        var e = Current(Module());
        if (e == null || e->WKSMechaEventDataRowId != site.Id || !Read().Joined || e->MapMarkerPtrs.LongCount is < 0 or > 40) return result;
        foreach (var pointer in e->MapMarkerPtrs)
        {
            var marker = pointer.Value;
            if (marker == null || marker->WKSMechaEventDataRowId != site.Id) continue;
            foreach (var item in site.Objectives.Placed[marker->LayoutId]) Add(marker->LayoutId, item, marker->MapMarkerData.Position);
        }
        // Some client-only objectives have no individual marker. The event's layout/object pair identifies them in view.
        foreach (var obj in Services.Objects)
        {
            if (obj.ObjectKind != ObjectKind.EventObj || obj.Address == 0) continue;
            var live = (GameObject*)obj.Address;
            foreach (var item in site.Objectives.Placed[live->LayoutId])
                if (obj.BaseId == item.Base) Add(live->LayoutId, item, obj.Position);
            // Four directives create per-player resources only after joining. Their sheet rows deliberately have no layout ID.
            foreach (var item in site.Objectives.Spawned[obj.BaseId])
                Add(MechObjectives.LiveKey(live->ObjectIndex), item, obj.Position);
        }
        return result;

        void Add(uint key, MechObject item, Vector3 at)
        {
            if (!float.IsFinite(at.X) || !float.IsFinite(at.Y) || !float.IsFinite(at.Z) || at == Vector3.Zero) return;
            if ((station != MechStation.None ? item.Station == station : item.Kind == (pilot ? 3 : 4)) && result.All(r => r.Key != key))
                result.Add(new(key, item, at));
        }
    }

    internal static bool OpenPanel()
    {
        var hud = Interact.Ready("WKSHud");
        if (hud == null || Scene.Busy || ArtifactSearch.Dialogue) return false;
        var master = new AddonMaster.WKSHud((nint)hud);
        if (!Interact.ButtonReady(master.MechOpsButton)) return false;
        master.Mech(); return true;
    }

    internal static bool ClickNamed(string addon, uint label, System.Action? beforeClick, params uint[] buttons)
    {
        var a = Interact.Ready(addon);
        var name = Services.Data.GetExcelSheet<Addon>().GetRowOrDefault(label)?.Text.ExtractText();
        if (a == null || Scene.Busy || string.IsNullOrEmpty(name)) return false;
        foreach (var id in buttons)
        {
            var b = a->GetComponentButtonById(id);
            if (!Interact.ButtonReady(b) || b->ButtonTextNode == null || !MenuText.Same(name, b->ButtonTextNode->NodeText.ToString())) continue;
            beforeClick?.Invoke();
            b->ClickAddonButton(a); return true;
        }
        return false;
    }

    internal static string EntryName => Interact.IsOpen("WKSMechaOperationEntryUI") ? "WKSMechaOperationEntryUI" : "WKSMechaEntry";
    internal static bool ApplicationUnavailable()
    {
        var a = Interact.Ready(EntryName);
        var label = Services.Data.GetExcelSheet<Addon>().GetRowOrDefault(16829)?.Text.ExtractText();
        if (a == null || string.IsNullOrEmpty(label)) return false;
        foreach (var id in new uint[] { 33, 34 })
        {
            var b = a->GetComponentButtonById(id);
            if (b != null && !b->IsEnabled && b->AtkResNode != null && b->AtkResNode->IsVisible() && b->ButtonTextNode != null &&
                MenuText.Same(label, b->ButtonTextNode->NodeText.ToString())) return true;
        }
        return false;
    }

    internal static string PlanetLabel(Planet p)
    {
        var row = Services.Data.GetExcelSheet<WKSTerritoryInfo>().FirstOrDefault(w => w.TerritoryType.RowId == p.Territory());
        return row.RowId == 0 ? "" : Services.Data.GetExcelSheet<PlaceName>().GetRowOrDefault(row.Unknown7)?.Name.ExtractText() ?? "";
    }
    internal static bool Board() => ClickNamed("WKSMechaOperationEntryAccept", 16839, null, 13, 14, 15) ||
        ClickNamed("WKSMechaEntryAccept", 16839, null, 13, 14, 15);

    internal static bool Join(string directive, bool offered)
    {
        var instruction = Services.Data.GetExcelSheet<LogMessage>().GetRowOrDefault(10844)?.Text.ExtractText() ?? "";
        if (instruction.Length == 0 || Scene.Busy) return false;
        foreach (var name in new[] { "_ToDoContents", "_ToDoList" })
        {
            var window = Interact.Ready(name);
            if (window == null || window->RootNode == null) continue;
            bool named = false;
            AtkComponentButton* button = null;
            int matches = 0;
            Find(&window->UldManager, 0, ref named, ref matches, &button);
            if (matches == 1 && button != null && (offered || named))
            {
                button->ClickAddonButton(window);
                return true;
            }
        }
        return false;

        void Find(AtkUldManager* tree, int depth, ref bool named, ref int matches, AtkComponentButton** result)
        {
            if (tree == null || tree->NodeList == null || tree->NodeListCount > 1024 || depth > 3 || matches > 1) return;
            for (var i = 0; i < tree->NodeListCount; i++)
            {
                var node = tree->NodeList[i];
                if (node == null || !node->IsVisible()) continue;
                if (node->Type == NodeType.Text && MenuText.Same(directive, ((AtkTextNode*)node)->NodeText.ToString())) named = true;
                if ((int)node->Type < 1000) continue;
                var c = node->GetAsAtkComponentNode();
                if (c == null || c->Component == null) continue;
                var b = node->GetAsAtkComponentButton();
                if (b == null) b = (AtkComponentButton*)node->GetAsAtkComponentCheckBox();
                if (Interact.ButtonReady(b) && b->ButtonTextNode != null)
                {
                    var label = b->ButtonTextNode->NodeText.ToString().Trim();
                    if (MechObjectives.JoinButton(instruction, label) && *result != b) { matches++; *result = b; }
                }
                Find(&c->Component->UldManager, depth + 1, ref named, ref matches, result);
            }
        }
    }

    internal static int PriceQuote(Planet p, string? window = null)
    {
        var raw = Services.Data.GetExcelSheet<RawRow>(name: Counter).GetRowOrDefault(0);
        if (raw is not { } row) return 0;
        foreach (var addon in window != null ? new[] { window } : new[] { "SelectYesno", "SelectString", "Talk" })
        {
            var w = Interact.Ready(addon);
            if (w == null || w->AtkValues == null) continue;
            foreach (ref var v in w->AtkValuesSpan)
            {
                if (v.Type is not (AtkValueType.String or AtkValueType.ManagedString or AtkValueType.ConstString) || v.String.Value == null) continue;
                var displayed = Dalamud.Memory.MemoryHelper.ReadSeStringNullTerminated((nint)v.String.Value).TextValue;
                if (!int.TryParse(string.Concat(displayed.Where(char.IsAsciiDigit)), out var price) || price <= 0) continue;
                SeStringParameter[] args = [new(p.CreditItem()), new((uint)price)];
                var quote = GenericHelpers.GetText(Services.SeStrings.Evaluate(row.ReadStringColumn(1), args));
                if (quote.Length != 0 && MenuText.Same(quote, displayed)) return price;
            }
        }
        return 0;
    }

    internal static string YesLabel() => Services.Data.GetExcelSheet<Addon>().GetRowOrDefault(26)?.Text.ExtractText() ?? "";

    internal static bool Work(MechSite site, bool pilot, MechMark mark)
    {
        var e = Current(Module());
        var me = Services.Objects.LocalPlayer;
        var am = ActionManager.Instance();
        if (e == null || e->WKSMechaEventDataRowId != site.Id || !Read().Joined || me == null || am == null || Scene.Busy || ArtifactSearch.Dialogue ||
            Services.Condition[ConditionFlag.Casting] || mark.Object.Kind != (pilot ? 3 : 4) || Vector3.Distance(me.Position, mark.At) > 9f) return false;
        var at = mark.At;
        am->AutoFaceTargetPosition(&at);
        if (pilot)
        {
            if (((Player*)me.Address)->Mount.MountId != site.Mount) return false;
            foreach (var action in site.MountActions.Reverse())
            {
                if (am->GetActionStatus(ActionType.Action, action) != 0) continue;
                if (am->UseAction(ActionType.Action, action)) return true;
            }
        }
        else
            foreach (var action in site.SupportActions)
                if (DutyActions.Ready(action) && DutyActions.Use(action)) return true;
        return false;
    }
}
