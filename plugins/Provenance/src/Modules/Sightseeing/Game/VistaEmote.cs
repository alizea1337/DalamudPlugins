using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace Provenance.Modules.Sightseeing.Game;

/// <summary>The vista's emote by its Emote row id: the same in every client language, nothing typed in the chat.</summary>
internal static unsafe class VistaEmote
{
    /// <summary>The game would take the emote now (it refuses one for a moment after landing or walking, and every locked one).</summary>
    public static bool Usable(ushort emote)
    {
        var agent = AgentEmote.Instance();
        return emote != 0 && agent != null && agent->CanUseEmote(emote);
    }

    /// <summary>Uses the emote, as the core's seat code does; true when the game took it.</summary>
    public static bool Use(ushort emote)
    {
        var manager = EmoteManager.Instance();
        return emote != 0 && manager != null && manager->ExecuteEmote(emote, null);
    }
}
