using FFXIVClientStructs.FFXIV.Client.Game;

namespace Provenance.Integrations;

/// <summary>
/// The duty action slots a stellar mission fills with its own action (Collector's Stellar Standard, Greater Reach): which
/// slot holds an action, its charges, and using it through the slot's general action ("Duty Action I" is general
/// action 26, "Duty Action II" 27). Slots and charges come from the game's DutyActionManager (FFXIVClientStructs).
/// </summary>
internal static unsafe class DutyActions
{
    private const uint FirstSlotAction = 26;
    /// <summary>Slots that have a general action (and charges) of their own.</summary>
    private const int Slots = 2;

    /// <summary>The slot holding <paramref name="actionId"/>, or -1.</summary>
    public static int Slot(uint actionId)
    {
        var dm = DutyActionManager.GetInstanceIfReady();
        if (dm == null || !dm->ActionsPresent) return -1;
        for (var i = 0; i < Slots && i < dm->NumValidSlots; i++)
            if (dm->ActionId[i] == actionId) return i;
        return -1;
    }

    /// <summary>Charges the action has left (-1 when it isn't in a slot).</summary>
    public static int Charges(uint actionId)
    {
        var slot = Slot(actionId);
        var dm = DutyActionManager.GetInstanceIfReady();
        return slot < 0 || dm == null ? -1 : dm->CurCharges[slot];
    }

    /// <summary>The game would take the action now (its slot's general action is ready).</summary>
    public static bool Ready(uint actionId)
    {
        var slot = Slot(actionId);
        var am = ActionManager.Instance();
        return slot >= 0 && am != null && am->GetActionStatus(ActionType.GeneralAction, FirstSlotAction + (uint)slot) == 0;
    }

    /// <summary>Uses the action through its slot. True when it went off.</summary>
    public static bool Use(uint actionId)
    {
        var slot = Slot(actionId);
        var am = ActionManager.Instance();
        return slot >= 0 && am != null && am->GetActionStatus(ActionType.GeneralAction, FirstSlotAction + (uint)slot) == 0
               && am->UseAction(ActionType.GeneralAction, FirstSlotAction + (uint)slot);
    }

    /// <summary>"slot 0: 41307 x2 (status 0); slot 1: …" for the debug log.</summary>
    public static string Describe()
    {
        var dm = DutyActionManager.GetInstanceIfReady();
        var am = ActionManager.Instance();
        if (dm == null) return "no duty actions";
        var parts = new System.Collections.Generic.List<string>();
        for (var i = 0; i < Slots && i < dm->NumValidSlots; i++)
            parts.Add($"slot {i}: {dm->ActionId[i]} x{dm->CurCharges[i]}/{dm->MaxCharges[i]} (status {(am == null ? -1 : (int)am->GetActionStatus(ActionType.GeneralAction, FirstSlotAction + (uint)i))})");
        return parts.Count == 0 ? $"no duty actions (present {dm->ActionsPresent})" : string.Join("; ", parts);
    }
}
