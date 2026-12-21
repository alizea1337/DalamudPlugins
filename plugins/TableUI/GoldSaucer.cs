using System.Collections.Concurrent;
using Dalamud.Game;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Enums;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using TableUI.Logic;
using Lumina.Excel.Sheets;

namespace TableUI;

/// <summary>
/// A mode's unlock and queue on the framework thread: which chain quests are done, Provenance's quest chain through its
/// IPC (docs/ipc.md in Provenance), and registration through the game's Duty Finder.
/// </summary>
internal sealed unsafe class GoldSaucer
{
    private const uint QuestBase = 65536;
    private readonly IClientState client;
    private readonly ICondition condition;
    private readonly IGameGui gui;
    private readonly Journal log;
    private readonly Mode mode;
    private readonly ICallGateSubscriber<bool> ready;
    private readonly ICallGateSubscriber<uint[], string, bool> play;
    private readonly ICallGateSubscriber<string> status;
    private readonly ICallGateSubscriber<object> stop;
    private readonly uint[] watched;
    private readonly Dictionary<uint, (string En, string De)> quests = new();
    private readonly Dictionary<uint, NamedEntry> entries = new();
    private readonly Dictionary<uint, uint> territories = new();
    private readonly ConcurrentQueue<SaucerIntent> intents = new();
    private readonly Registration registration = new();
    private readonly Requeue requeue = new();
    private HashSet<uint> done = [];
    private long nextQuests, nextReady, nextStatus;
    private bool provenance, refused;
    private readonly ChainOwner chain = new();
    private RunStatus run = new(RunKind.Missing, "");
    private QueueStep lastStep;
    private string? ipcFault;

    public SaucerState? State { get; private set; }

    public GoldSaucer(IDalamudPluginInterface plugin, IDataManager data, IClientState client, ICondition condition,
        IGameGui gui, Journal log, Mode mode)
    {
        this.client = client;
        this.condition = condition;
        this.gui = gui;
        this.log = log;
        this.mode = mode;
        ready = plugin.GetIpcSubscriber<bool>("Provenance.Ready");
        play = plugin.GetIpcSubscriber<uint[], string, bool>("Provenance.Quests.Play");
        status = plugin.GetIpcSubscriber<string>("Provenance.Quests.Status");
        stop = plugin.GetIpcSubscriber<object>("Provenance.Quests.Stop");
        watched = mode.Chain.Concat(Modes.Envoys).Concat(mode.Rows.Select(r => r.Needs).Where(q => q != 0)).Distinct().ToArray();
        var english = data.GetExcelSheet<Quest>(ClientLanguage.English);
        var german = data.GetExcelSheet<Quest>(ClientLanguage.German);
        foreach (var id in watched)
            quests[id] = (Text(english.GetRowOrDefault(QuestBase + id)?.Name.ExtractText(), $"Quest {id}"),
                Text(german.GetRowOrDefault(QuestBase + id)?.Name.ExtractText(), $"Quest {id}"));
        var en = data.GetExcelSheet<ContentFinderCondition>(ClientLanguage.English);
        var de = data.GetExcelSheet<ContentFinderCondition>(ClientLanguage.German);
        foreach (var row in mode.Rows)
        {
            var name = en.GetRowOrDefault(row.Condition);
            entries[row.Condition] = new(row, Capital(Text(name?.Name.ExtractText(), $"#{row.Condition}")),
                Capital(Text(de.GetRowOrDefault(row.Condition)?.Name.ExtractText(), $"#{row.Condition}")));
            territories[row.Condition] = name?.TerritoryType.RowId ?? 0;
        }
    }

