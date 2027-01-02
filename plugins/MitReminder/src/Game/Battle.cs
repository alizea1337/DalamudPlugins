using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using MitReminder.Logic;

namespace MitReminder.Game;

internal sealed class Battle(IClientState client, IDutyState duties, ICondition conditions, IObjectTable objects,
    ITargetManager targets, IGameGui gui)
{
    private readonly VisibleButtons buttons = new(gui);
    private readonly EffectObserver effects = new();
    private OverlaySync? act;
    private Func<Notice, Availability>? check;
    private Display currentDisplay = new();
    private long nextScan;
    public Raid Raid { get; } = new();
    public Rect[] Icons { get; } = new Rect[152];
    public int IconCount { get; private set; }
    public Vector2 ViewportSize { private get; set; }
    public bool InCombat { get; private set; }
    public bool CanDraw { get; private set; }
    public uint JobId { get; private set; }
    public int PlayerLevel { get; private set; }
    public Notice? Notice { get; private set; }
    public long FrameTime { get; private set; }

    public void Clear()
    {
        StopAct();
        ClearFrame();
    }

    private void ClearFrame()
    {
        JobId = 0;
        PlayerLevel = 0;
        Notice = null;
        IconCount = 0;
        CanDraw = false;
    }

    public void Reset(bool leave)
    {
        Clear();
        nextScan = 0;
        effects.Reset();
        if (leave)
            Raid.Leave();
        else
            Raid.Wipe();
    }

    // Only called by IFramework.Update. Draw sees numbers, strings and rectangles, never game objects.
    public void Read(long now, Display display, int actPort, Skill? preview)
    {
        ClearFrame();
        FrameTime = now;
        InCombat = conditions[ConditionFlag.InCombat];
        if (!client.IsLoggedIn || client.IsPvP || conditions[ConditionFlag.DutyRecorderPlayback])
        {
            if (Raid.Visit.Fight != null)
                Reset(true);
            return;
        }

        int territory = (int)client.TerritoryType;
        int duty = (int)duties.ContentFinderCondition.RowId;
        if (Raid.Visit.Fight is { } current &&
            (current.Territory != territory || (duty != 0 && current.Duty != duty)))
            Reset(true);

        if (conditions[ConditionFlag.BetweenAreas] || conditions[ConditionFlag.BetweenAreas51] ||
            conditions[ConditionFlag.WatchingCutscene] || conditions[ConditionFlag.WatchingCutscene78] ||
            conditions[ConditionFlag.OccupiedInCutSceneEvent] || client.IsGPosing ||
            objects.LocalPlayer is not { } player || player.Level == 0 || (duty == 0 && Raid.Visit.Fight != null))
        {
            StopAct();
            Raid.Suspend();
            effects.Reset();
            return;
        }
        CanDraw = !gui.GameUiHidden;
        JobId = player.ClassJob.RowId;
        PlayerLevel = player.Level;
        var job = Actions.Job(JobId);
        if (job == null)
        {
            if (Raid.Visit.Fight != null)
                Reset(true);
            return;
        }
        var fight = Encounter.Find(territory, duty);
        if (fight != null && Raid.Observe(territory, duty, job, Math.Min((int)player.Level, fight.Level)))
        {
            StopAct();
            effects.Reset();
        }

        if (!InCombat && CanDraw && preview != null && preview.Available(job, player.Level))
        {
            IconCount = buttons.Read(JobId, preview.Id, Icons, out var scan, preview: true);
            Raid.Log.Buttons(preview, scan, IconCount);
        }
        if (fight == null)
            return;

        bool alive = !player.IsDead && player.CurrentHp > 0;
        if (InCombat && alive && Raid.Tracking && display.UseAct && duties.IsDutyStarted && OverlaySocket.ValidPort(actPort))
        {
            act ??= new OverlaySync(Raid.Data!, actPort);
            Raid.ActStatus = act.State;
        }
        else if (act != null)
            StopAct();

        Span<BossCast> casts = stackalloc BossCast[16];
        Span<ActSignal> log = stackalloc ActSignal[16];
        int n = 0, logged = 0;
        if (InCombat && alive && Raid.Tracking && now >= nextScan)
        {
            n = ReadCasts(casts);
            if (n >= 0 && act != null)
                logged = ResolveSignals(act, log);
            nextScan = now + 33;
        }
        currentDisplay = display;
        var due = Raid.Update(now, InCombat, alive, casts[..Math.Max(0, n)], log[..logged],
            check ??= CheckAvailability, overflow: n < 0);
        if (due is not { } cue || !CanDraw || !duties.IsDutyStarted)
        {
            effects.Reset();
            return;
        }
        Notice = cue;
    }

    private void StopAct()
    {
        act?.Dispose();
        act = null;
        Raid.ActStatus = ActState.Off;
    }

    private int ResolveSignals(OverlaySync reader, Span<ActSignal> log)
    {
        int count = 0;
        for (int i = 0; i < log.Length && reader.TryRead(out var entry); i++)
        {
            if (objects.SearchByEntityId(entry.ActorId) is not IBattleNpc npc || npc.IsDead ||
                npc.EntityId != entry.ActorId || entry.DurationMs > 0 &&
                (npc.IsCasting || (npc.StatusFlags & StatusFlags.InCombat) == 0))
                continue;
            if (entry.Resolve(npc.BaseId, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) is { } signal)
                log[count++] = signal;
        }
        return count;
    }

    private int ReadCasts(Span<BossCast> casts)
    {
        int count = 0;
        // CharacterManagerObjects comprises the first 200 entries. Indexing avoids a per-scan enumerator.
        int end = Math.Min(200, objects.Length);
        for (int i = 0; i < end; i++)
        {
            if (objects[i] is not IBattleNpc npc || !npc.IsCasting || npc.IsDead ||
                npc.CastActionType != (byte)ActionType.Action || npc.EntityId is 0 or 0xE0000000)
                continue;
            float elapsed = npc.CurrentCastTime;
            float total = npc.TotalCastTime;
            if (!(elapsed >= 0 && elapsed <= total && total is > 0 and < 180))
                continue;
            var cast = new BossCast(npc.CastActionId, npc.BaseId, npc.EntityId, (int)(elapsed * 1000), (int)(total * 1000));
            if (!Raid.TryCollectCast(cast, casts, ref count))
                return -1;
        }
        return count;
    }

    private unsafe Availability CheckAvailability(Notice cue)
    {
        if (!CanDraw) return new(Gate.HiddenUi);
        if (!duties.IsDutyStarted) return new(Gate.DutyNotStarted);
        if (objects.LocalPlayer is not { } player) return new(Gate.PlayerMissing);
        if (objects.SearchByEntityId(cue.Actor) is not IBattleNpc npc) return new(Gate.ActorMissing);
        if (npc.IsDead) return new(Gate.ActorDead);
        if (!Raid.MatchesActor(npc.EntityId, npc.BaseId)) return new(Gate.ActorChanged);
        var skill = cue.Skill;
        var am = ActionManager.Instance();
        if (am == null) return new(Gate.ManagerMissing);
        uint adjusted = am->GetAdjustedActionId(skill.Id);
        if (adjusted != skill.Id) return new(Gate.Replaced, (int)adjusted);

        IBattleChara holder = player;
        ulong target = player.GameObjectId;
        if (skill.Target is "enemy" or "nearbyEnemies")
        {
            if (!npc.IsTargetable) return new(Gate.Untargetable);
            if ((npc.StatusFlags & StatusFlags.InCombat) == 0) return new(Gate.NotEngaged);
            if (!Raid.Data!.CanBind(cue.Row, npc.BaseId)) return new(Gate.SourceMismatch);
            holder = npc;
            if (skill.Target == "enemy")
            {
                if ((targets.SoftTarget ?? targets.Target)?.GameObjectId != npc.GameObjectId)
                    return new(Gate.WrongTarget);
                target = npc.GameObjectId;
            }
            else
            {
                var distance = Vector3.Distance(player.Position, npc.Position);
                var limit = 5 + npc.HitboxRadius;
                if (!(distance <= limit))
                    return new(Gate.OutOfRange, (int)MathF.Round(distance * 10), (int)MathF.Round(limit * 10));
            }
        }

        var effect = CheckEffect(player, holder, skill);
        if (effect != Availability.Ready)
            return effect;
        // A hardcast can span the warning. Keep recasts and charges mandatory throughout.
        bool casting = player.IsCasting;
        uint status = am->GetActionStatus(ActionType.Action, skill.Id, target, checkRecastActive: true, checkCastingActive: !casting);
        if (status != 0) return new(Gate.ActionStatus, (int)status);
        if (am->GetCurrentCharges(skill.Id) == 0) return new(Gate.NoCharges);

        // Check before the queue commits to a cue. A hidden button must not block a visible one.
        int count = 0;
        if (currentDisplay.Frame || currentDisplay.ButtonTime)
        {
            count = buttons.Read(JobId, skill.Id, Icons, out var scan);
            Raid.Log.Buttons(skill, scan, count, cue.Row);
        }
        var output = Hotbar.Check(currentDisplay, Icons.AsSpan(0, count), ViewportSize);
        if (output.Blocked)
            return output;
        IconCount = count;
        return casting ? Availability.Casting : Availability.Ready;
    }

    private Availability CheckEffect(IPlayerCharacter player, IBattleChara holder, Skill skill)
    {
        if (skill.StatusId == 0)
            return Availability.Ready;
        uint source = 0;
        float seconds = 0;
        foreach (var status in holder.StatusList)
        {
            if (status.StatusId != skill.StatusId &&
                !(skill.Conflict == "physicalRanged" && status.StatusId is 1934 or 1951 or 1826))
                continue;
            if (status.StatusId != skill.StatusId)
                return new(Gate.ConflictingEffect, (int)status.StatusId);
            source = status.SourceId;
            seconds = status.RemainingTime;
            break;
        }
        if (effects.Applied(player.EntityId, skill.Id, skill.StatusId, holder.EntityId, source, seconds))
            return Availability.Used;
        if (!(seconds > 0))
            return Availability.Ready;
        var gate = source == player.EntityId ? Gate.OwnEffect : source is 0 or 0xE0000000 ? Gate.UnknownEffect : Gate.OtherEffect;
        return new(gate, (int)(seconds * 1000));
    }
}
