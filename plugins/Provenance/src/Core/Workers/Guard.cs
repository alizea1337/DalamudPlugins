using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using ECommons;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using ECommons.Automation;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Provenance.Core.Game;
using Provenance.Core.Logic.Run;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Workers;

/// <summary>
/// Security checks that run every frame: cancels trade windows someone else opened (a common scam is to trade a
/// moment before a run moves items around), and while a run works, stops everything when the character is moved
/// and nothing explains the move (a game master can summon a character, for example), when someone may be
/// watching (a game master around, a player appearing close by, a player close by the game doesn't draw), or when
/// Questionable starts running its quests (two plugins can't drive the character at once).
/// </summary>
internal sealed unsafe class Guard
{
    private readonly CoreContext core;
    private DateTime lastTrade;
    private readonly MoveWatch moves = new();
    private readonly PlayerWatch players = new();
    private bool watching;

    public Guard(CoreContext core) => this.core = core;

    public void Tick()
    {
        WatchOtherPlugins();
        Watch();
        var s = core.Config.Security;
        if (!s.DeclineTrades || (s.TradesOnlyDuringRuns && !core.Activities.AnyActive) || Scene.Busy) return;
        if (!GenericHelpers.TryGetAddonByName<AtkUnitBase>("Trade", out var trade) || !trade->IsVisible) return;
        if (DateTime.UtcNow - lastTrade < TimeSpan.FromSeconds(1)) return;
        lastTrade = DateTime.UtcNow;
        Callback.Fire(trade, true, -1);
        trade->Close(true);
        core.Activities.Note(L("Declined a trade request."));
        Core.Game.Echo.Print(L("Declined a trade request (Security tab)."));
    }

    /// <summary>
    /// Questionable, GatherBuddy Reborn's auto-gather and Artisan's lists can't be paused from outside, so while a run
    /// works and one of them starts, everything stops as with the tripwire (whatever the tripwire's settings); so too
    /// when AutoHook is switched on while a run fishes. A run that isn't working is left as it is.
    /// </summary>
    private void WatchOtherPlugins()
    {
        var working = core.Activities.AnyWorking;
        if (OtherPlugins.StopReason(working, core.Activities.WorkingWork) is { } reason)
            StopAll(reason, "another plugin acts on its own: " + OtherPlugins.DescribeMore() + "; Questionable running " + OtherPlugins.State.QuestionableDrives);
    }

    /// <summary>
    /// While the run or the Cosmic loop works (not paused, not waiting out a duty or a knock-out): a frame of where
    /// the character is and whether anything explains a move, and a few times a second who is around. Starting,
    /// resuming or a pause starts the watch afresh.
    /// </summary>
    private void Watch()
    {
        var sec = core.Config.Security;
        var look = new WatchFor(sec.StopForGameMaster, sec.StopWhenPlayerAppears, sec.StopForHiddenPlayer, Math.Clamp(sec.NearbyYalms, 5, 50));
        var lookAround = look.GameMasters || look.Appearing || look.Hidden;
        var working = (sec.StopWhenMoved || lookAround) && core.Activities.AnyWorking;
        if (!working)
        {
            if (watching) { moves.Reset(); players.Reset(); }
            watching = false;
            return;
        }
        watching = true;
        var now = DateTime.UtcNow;
        var c = Services.Condition;
        var me = Services.Objects.LocalPlayer;
        var loading = me == null || c[ConditionFlag.BetweenAreas] || c[ConditionFlag.BetweenAreas51];
        var explained = MoveIntent.Expected
                        || c[ConditionFlag.Casting] || c[ConditionFlag.Casting87]
                        || c[ConditionFlag.OccupiedInEvent] || c[ConditionFlag.OccupiedInQuestEvent]
                        || c[ConditionFlag.OccupiedInCutSceneEvent] || c[ConditionFlag.WatchingCutscene] || c[ConditionFlag.WatchingCutscene78]
                        || c[ConditionFlag.Unconscious]
                        || c[ConditionFlag.BoundByDuty] || c[ConditionFlag.BoundByDuty56] || c[ConditionFlag.BoundByDuty95];

        if (sec.StopWhenMoved
            && moves.Feed(new MoveSample(now, Services.ClientState.TerritoryType, me?.Position ?? default, loading, explained)) is { } move
            && !(move.ZoneChanged && me != null && Borders.Table.Crossed(move.From, move.To, me.Position)))
        {
            var what = move.ZoneChanged
                ? L($"the character was moved to {ZoneName(move.To)}")
                : L($"the character was moved {move.Yalms:N0} yalms in an instant");
            StopEverything(L($"{what} without a teleport, the aethernet, a door or anything Provenance did"),
                $"unexpected move: zone {move.From} -> {move.To}, {move.Yalms:0.0} yalms");
            return;
        }

        if (!lookAround) return;
        // A zone change or a trip brings new players around without anyone having appeared.
        if (loading || explained) players.Unsettle(now);
        if (me == null || !players.Due(now)) return;
        if (players.Feed(now, me.Position, Around(me, look.Appearing), look) is not { } who) return;
        var message = who.Messages(Services.Objects.SearchById(who.Id)?.Name.TextValue);
        StopAll(message.Report, $"{who.Kind} player {who.Yalms:0.0} yalms away", message.Chat);
    }

    /// <summary>The other players in the object table, with what the watch needs to know about each.</summary>
    /// <param name="atCrystals">
    /// Also tell who stands at an aetheryte or shard. Only a player appearing is judged by it, and finding the crystals
    /// reads the name of every event object. Read afresh each time: shards come into the table as the character moves.
    /// </param>
    private static List<SeenPlayer> Around(IPlayerCharacter me, bool atCrystals)
    {
        var crystals = new List<Vector3>();
        if (atCrystals)
            foreach (var o in Services.Objects)
                if (Interact.IsCrystal(o)) crystals.Add(o.Position);
        var list = new List<SeenPlayer>();
        foreach (var o in Services.Objects)
        {
            if (o is not IPlayerCharacter pc || pc.GameObjectId == me.GameObjectId) continue;
            var go = (GameObjectStruct*)pc.Address;
            var hidden = go != null && (go->RenderFlags & VisibilityFlags.Model) != 0;
            var gm = pc.OnlineStatus.RowId is >= 1 and <= 3;
            var party = false;
            foreach (var m in Services.Party)
                if (m.EntityId == pc.EntityId) { party = true; break; }
            var atCrystal = false;
            foreach (var at in crystals)
                if (Vector3.Distance(at, pc.Position) <= 12f) { atCrystal = true; break; }
            list.Add(new SeenPlayer(pc.GameObjectId, pc.Position, hidden, gm, party, atCrystal));
        }
        return list;
    }

    /// <summary>The tripwire went off: everything stops (<see cref="StopAll"/>), with what set it off.</summary>
    private void StopEverything(string what, string forLog) => StopAll(L($"Stopped everything: {what} (Security tab)."), forLog);

    /// <summary>Stops the run and the loops at once (even mid-craft), stops walking and flying, and says why.</summary>
    private void StopAll(string reason, string forLog, string? chat = null)
    {
        moves.Reset();
        players.Reset();
        watching = false;
        DebugLog.Write("guard", $"[!] {forLog}; {core.Activities.DescribeWorking()}");
        core.Activities.StopWorking(reason);
        Navigator.Stop();
        Services.Chat.PrintError("[Provenance] " + (chat ?? reason));
    }

    private static string ZoneName(uint territory)
        => Data.FishAccess.Zone(territory) is { Length: > 0 } name ? name : L("another zone");
}