    private static string Text(string? value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
    private static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>From the window (any thread): carried out on the next tick.</summary>
    public void Request(SaucerIntent intent) => intents.Enqueue(intent);

    /// <summary>Stops queueing again and any registration under way (the plugin's stop command, a fault).</summary>
    public void Disarm()
    {
        requeue.Disarm();
        if (registration.Working) registration.Cancel();
    }

    /// <summary>Stops the quest chain this plugin asked Provenance for, if one is still its own (the stop command, unloading). Framework thread.</summary>
    public void StopChain()
    {
        if (!chain.Ours) return;
        Ipc(() => { stop.InvokeAction(); return true; }, false);
        chain.Stopped();
        log.Information("{Mode}: asked Provenance to stop our quests", mode.Requester);
    }

    /// <summary>Framework thread. <paramref name="atTable"/>: the match window is open.</summary>
    public void Tick(long now, Preferences prefs, bool atTable)
    {
        if (!client.IsLoggedIn)
        {
            done = [];
            refused = false;
            chain.Stopped();
            registration.Cancel();
            requeue.Disarm();
            intents.Clear();
            State = null;
            return;
        }
        if (now >= nextQuests)
        {
            nextQuests = now + 1000;
            var fresh = new HashSet<uint>();
            foreach (var id in watched) if (QuestManager.IsQuestComplete(QuestBase + id)) fresh.Add(id);
            done = fresh;
        }
        PollProvenance(now);
        var finder = ContentsFinder.Instance();
        var queued = condition[ConditionFlag.InDutyQueue] || condition[ConditionFlag.BoundByDuty] || Visible("ContentsFinderConfirm")
            || finder != null && finder->QueueInfo.QueueState != ContentsFinderQueueState.None;
        while (intents.TryDequeue(out var intent)) Handle(intent, now, atTable);

        var scene = Table.SceneClear();
        var loading = condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51];
        // The match is the entry's own zone; an NPC table elsewhere is not one.
        if (requeue.Tick(now, prefs.Requeue, client.TerritoryType == territories.GetValueOrDefault(requeue.Row),
                queued, !loading && !atTable && scene))
        {
            log.Information("{Mode}: queueing again for duty {Row}", mode.Requester, requeue.Row);
            registration.Start(requeue.Row, now);
        }
        if (registration.Working) Register(now, queued, scene);
        if (registration.Step != lastStep)
        {
            log.Information("{Mode}: queue step {Step} for duty {Row}", mode.Requester, registration.Step, registration.Row);
            if (registration.Step == QueueStep.Queued && prefs.Requeue) requeue.Arm(registration.Row);
            if (registration.Step == QueueStep.Failed)
            {
                requeue.Disarm();
                log.Information("{Mode}: queue for duty {Row} stopped: {Problem}", mode.Requester, registration.Row, registration.Problem);
            }
            lastStep = registration.Step;
        }

        bool Done(uint id) => done.Contains(id);
        var offered = Unlock.Entries(mode, Done).Select(e => entries[e.Condition]).ToArray();
        State = new(mode, Unlock.Show(mode, true, Done, run.Kind, chain.Ours),
            mode.Chain.Select(Line).ToArray(), Modes.Envoys.Select(Line).ToArray(), provenance, run, chain.Ours, refused,
            offered, entries[Unlock.Pick(prefs.QueueRow, offered.Select(e => e.Entry).ToArray()).Condition],
            registration.Step == QueueStep.Idle ? null : entries.GetValueOrDefault(registration.Row),
            registration.Step, registration.Problem, queued,
            mode.Rows.Where(r => r.Needs != 0 && !Done(r.Needs)).Select(r => (Line(r.Needs), entries[r.Condition])).ToArray());
    }

    private QuestLine Line(uint id) => new(id, quests[id].En, quests[id].De, done.Contains(id));

    private void Handle(SaucerIntent intent, long now, bool atTable)
    {
        switch (intent)
        {
            case SaucerIntent.Play p when provenance && p.Quests.Length > 0:
                var accepted = Ipc(() => play.InvokeFunc(p.Quests, mode.Requester), false);
                chain.Played(accepted);
                refused = !accepted;
                if (accepted) run = new(RunKind.Idle, "");
                // Provenance takes the request on its next frame; until then the status still shows the last chain.
                nextStatus = now + 250;
                log.Information("{Mode}: asked Provenance for quests {Quests}: {Answer}", mode.Requester, string.Join(",", p.Quests), accepted);
                break;
            case SaucerIntent.Stop:
                StopChain();
                break;
            case SaucerIntent.Queue q when !registration.Working && !atTable && entries.ContainsKey(q.Condition):
                requeue.Disarm();
                registration.Start(q.Condition, now);
                break;
        }
    }

