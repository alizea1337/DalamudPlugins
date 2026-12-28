using System;
using System.Threading;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.Text;
using Lumina.Excel.Sheets;
using Provenance.Core.Logic.Diagnostics;

namespace Provenance.Core.Game;

/// <summary>
/// Writes to the debug log how the game answers what Provenance does, to settle how long its waits have to be: its refusal of a click, a
/// mount or a teleport request (the message's row, never its text), how soon it would take Mount after a loading screen or a node, and how
/// long a node takes to open. It only watches: nothing waits for it. Framework thread, every frame, whatever activity runs.
/// </summary>
internal sealed unsafe class AnswerWatch : IFrameObserver
{
    private const uint Miner = 16, Botanist = 17;

    private static readonly ActionAnswers Answers = new();
    private static readonly MountWait Wait = new();
    private static readonly NodeOpening Node = new();
    private static bool listening;
    /// <summary>The first error message since the last frame: its row above, its time (<see cref="Environment.TickCount64"/>, cut to 32 bits) below; 0 none.</summary>
    private static long heard;

    /// <summary>The message row the last click, mount or teleport request was refused with; 0 while no refusal was heard for it.</summary>
    public static uint LastRefusal { get; private set; }

    private bool wasLoading, wasGathering;

    private static double Now => Environment.TickCount64 / 1000d;

    /// <summary>A click on <paramref name="o"/> is about to go out.</summary>
    public static void Clicking(IGameObject o)
    {
        var node = o.ObjectKind == ObjectKind.GatheringPoint;
        Did(node ? "a click on a node" : Interact.IsCrystal(o) ? "a click on an aetheryte or shard"
            : o.ObjectKind == ObjectKind.EventNpc ? "a click on an NPC" : "a click on a door or object");
        if (node) Node.Clicked(o.GameObjectId, Now);
    }

    /// <summary>The game said it would take Mount, which is about to be pressed.</summary>
    public static void Mounting()
    {
        if (Wait.Frame(Now, applies: true, status: 0) is { } line) Note(line);
        Did("Mount");
    }

    public static void Teleporting() => Did("a teleport request");

    private static void Did(string what)
    {
        if (!listening)
        {
            listening = true;
            Services.Chat.LogMessage += OnLogMessage;
        }
        Interlocked.Exchange(ref heard, 0);
        LastRefusal = 0;
        Answers.Did(what, Now);
    }

    /// <summary>Plugin.cs, on unload.</summary>
    public static void Forget()
    {
        if (!listening) return;
        listening = false;
        Services.Chat.LogMessage -= OnLogMessage;
    }

    private static void OnLogMessage(ILogMessage message)
    {
        if (message.GameData.ValueNullable?.LogKind.RowId != (uint)XivChatType.ErrorMessage) return;
        Interlocked.CompareExchange(ref heard, (long)message.LogMessageId << 32 | (uint)Environment.TickCount64, 0);
    }

    public void Observe()
    {
        if (Interlocked.Exchange(ref heard, 0) is var told and not 0)
        {
            var ago = unchecked((uint)Environment.TickCount64 - (uint)told) / 1000d;
            if (Answers.Refused((uint)(told >> 32), Now - ago) is { } refusal)
            {
                LastRefusal = (uint)(told >> 32);
                Note(refusal);
            }
        }
        var c = Services.Condition;
        var loading = GameState.AreaLoads.Loading;
        var gathering = c[ConditionFlag.Gathering] && GameState.CurrentJob is Miner or Botanist;
        if (wasLoading && !loading && !c[ConditionFlag.Mounted] && MayRideHere()) Wait.Begin("the loading screen", Now);
        else if (wasGathering && !gathering && !loading) Wait.Begin("the node closed", Now);
        (wasLoading, wasGathering) = (loading, gathering);
        if (Wait.Waiting)
        {
            var applies = Services.Objects.LocalPlayer is { IsDead: false } && !loading && !gathering && !c[ConditionFlag.Mounted]
                && !c[ConditionFlag.OccupiedInCutSceneEvent] && !c[ConditionFlag.WatchingCutscene] && !c[ConditionFlag.WatchingCutscene78];
            if (Wait.Frame(Now, applies, applies ? Travel.MountStatus : 1) is { } line) Note(line);
        }
        if (Node.Watching && Node.Frame(Now, Interact.Ready("Gathering") != null || Interact.Ready("GatheringMasterpiece") != null,
            c[ConditionFlag.ExecutingGatheringAction]) is { } opened) Note(opened);
    }

    private static bool MayRideHere() => Services.Data.GetExcelSheet<TerritoryType>().GetRowOrDefault(Services.ClientState.TerritoryType)?.Mount == true;

    private static void Note(string text) => DebugLog.Write("answer", text);
}
