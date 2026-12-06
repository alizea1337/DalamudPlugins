using System;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using Lumina.Excel.Sheets;
using Provenance.Core.Logic.Run;
using CharacterStruct = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;

namespace Provenance.Core.Game;

/// <summary>
/// Whether the character sits (/sit on a chair, /groundsit, lying in a bed), the game's own way to stand up, and the run's asks
/// to stand before it acts. The game shows a seat as the character mode "in position" with an EmoteMode row as its parameter,
/// and the condition "in that position" (EmoteMode's ConditionMode 11: Sit on Ground, Sit, Sleep); while it holds, the game
/// refuses teleports, mounts and casts. Looping emotes such as dances are a different mode (ConditionMode 3) that moving or
/// acting ends, so they aren't a seat.
/// </summary>
internal static unsafe class Seat
{
    /// <summary>EmoteMode's ConditionMode for a seat (the condition "in that position").</summary>
    private const byte SeatCondition = 11;

    /// <summary>A seat: its EmoteMode row, the emote that sat the character down and the one the game plays to stand up.</summary>
    public readonly record struct Pose(uint ModeRow, ushort SitEmote, ushort StandEmote)
    {
        /// <summary>The seat names an emote to stand up with (a seat read without its row names none).</summary>
        public bool CanStand => SitEmote != 0 || StandEmote != 0;

        public override string ToString() => $"emote mode {ModeRow}, sat with emote {SitEmote}, stands with emote {StandEmote}";
    }

    /// <summary>
    /// The seat the character is in, or null when it isn't seated (<see cref="StandUpGate.SeatCounts"/>: sitting with the rod
    /// out, on a node or at the crafting log doesn't count). Read on the framework thread.
    /// </summary>
    public static Pose? Current()
    {
        var me = Services.Objects.LocalPlayer;
        if (me == null || me.Address == 0) return null;
        var c = (CharacterStruct*)me.Address;
        var inPosition = c->Mode == CharacterModes.InPositionLoop;
        var cond = Services.Condition;
        if (!StandUpGate.SeatCounts(inPosition, cond[ConditionFlag.InThatPosition], cond[ConditionFlag.Fishing], cond[ConditionFlag.Gathering],
                cond[ConditionFlag.Crafting])) return null;
        var row = inPosition ? c->ModeParam : 0u;
        var mode = row == 0 ? null : Services.Data.GetExcelSheet<EmoteMode>().GetRowOrDefault(row);
        return new Pose(row, (ushort)(mode?.StartEmote.RowId ?? 0), (ushort)(mode?.EndEmote.RowId ?? 0));
    }

    private static DateTime askedAt;
    private static string asked = "";
    private static DateTime ownPoseUntil;

    /// <summary>
    /// Before the run does something the game refuses while seated (teleport, ride, talk, open a node, cast, craft): true when
    /// the character sits, so the caller holds off and tries again; the ask makes the character stand up first (the activities
    /// wait meanwhile). Not while the seat is the run's own (<see cref="KeepOwnPose"/>).
    /// </summary>
    public static bool StandFirst(string what)
    {
        if (Current() == null) return false;
        if (DateTime.UtcNow >= ownPoseUntil)
        {
            askedAt = DateTime.UtcNow;
            asked = what;
        }
        return true;
    }

    /// <summary>
    /// The ask made since the last call, if any (what it was for). Read once a frame by the stand-up: an ask from outside a working
    /// activity goes stale and is dropped.
    /// </summary>
    public static string? TakeAsk()
    {
        if (askedAt == default) return null;
        var what = DateTime.UtcNow - askedAt < TimeSpan.FromSeconds(2) ? asked : null;
        askedAt = default;
        return what;
    }

    /// <summary>
    /// The run itself has the character sit (a quest step's /sit or /groundsit): the seat isn't undone for this long, while that
    /// step waits for the game to count it.
    /// </summary>
    public static void KeepOwnPose(TimeSpan hold) => ownPoseUntil = DateTime.UtcNow + hold;

    /// <summary>The run's own seat is being kept now.</summary>
    public static bool OwnPose => DateTime.UtcNow < ownPoseUntil;

    /// <summary>The emote sits the character down (its EmoteMode is a seat).</summary>
    public static bool IsSeatEmote(uint emoteId)
        => Services.Data.GetExcelSheet<Emote>().GetRowOrDefault(emoteId)?.EmoteMode.ValueNullable is { ConditionMode: SeatCondition };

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
