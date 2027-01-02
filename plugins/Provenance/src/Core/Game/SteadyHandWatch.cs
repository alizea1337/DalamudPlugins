using System;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.Game.WKS;
using Provenance.Core.Logic.Crafting;

namespace Provenance.Core.Game;

/// <summary>
/// The active Cosmic mission's Stellar Steady Hand charges, one balance for the whole plugin (<see cref="SteadyHandBalance"/>):
/// it watches the character, the mission and the duty action slot every frame, whatever page is open or activity runs,
/// so the Crafter page and the Cosmic loop see each other's uses. Framework thread.
/// </summary>
internal sealed unsafe class SteadyHandWatch : IFrameObserver
{
    public SteadyHandBalance Balance { get; } = new();

    /// <summary>
    /// The Cosmic Exploration mission under way (WKSMissionUnit row; 0: none), or null while the planet's state can't be
    /// read (not loaded yet, or left over from another zone), so a moment's unreadable state isn't taken for the mission ending.
    /// </summary>
    public static uint? Mission
        => WKSManager.Instance() is var manager && manager != null && manager->IsLoaded && manager->TerritoryId == Services.ClientState.TerritoryType
            ? manager->State.CurrentMission.MissionUnitRowId
            : WKSManager.Instance() == null ? 0u : null;

    /// <summary>The active mission's server deadline, shared by the duty and standalone Crafter.</summary>
    internal static long? MissionEndTimestamp
    {
        get
        {
            if (!Services.Framework.IsInFrameworkUpdateThread || Mission is not > 0) return null;
            var ui = UIState.Instance();
            if (ui == null) return null;
            var director = ui->MassivePcContentTodo.Director;
            if (director == null) return null;
            var sets = director->MassivePcContentTodos;
            if (sets.Length < 2) return null;
            var todos = sets[1];
            var count = todos.LongCount;
            if (count < 2 || count > 16) return null;
            ref var timer = ref todos[1];
            return timer.Enabled && timer.EndTimestamp > 0 ? timer.EndTimestamp : null;
        }
    }

    public void Observe()
    {
        var who = Services.ClientState.IsLoggedIn && Services.PlayerState.IsLoaded ? Services.PlayerState.ContentId : 0;
        var mission = Services.ClientState.IsLoggedIn ? Mission : null;
        var live = mission is > 0 ? DutyActions.Charges(CosmicCraftActions.SteadyHandId) : -1;
        Balance.Observe(who, mission, live, DateTime.UtcNow);
    }
}
