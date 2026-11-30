using Dalamud.Game.ClientState.Conditions;
using Provenance.Core.Game;
using Provenance.Modules.Cosmic.Logic;

namespace Provenance.Modules.Cosmic.Game;

internal static class StellarPlayer
{
    public static StellarSession For(CosmicMission mission) => Read() with
    {
        Territory = mission.Planet.Territory(), Mission = mission.Id, Job = mission.ClassJob,
    };

    public static StellarSession Read()
    {
        if (!Services.Framework.IsInFrameworkUpdateThread || !Services.ClientState.IsLoggedIn || !Services.PlayerState.IsLoaded ||
            Services.Objects.LocalPlayer is not { IsDead: false } || Services.Condition[ConditionFlag.LoggingOut] ||
            Services.Condition[ConditionFlag.BetweenAreas] || Services.Condition[ConditionFlag.BetweenAreas51]) return default;
        return new(Services.PlayerState.ContentId, Services.ClientState.TerritoryType, Cosmic.ActiveMission, GameState.CurrentJob);
    }
}