    private void PollProvenance(long now)
    {
        if (now >= nextReady)
        {
            nextReady = now + 2000;
            var was = provenance;
            provenance = Ipc(() => ready.InvokeFunc(), false);
            if (!provenance) { run = new(RunKind.Missing, ""); chain.Stopped(); }
            else if (!was) nextStatus = 0;
        }
        if (!provenance || now < nextStatus) return;
        nextStatus = now + 500;
        run = RunStatus.Parse(Ipc<string?>(() => status.InvokeFunc(), null));
        chain.Observe(run.Kind);
    }

    /// <summary>Another plugin's failure must never stop this one: any exception means "not there".</summary>
    private T Ipc<T>(Func<T> call, T fallback)
    {
        try { return call(); }
        catch (Exception e)
        {
            // Not loaded is the normal case; anything else once per kind, type only.
            if (e is not Dalamud.Plugin.Ipc.Exceptions.IpcNotReadyError && ipcFault != e.GetType().Name)
            {
                ipcFault = e.GetType().Name;
                log.Warning("{Mode}: Provenance IPC failed with {Type}", mode.Requester, ipcFault);
            }
            return fallback;
        }
    }

    private bool Visible(string name)
    {
        var addon = (AtkUnitBase*)gui.GetAddonByName(name).Address;
        return addon != null && addon->IsVisible;
    }

    // ------------------------------------------------------------------ the Duty Finder

    private void Register(long now, bool queued, bool scene)
    {
        var row = registration.Row;
        var window = (AddonContentsFinder*)gui.GetAddonByName("ContentsFinder").Address;
        var shown = window != null && window->IsVisible && window->IsReady && window->RootNode != null;
        var agent = AgentContentsFinder.Instance();
        var join = shown && window->NumBlockingAddons == 0 && !window->ShouldIgnoreInputs() && ButtonReady(window->JoinButton);
        var view = new DutyFinderView(scene, queued, shown, agent == null ? Ticked.None : Selection(agent, row), join);
        switch (registration.Tick(now, view))
        {
            // AgentContentsFinder.OpenRegularDuty(uint contentsFinderCondition, bool hideIfShown): the game's own
            // "open the Duty Finder at this duty". hideIfShown false, or an open window would close instead.
            case QueueAction.Open when agent != null && Table.SceneClear():
                agent->OpenRegularDuty(row, false);
                break;
            case QueueAction.Join when Table.SceneClear() && Selection(agent, row) == Ticked.Only:
                if (!Click(&window->AtkUnitBase, window->JoinButton))
                    log.Warning("{Mode}: the Duty Finder's Join button had no click event", mode.Requester);
                break;
        }
    }

    /// <summary>Exactly our entry ticked and no roulette: anything else is never joined along with it.</summary>
    private static Ticked Selection(AgentContentsFinder* agent, uint row)
    {
        if (agent == null) return Ticked.None;
        if (agent->HasRouletteSelected) return Ticked.Other;
        var picked = agent->SelectedContent;
        var count = picked.LongCount;
        if (count == 0) return Ticked.None;
        if (count > 1) return Ticked.Other;
        var only = picked[0];
        return only.ContentType == ContentsType.Regular && only.Id == row ? Ticked.Only : Ticked.Other;
    }

    /// <summary>A button that's there, enabled, visible and wired to its event (each pointer checked before it's followed).</summary>
    internal static bool ButtonReady(AtkComponentButton* b)
        => b != null && b->AtkComponentBase.OwnerNode != null && b->AtkResNode != null && b->IsEnabled && b->AtkResNode->IsVisible()
           && b->AtkComponentBase.OwnerNode->AtkResNode.AtkEventManager.Event != null;

    /// <summary>Sends the click the button itself would send: its window's own ButtonClick event, as a mouse click does.</summary>
    internal static bool Click(AtkUnitBase* window, AtkComponentButton* button)
    {
        if (!ButtonReady(button)) return false;
        var evt = button->AtkComponentBase.OwnerNode->AtkResNode.AtkEventManager.Event;
        for (var i = 0; evt != null && i < 64; ++i, evt = evt->NextEvent)
        {
            if (evt->State.EventType != AtkEventType.ButtonClick || evt->Listener != &window->AtkEventListener
                || (evt->State.StateFlags & AtkEventStateFlags.IsGlobalEvent) != 0) continue;
            var click = *evt;
            AtkEventData input = default;
            window->ReceiveEvent(AtkEventType.ButtonClick, (int)click.Param, &click, &input);
            return true;
        }
        return false;
    }
}
