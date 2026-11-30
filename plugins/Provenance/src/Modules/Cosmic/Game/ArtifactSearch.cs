using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Memory;
using ECommons.Automation.UIInput;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using Provenance.Core.Game;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Text;
using Provenance.Modules.Cosmic.Logic;

namespace Provenance.Modules.Cosmic.Game;

internal static unsafe class ArtifactSearch
{
    internal const string Trader = "custom/009/CtsWksTreasure_00966", Appraisal = "shop/LotteryExchangeShopWksTreasure";
    internal const uint Artifact = 2015138;
    private const uint ArtifactIcon = 63989;

    internal static string Text(string sheet, uint row) =>
        Services.Data.GetExcelSheet<RawRow>(name: sheet).GetRowOrDefault(row)?.ReadStringColumn(1).ExtractText() ?? "";

    internal static bool Choose(string label, Func<bool>? beforeClick = null)
    {
        if (Scene.Busy || string.IsNullOrEmpty(label) || Interact.Menu() is not { } menu) return false;
        var choices = menu.Where(e => MenuText.Same(e.Text, label)).ToList();
        if (choices.Count != 1 || beforeClick?.Invoke() == false) return false;
        choices[0].Select(); return true;
    }

    internal static bool Dialogue => Interact.IsOpen("Talk") || Interact.IsOpen("SelectString") || Interact.IsOpen("SelectIconString") ||
        Interact.IsOpen("SelectYesno") || Interact.IsOpen("InputNumeric");
    internal static bool AppraisalOpen => Interact.IsOpen("ItemInspectionList") || Interact.IsOpen("ItemInspectionResult");
    internal static bool CanConfirm()
    {
        var dialog = (AddonSelectYesno*)Interact.Ready("SelectYesno");
        return dialog != null && !Scene.Busy && Interact.ButtonReady(dialog->YesButton);
    }
    internal static IGameObject? AtMark(Vector3 mark)
        => Services.Objects.Where(o => o.ObjectKind == ObjectKind.EventObj && o.BaseId == Artifact && o.IsTargetable)
            .Select(o => (Actor: o, Range: Vector2.Distance(new(o.Position.X, o.Position.Z), new(mark.X, mark.Z))))
            .Where(x => x.Range < 20f).OrderBy(x => x.Range).Select(x => x.Actor).FirstOrDefault();
    internal static IGameObject? Npc(uint id) => Interact.Nearest(ObjectKind.EventNpc, o => o == id);

    internal static Vector3? Mark(Planet planet)
    {
        var map = AgentMap.Instance();
        if (map == null || Services.ClientState.TerritoryType != planet.Territory() || map->EventMarkers.LongCount is < 0 or > 512) return null;
        Vector3? mark = null;
        foreach (var m in map->EventMarkers)
        {
            if (m.IconId != ArtifactIcon || m.TerritoryTypeId != planet.Territory() &&
                !(m.TerritoryTypeId == 0 && map->CurrentTerritoryId == planet.Territory() && m.MapId != 0 && m.MapId == map->CurrentMapId)) continue;
            var at = (Vector3)m.Position;
            if (!float.IsFinite(at.X) || !float.IsFinite(at.Y) || !float.IsFinite(at.Z)) continue;
            if (mark.HasValue && Vector3.Distance(mark.Value, at) > 1f) return null;
            mark = at;
        }
        return mark;
    }

    internal static uint[] Records(Planet p)
    {
        if (p is not (Planet.Oizys or Planet.Auxesia)) return [];
        var shop = Services.Data.GetExcelSheet<LotteryExchangeShop>().GetRowOrDefault(3407885);
        if (shop == null || shop.Value.Script.ExtractText() != "LotteryExchangeShopWksTreasure") return [];
        uint first = p == Planet.Oizys ? 50411u : 52093u;
        return shop.Value.LotteryExchangeParams.Where(r => r.AmountAccepted == 1 && r.ItemAccepted.RowId >= first &&
            r.ItemAccepted.RowId < first + 3).Select(r => r.ItemAccepted.RowId).Distinct().ToArray();
    }

    internal static bool SelectRecord(uint record, int owned, string name, out ushort window)
    {
        window = 0;
        var a = Interact.Ready("ItemInspectionList");
        if (a == null || a->Id == 0 || a->AtkValues == null || Scene.Busy || Dialogue || Interact.IsOpen("ItemInspectionResult")) return false;
        var list = a->GetComponentListById(7);
        if (list == null || list->ListLength is < 1 or > 100) return false;
        // The list's six values per row are item, icon, name, required quantity, owned quantity and flags.
        for (var i = 0; i < list->ListLength; i++)
        {
            var n = 6 + 6 * i;
            if (n + 5 >= a->AtkValuesCount) return false;
            if (Number(a->AtkValues[n]) != record || Number(a->AtkValues[n + 3]) != 1 || Number(a->AtkValues[n + 4]) != owned) continue;
            var text = a->AtkValues[n + 2];
            if (text.Type is not (AtkValueType.String or AtkValueType.ManagedString or AtkValueType.ConstString) || text.String.Value == null ||
                !MenuText.Same(MemoryHelper.ReadSeStringNullTerminated((nint)text.String.Value).TextValue, name)) return false;
            window = a->Id;
            list->DispatchItemEvent(i, AtkEventType.ListItemClick);
            return true;
        }
        return false;
    }

    private static uint? Number(AtkValue v) => v.Type switch
    {
        AtkValueType.UInt => v.UInt, AtkValueType.Int when v.Int >= 0 => (uint)v.Int, _ => null
    };

    internal static bool One(ushort parent)
    {
        var numeric = (AddonInputNumeric*)Interact.Ready("InputNumeric");
        if (numeric == null || numeric->NumericInput == null || !Interact.ButtonReady(numeric->OkButton) ||
            !Related((AtkUnitBase*)numeric, parent) || numeric->AtkValues == null || numeric->AtkValuesCount < 5 ||
            Number(numeric->AtkValues[3]) is not > 0) return false;
        numeric->NumericInput->SetValue(1);
        if (numeric->NumericInput->Value != 1) return false;
        numeric->OkButton->ClickAddonButton((AtkUnitBase*)numeric);
        return true;
    }

    private static bool Related(AtkUnitBase* child, ushort parent)
    {
        var list = Interact.Ready("ItemInspectionList");
        return list != null && list->Id == parent && (child->ParentId == parent || child->BlockedParentId == parent ||
            list->NumBlockingAddons > 0 && child->HostId == parent);
    }

    internal static bool Confirm(ushort parent, string name, IReadOnlyList<QuestionShape> allowed)
    {
        var dialog = Interact.Ready("SelectYesno");
        if (dialog == null || !CanConfirm() || !Related(dialog, parent) || Questions.Prompt() is not { } prompt || name.Length == 0 ||
            !prompt.Contains(name, StringComparison.CurrentCultureIgnoreCase)) return false;
        return Questions.Answer(allowed) == QuestionAnswer.Answered;
    }

    internal static bool CloseResult()
    {
        var a = (AddonItemInspectionResult*)Interact.Ready("ItemInspectionResult");
        if (a == null) return false;
        var result = new AddonMaster.ItemInspectionResult((nint)a);
        if (!Interact.ButtonReady(result.CloseButton)) return false;
        result.Close(); return true;
    }
}
