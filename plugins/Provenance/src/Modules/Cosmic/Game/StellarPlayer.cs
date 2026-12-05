using Dalamud.Game.ClientState.Conditions;
using Provenance.Core.Game;
using Provenance.Modules.Cosmic.Logic;

namespace Provenance.Modules.Cosmic.Game;

internal static class StellarPlayer
{
    public static bool LoggedOut => !Services.ClientState.IsLoggedIn || Services.Condition[ConditionFlag.LoggingOut];

    public static bool PlayerLoaded => Services.Framework.IsInFrameworkUpdateThread && Services.PlayerState.IsLoaded &&
        Services.PlayerState.ContentId != 0 && Services.Objects.LocalPlayer != null &&
        !Services.Condition[ConditionFlag.BetweenAreas] && !Services.Condition[ConditionFlag.BetweenAreas51];

    // A changed identity is readable even when the new territory has no Cosmic manager.
    public static bool Unavailable(ulong character, uint territory, bool waitForRevival)
    {
        if (LoggedOut) return false;
        if (!PlayerLoaded) return true;
        if (Services.PlayerState.ContentId != character || Services.ClientState.TerritoryType != territory) return false;
        return !Cosmic.MissionReadable || waitForRevival && Services.Objects.LocalPlayer!.IsDead;
    }

    public static StellarObservation Observe(StellarSession session, CosmicReadWait wait, out StellarSession live)
    {
        var readable = !Unavailable(session.Character, session.Territory, waitForRevival: true);
        live = readable ? Read() : default;
        return session.Observe(live, readable, wait, System.DateTime.UtcNow);
    }

    public static StellarSession Read()
    {
        if (LoggedOut || !PlayerLoaded || Services.Objects.LocalPlayer!.IsDead || !Cosmic.MissionReadable) return default;
        return new(Services.PlayerState.ContentId, Services.ClientState.TerritoryType, Cosmic.ActiveMission, GameState.CurrentJob);
    }
}
