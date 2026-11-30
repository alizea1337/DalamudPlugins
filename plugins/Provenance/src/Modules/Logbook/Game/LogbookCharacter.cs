using Dalamud.Game.ClientState.Conditions;

namespace Provenance.Modules.Logbook.Game;

internal static class LogbookCharacter
{
    /// <summary>Log records belong to the loaded character and are read on the framework thread between zone changes.</summary>
    public static bool Ready => Services.Framework.IsInFrameworkUpdateThread && Services.ClientState.IsLoggedIn
        && Services.PlayerState.IsLoaded && Services.PlayerState.ContentId != 0 && Services.Objects.LocalPlayer != null
        && !Services.Condition[ConditionFlag.BetweenAreas] && !Services.Condition[ConditionFlag.BetweenAreas51]
        && !Services.Condition[ConditionFlag.LoggingOut];
}
