using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Workers.Combat;
using Provenance.Modules.Diadem.Logic;

namespace Provenance.Modules.Diadem.Game;

internal static unsafe class DiademAuger
{
    private const uint Auger = 19700;
    private const float Range = 25f;

    /// <summary>A completed bar represents a charge. Read the underlying value, which is independent of the fill animation.</summary>
    private static bool Charged()
    {
        var hud = (AddonHWDAetherGauge*)Interact.Ready("HWDAetherGauge");
        if (hud == null) return false;
        foreach (var gauge in hud->Gauges)
        {
            var bar = gauge.Value;
            if (bar != null && bar->MaxValue > bar->MinValue && bar->Values[0].ValueInt == bar->MaxValue) return true;
        }
        return false;
    }

    /// <summary>One attempt between nodes. Casting by object ID leaves the player's selected target alone.</summary>
    public static bool TryUse(DiademTarget goal, int reserve)
    {
        if (!DiademAccess.Inside || Scene.Busy || Navigator.Busy || GameState.CurrentJob != goal.Job || goal.Job is not (16 or 17)
            || Services.Objects.LocalPlayer is not { IsCasting: false, IsDead: false } me || me.Address == 0) return false;
        var cond = Services.Condition;
        if (cond[ConditionFlag.Mounted] || cond[ConditionFlag.InFlight] || cond[ConditionFlag.InCombat] || cond[ConditionFlag.Occupied]
            || cond[ConditionFlag.Gathering] || cond[ConditionFlag.ExecutingGatheringAction] || cond[ConditionFlag.Fishing]
            || Interact.IsOpen("Gathering") || Interact.IsOpen("GatheringMasterpiece") || !Charged()) return false;
        var manager = ActionManager.Instance();
        if (manager == null || DutyActions.Slot(Auger) < 0 || manager->IsRecastTimerActive(ActionType.Action, Auger)) return false;
        var level = GameState.JobLevel(goal.Job);
        var free = Stock.FreeSlots();
        // A FATE's monster is never picked.
        foreach (var target in Services.Objects.OfType<IBattleNpc>()
                     .Where(n => n.Address != 0 && ((FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)n.Address)->FateId == 0
                         && n.IsTargetable && !n.IsDead && n.CurrentHp > 0 && n.BattleNpcKind == BattleNpcSubKind.Combatant
                         && !n.StatusFlags.HasFlag(StatusFlags.InCombat) && Vector3.DistanceSquared(me.Position, n.Position) <= Range * Range)
                     .OrderBy(n => Vector3.DistanceSquared(me.Position, n.Position)))
        {
            var drops = DiademAugerDrops.For(target.NameId, goal.Job, level);
            if (!drops.Contains(goal.ItemId) || !DiademAugerDrops.Fits(drops, GameState.BagCount, free, reserve)) continue;
            if (BasicCombo.Placement(Auger, me, target) != 0 || manager->GetActionStatus(ActionType.Action, Auger, target.GameObjectId) != 0) continue;
            return manager->UseAction(ActionType.Action, Auger, target.GameObjectId);
        }
        return false;
    }
}
