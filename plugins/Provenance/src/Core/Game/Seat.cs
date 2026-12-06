using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using Lumina.Excel.Sheets;
using CharacterStruct = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;

namespace Provenance.Core.Game;

/// <summary>
/// Whether the character sits (/sit on a chair, /groundsit, lying in a bed), and the game's own way to stand up. The game
/// shows a seat as the character mode "in position" with an EmoteMode row as its parameter, and the condition "in that
/// position" (EmoteMode's ConditionMode 11: Sit on Ground, Sit, Sleep); while it holds, the game refuses teleports, mounts and
/// casts. Looping emotes such as dances are a different mode (ConditionMode 3) that moving or acting ends, so they aren't a seat.
/// </summary>
internal static unsafe class Seat
{
    /// <summary>A seat: its EmoteMode row, the emote that sat the character down and the one the game plays to stand up.</summary>
    public readonly record struct Pose(uint ModeRow, ushort SitEmote, ushort StandEmote)
    {
        public override string ToString() => $"emote mode {ModeRow}, sat with emote {SitEmote}, stands with emote {StandEmote}";
    }

    /// <summary>The seat the character is in, or null when it isn't seated. Read on the framework thread.</summary>
    public static Pose? Current()
    {
        var me = Services.Objects.LocalPlayer;
        if (me == null || me.Address == 0) return null;
        var c = (CharacterStruct*)me.Address;
        var inPosition = c->Mode == CharacterModes.InPositionLoop;
        if (!inPosition && !Services.Condition[ConditionFlag.InThatPosition]) return null;
        var row = inPosition ? c->ModeParam : 0u;
        var mode = Services.Data.GetExcelSheet<EmoteMode>().GetRowOrDefault(row);
        return new Pose(row, (ushort)(mode?.StartEmote.RowId ?? 0), (ushort)(mode?.EndEmote.RowId ?? 0));
    }

    /// <summary>
    /// Asks the game to stand the character up, as the player would: the first try uses the emote that sat it down again (the
    /// game's own toggle, as typing /groundsit or /sit a second time does), the retry the seat's stand-up emote itself. The sit
    /// emotes write nothing in the chat. Returns the emote used (0 when the seat names none) and whether the game took it.
    /// </summary>
    public static (ushort Emote, bool Taken) StandUp(Pose pose, int attempt)
    {
        var emote = attempt <= 1 ? (pose.SitEmote != 0 ? pose.SitEmote : pose.StandEmote) : (pose.StandEmote != 0 ? pose.StandEmote : pose.SitEmote);
        var manager = EmoteManager.Instance();
        if (emote == 0 || manager == null) return (emote, false);
        return (emote, manager->ExecuteEmote(emote, null));
    }
}
