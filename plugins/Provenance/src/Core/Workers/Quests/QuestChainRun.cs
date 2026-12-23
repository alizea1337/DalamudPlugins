using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Interface;
using Provenance.Core.Game;
using Provenance.Core.Game.Quests;
using Provenance.Core.Logic.Quests;
using Provenance.Core.Logic.Run;
using Provenance.Core.UI;
using Provenance.Core.UI.Pages;
using Provenance.Core.UI.Theme;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Workers.Quests;

/// <summary>
/// Plays a chain of quests another plugin asked for over IPC (<c>Provenance.Quests.Play</c>, only the quests
/// <see cref="QuestChainRequest.Offered"/> lists): in the order their prerequisites allow (<see cref="QuestChain.Order"/>),
/// skipping the complete ones, each one travelled to, taken on at its giver (<see cref="QuestAccept"/>), played with the step
/// engine (<see cref="QuestStepper"/>) and handed in. A prerequisite outside the chain or a class level too low stops it
/// before it starts, with the quest named. The quest's own Yes/No questions (its text sheet's question rows, in the game's
/// language: "Travel to the Gold Saucer?") are answered Yes, a few times at most per quest and only while the game has no
/// scene tasks; any other question, window or step the engine hands over makes the run wait for the player, and it carries
/// on by itself once the quest moves on (or on Resume). The quest's cutscenes are skipped (after a hand-in only its own: <see cref="HandInEvent"/>), /say is left to the player. Every phase is
/// bounded. Shows in the compact window with the caller's name; no page of its own. Framework thread, except
/// <see cref="Request"/>, <see cref="RequestStop"/> and <see cref="StatusText"/>, which any thread may call.
/// </summary>
internal sealed unsafe class QuestChainRun : IActivity, ICompactView
{
    private enum Phase { Idle, Next, Travel, Accept, Play, Settle, Waiting }

    private static readonly TimeSpan TravelLimit = TimeSpan.FromMinutes(6);
    /// <summary>One quest's steps at most, from accepted to handed in.</summary>
    private static readonly TimeSpan PlayLimit = TimeSpan.FromMinutes(20);
    /// <summary>After a hand-in: the quest's last question, its cutscene and a zone change (the Gold Saucer's airship) at most.</summary>
    private static readonly TimeSpan SettleLimit = TimeSpan.FromSeconds(60);
    /// <summary>The game quiet this long after a hand-in before the next quest.</summary>
    private static readonly TimeSpan SettleQuiet = TimeSpan.FromSeconds(1.5);
    /// <summary>The game's quest data or a scene keeping the next quest from starting, at most.</summary>
    private static readonly TimeSpan NotReadyLimit = TimeSpan.FromMinutes(2);
    /// <summary>Waiting for the player at most, then the run fails.</summary>
    private static readonly TimeSpan WaitLimit = TimeSpan.FromMinutes(20);
    private const int MaxGiverTrips = 2;
    /// <summary>The quest's own question is answered Yes this many times at most per quest, then it's the player's.</summary>
    private const int MaxYes = 3;
    /// <summary>Starts of one quest per run (Resume included); progress the player made in between doesn't count.</summary>
    private const int MaxStarts = 4;

    private static readonly string[] InTheWayOfAccept =
        { "Request", "TelepotTown", "Shop", "ShopExchangeItem", "ShopExchangeCurrency", "InclusionShop", "RecipeNote", "Trade" };

    private readonly CoreContext core;
    private readonly QuestStepper stepper;
    private readonly QuestTravel travel = new();
    private readonly HandInEvent handIn = new();
    private readonly RunLog log = new();
    private readonly Dictionary<uint, int> starts = new();
    private readonly object gate = new();

    // Set from any thread under the lock, taken on the framework thread.
    private (IReadOnlyList<uint> Rows, string Requester)? pending;
    private bool stopAsked;
    /// <summary>A caller's request holds the run from <see cref="Request"/> until the run it started ends (under the lock).</summary>
    private bool claimed;
    /// <summary>What <see cref="Request"/> may know of the framework thread's state, copied there each frame (under the lock):
    /// the caller the run waits for (null unless it waits for the player), and whether another activity is under way.</summary>
    private string? waitingFor;
    private bool otherActive;
    private volatile string statusText = QuestChainStatus.Text(QuestChainState.Idle, "");

    private IReadOnlyList<ChainQuest> chain = Array.Empty<ChainQuest>();
    private string requester = "";
    private Phase phase;
    private QuestChainState state;
    private uint quest;
    private QuestAccept? accept;
    private IReadOnlyList<string> ownQuestions = Array.Empty<string>();
    private DateTime phaseUntil, waitUntil, settleUntil, quietSince, notReadySince, waitSince;
    private int giverTrips, yesAnswers;
    private SkipMenu skipMenu;
    private ulong character;
    private StepperState lastState;
    private byte? waitSequence;
    private bool waitAccepted, waitCompleted;

    public QuestChainRun(CoreContext core)
    {
        this.core = core;
        stepper = new QuestStepper(core, (text, problem) => Note((problem ? "[!] " : "") + text));
    }

    // ------------------------------------------------------------------ IPC side (any thread)

    /// <summary>
    /// Queues a chain from another plugin; the next frame starts it. False when the request isn't valid
    /// (<see cref="QuestChainRequest.Rows"/>) or a run is going or queued: this one (unless it waits for the player and the
    /// same caller asks again: then the new request replaces it) or another activity of Provenance's.
    /// </summary>
    public bool Request(uint[]? shortIds, string? caller)
    {
        if (QuestChainRequest.Rows(shortIds) is not { } rows) return false;
        var name = QuestChainRequest.Requester(caller);
        lock (gate)
        {
            if (pending != null) return false;
            if (claimed && waitingFor != name) return false;
            // As of the last frame; Begin decides again on the framework thread.
            if (otherActive) return false;
            pending = (rows, name);
            claimed = true;
            stopAsked = false;
            statusText = QuestChainStatus.Text(QuestChainState.Running, L("Starting"));
            return true;
        }
    }

    /// <summary>The caller stops the run (or a queued one); the next frame does it.</summary>
    public void RequestStop()
    {
        lock (gate)
        {
            stopAsked = true;
            // A chain queued but not started yet is dropped with it.
            pending = null;
        }
    }

    /// <summary>The run's state for <c>Provenance.Quests.Status</c> (<see cref="QuestChainStatus"/>).</summary>
    public string StatusText => statusText;

    // ------------------------------------------------------------------ IActivity

    public string Name => "quests";
    public string BusyMessage => requester.Length > 0
        ? L($"Provenance is playing quests for {requester}; stop that first.")
        : L("Provenance is playing quests for another plugin; stop that first.");
    public bool Active => phase != Phase.Idle;
    public bool Working => Active && phase != Phase.Waiting;
    public bool Paused => false;
    public string Status { get; private set; } = "";
    public string? StatusLine => Active ? Status : null;
    // Read inside ECommons' cutscene hook: fields only, set by Tick.
    public bool SkipCutscenesNow => Active && (phase == Phase.Settle && handIn.Ours || phase == Phase.Play && stepper.SkipCutscenesNow);

    public void Tick()
    {
        (IReadOnlyList<uint> Rows, string Requester)? take;
        bool stop;
        lock (gate)
        {
            take = pending;
            stop = stopAsked;
            pending = null;
            // The run about to start holds the claim, whatever ended the one before it this frame.
            if (take != null) claimed = true;
            stopAsked = false;
            waitingFor = phase == Phase.Waiting ? requester : null;
            otherActive = core.Activities.Current is { } other && other != this;
        }
        if (stop)
        {
            if (Active) End(QuestChainState.Idle, requester.Length > 0 ? L($"Stopped by {requester}.") : L("Stopped."), false);
            else
            {
                Set(QuestChainState.Idle, "");
                Release();
            }
        }
        if (take is { } request)
        {
            if (Active) End(QuestChainState.Idle, L("Started again."), false, quiet: true, release: false);
            Begin(request.Rows, request.Requester);
        }
        if (!Active) return;
        var now = DateTime.UtcNow;
        if (!Services.ClientState.IsLoggedIn || Services.PlayerState.IsLoaded && Services.PlayerState.ContentId != character)
        {
            End(QuestChainState.Failed, L("The character changed or logged out."), true);
            return;
        }
        if (!Services.PlayerState.IsLoaded || Services.Objects.LocalPlayer == null) return;
        if (phase is Phase.Travel or Phase.Accept or Phase.Play && Completed(quest)) { ToSettle(now); return; }
        if (phase != Phase.Waiting)
        {
            if (GameState.InDuty) { End(QuestChainState.Failed, L("You entered a duty, so the quests stopped."), true); return; }
            if (Services.Objects.LocalPlayer is { IsDead: true }) { End(QuestChainState.Failed, L("You were knocked out, so the quests stopped."), true); return; }
            if (phase is Phase.Travel or Phase.Accept && QuestSteps.InCombat) { End(QuestChainState.Failed, L("You were attacked, so the quests stopped."), true); return; }
            if (phase is Phase.Travel or Phase.Accept or Phase.Play && now >= phaseUntil)
            {
                Wait(phase == Phase.Travel ? L($"The trip to the giver of \"{QuestName(quest)}\" took too long. Go there yourself, then press Resume.")
                    : L($"\"{QuestName(quest)}\" took too long. Play on yourself, then press Resume."), now);
                return;
            }
        }
        switch (phase)
        {
            case Phase.Next: NextQuest(now); break;
            case Phase.Travel: TickTravel(now); break;
            case Phase.Accept: TickAccept(now); break;
            case Phase.Play: TickPlay(now); break;
            case Phase.Settle: TickSettle(now); break;
            case Phase.Waiting: TickWaiting(now); break;
        }
    }

    public void Stop(string? reason = null, bool problem = false, bool now = false)
    {
        if (!Active) return;
        End(QuestChainState.Failed, reason ?? L("Stopped by you."), problem);
    }

    public void Unload()
    {
        if (Active) End(QuestChainState.Idle, L("Stopped."), false, quiet: true);
    }

    public void Note(string text) => DebugLog.Write(Name, text);

    // ------------------------------------------------------------------ start and end

    private void Begin(IReadOnlyList<uint> rows, string caller)
    {
        requester = caller;
        log.Clear();
        starts.Clear();
        chain = Array.Empty<ChainQuest>();
        quest = 0;
        if (core.Activities.Blocker(this) is { } busy) { Refuse(busy); return; }
        if (OtherPlugins.StartBlocker(RunWork.None, lookFirst: true) is { } conflict) { Refuse(conflict); return; }
        if (!Services.ClientState.IsLoggedIn || !Services.PlayerState.IsLoaded || Services.Objects.LocalPlayer == null) { Refuse(L("Log in first.")); return; }
        if (Navigator.CantMove is { } cantMove) { Refuse(cantMove); return; }
        var quests = new List<ChainQuest>();
        foreach (var row in rows)
        {
            if (Read(row) is not { } q) { Refuse(L($"Provenance can't read quest {row - 0x10000} from the game data.")); return; }
            quests.Add(q);
        }
        chain = QuestChain.Order(quests);
        character = Services.PlayerState.ContentId;
        var security = core.Config.Security;
        Travel.AdvancedUnstuck = security.AdvancedUnstuck;
        Travel.StuckAfter = TimeSpan.FromSeconds(Math.Clamp(security.StuckSeconds, 3, 30));
        DebugLog.BeginSession(Name);
        Note($"start for {(requester.Length > 0 ? requester : "another plugin")}: [{string.Join(",", chain.Select(c => $"{c.Row - 0x10000}{(Completed(c.Row) ? " done" : QuestSteps.Accepted(c.Row) ? " accepted" : "")}"))}], "
             + $"job {GameState.CurrentJob} level {GameState.JobLevel(GameState.CurrentJob)}");
        var verdict = QuestChain.Verdict(chain, Completed, QuestSteps.Accepted, GameState.JobLevel(GameState.CurrentJob));
        if (verdict.Block == ChainBlock.AllDone)
        {
            Set(QuestChainState.Done, "");
            Status = L("These quests are complete already.");
            log.Add(Status);
            Release();
            Note("end: all complete already");
            return;
        }
        if (QuestChain.Reason(verdict, chain) is { } refused) { Refuse(refused); return; }
        phase = Phase.Next;
        var opening = requester.Length > 0 ? L($"Playing quests for {requester}.") : L("Playing quests for another plugin.");
        log.Add(opening);
        Echo.Print(opening);
        Running(opening);
    }

    /// <summary>The run can't start: it never became active, the caller reads why in the status.</summary>
    private void Refuse(string why)
    {
        Note($"[!] not started: {why}");
        Status = why;
        log.Add(why, true);
        Set(QuestChainState.Failed, why);
        Release();
        Services.Chat.PrintError("[Provenance] " + why);
    }

    /// <summary>The run a caller started has ended: another request may come.</summary>
    private void Release()
    {
        lock (gate) claimed = false;
    }

    private void End(QuestChainState how, string text, bool problem, bool quiet = false, bool release = true)
    {
        stepper.Stop();
        travel.Cancel();
        Interact.StopApproach();
        accept = null;
        phase = Phase.Idle;
        Status = text;
        log.Add(text, problem);
        Set(how, how == QuestChainState.Done ? "" : text);
        Note($"{(problem ? "[!] " : "")}end ({how}): {text}");
        if (release) Release();
        if (quiet) return;
        if (problem) Services.Chat.PrintError("[Provenance] " + text);
        else Echo.Print(text);
    }

    private void Set(QuestChainState how, string detail)
    {
        state = how;
        statusText = QuestChainStatus.Text(how, detail);
    }

    private void Running(string what)
    {
        Status = what;
        Set(QuestChainState.Running, quest != 0 ? $"{QuestName(quest)} – {what}" : what);
    }

    /// <summary>A step for the player: the run waits, and carries on by itself once the quest moves on (or on Resume).</summary>
    private void Wait(string why, DateTime now)
    {
        stepper.Stop();
        travel.Cancel();
        Interact.StopApproach();
        accept = null;
        phase = Phase.Waiting;
        waitSince = now;
        waitSequence = quest != 0 ? QuestSteps.Sequence(quest) : null;
        waitAccepted = quest != 0 && QuestSteps.Accepted(quest);
        waitCompleted = Completed(quest);
        quietSince = default;
        Status = why;
        log.Add(why, true);
        Set(QuestChainState.Waiting, why);
        Note($"[!] waiting for the player at quest {quest - 0x10000} (sequence {waitSequence?.ToString() ?? "none"}): {why}");
        Services.Chat.PrintError("[Provenance] " + why);
    }

    /// <summary>The player's Resume: the next quest is decided again from the journal.</summary>
    public void Resume()
    {
        if (phase != Phase.Waiting) return;
        Note("resumed by the player");
        phase = Phase.Next;
        notReadySince = default;
        Running(L("Carrying on"));
    }

    private void TickWaiting(DateTime now)
    {
        if (now - waitSince > WaitLimit)
        {
            End(QuestChainState.Failed, requester.Length > 0
                ? L($"Waited {WaitLimit.TotalMinutes:0} minutes for you. Start again from {requester} when you're ready.")
                : L($"Waited {WaitLimit.TotalMinutes:0} minutes for you. Start again from the other plugin when you're ready."), true);
            return;
        }
        // Waiting between quests (none under way, or the last one complete): what held it up has gone once the game is
        // quiet with no question or menu open. Waiting on a quest: the player moved it on.
        var moved = quest == 0 || waitCompleted
            ? QuestSteps.Question() == null && QuestSteps.Menu() == null
            : Completed(quest) || QuestSteps.Accepted(quest) != waitAccepted || QuestSteps.Sequence(quest) != waitSequence;
        if (!moved) { quietSince = default; return; }
        // The player moved the quest on: once the game is quiet, the run takes over again (this start isn't counted).
        if (GameBusy()) { quietSince = default; return; }
        if (quietSince == default) { quietSince = now; return; }
        if (now - quietSince < SettleQuiet) return;
        Note($"quest {(quest == 0 ? 0 : quest - 0x10000)} moved on while waiting; carrying on");
        if (starts.TryGetValue(quest, out var n) && n > 0) starts[quest] = n - 1;
        phase = Phase.Next;
        notReadySince = default;
        Running(L("Carrying on"));
    }

    // ------------------------------------------------------------------ the chain

    private void NextQuest(DateTime now)
    {
        if (GameBusy() || QuestSteps.Loading)
        {
            if (notReadySince == default) notReadySince = now;
            else if (now - notReadySince > NotReadyLimit) { notReadySince = default; Wait(L("The game stayed busy (a scene or a loading screen). Press Resume once it's over."), now); }
            return;
        }
        notReadySince = default;
        if (QuestSteps.Question() != null || QuestSteps.Menu() != null)
        {
            Wait(L("A question or menu Provenance doesn't answer is open. Answer it yourself, then press Resume."), now);
            return;
        }
        var verdict = QuestChain.Verdict(chain, Completed, QuestSteps.Accepted, GameState.JobLevel(GameState.CurrentJob));
        if (verdict.Block == ChainBlock.AllDone)
        {
            End(QuestChainState.Done, requester.Length > 0 ? L($"All quests done for {requester}.") : L("All quests done."), false);
            return;
        }
        if (QuestChain.Reason(verdict, chain) is { } refused) { End(QuestChainState.Failed, refused, true); return; }
        var next = chain[verdict.Next];
        quest = next.Row;
        var count = starts.GetValueOrDefault(quest) + 1;
        if (count > MaxStarts) { End(QuestChainState.Failed, L($"\"{next.Name}\" was started {MaxStarts} times this run: play the rest yourself."), true); return; }
        starts[quest] = count;
        ownQuestions = QuestSteps.Script(quest)?.MenuPrompts.ToList() ?? new List<string>();
        yesAnswers = 0;
        giverTrips = 0;
        accept = null;
        Note($"quest {quest - 0x10000}: start {count} of {MaxStarts}, {(QuestSteps.Accepted(quest) ? $"in the journal at step {QuestSteps.Sequence(quest)}" : "to take on")}, own questions {ownQuestions.Count}");
        log.Add(L($"Next: \"{next.Name}\"."));
        if (QuestSteps.Accepted(quest)) BeginPlay(now);
        else ToTravel(now);
    }

    private void ToTravel(DateTime now)
    {
        travel.Cancel();
        if (Giver(quest) is not { } giver) { Wait(L($"Provenance can't tell where \"{QuestName(quest)}\" starts. Take it on yourself, then press Resume."), now); return; }
        phase = Phase.Travel;
        phaseUntil = now + TravelLimit;
        travel.OnFoot = travel.NoFly = travel.KeepMount = false;
        travel.GoTo(NpcName(giver.Npc), giver.Territory, giver.At, StepRules.TalkWithin, null, knownHeight: true, giver: giver.Npc);
        Running(L($"Travelling to {NpcName(giver.Npc)}"));
        Note($"quest {quest - 0x10000}: to giver {giver.Npc} in {giver.Territory}");
    }

    private void TickTravel(DateTime now)
    {
        if (QuestSteps.InCutscene || QuestSteps.Loading) return;
        travel.Tick();
        if (travel.Status.Length > 0 && travel.Status != Status) Running(travel.Status);
        if (!travel.Done) return;
        if (travel.Current != QuestTravel.State.Arrived)
        {
            Wait(L($"Couldn't reach the giver of \"{QuestName(quest)}\" ({travel.Failure ?? L("the trip failed")}). Go there yourself, then press Resume."), now);
            return;
        }
        Note($"quest {quest - 0x10000}: at the giver");
        phase = Phase.Accept;
        phaseUntil = now + QuestAccept.Limit + TimeSpan.FromSeconds(10);
        if (accept == null) accept = new QuestAccept(QuestName(quest), now);
        else accept.Arrived(now);
        Running(L("Taking the quest on"));
    }

    private void TickAccept(DateTime now)
    {
        if (now < waitUntil) return;
        if (OwnQuestion(now)) return;
        var script = QuestSteps.Script(quest);
        var offerOpen = Interact.Ready("JournalAccept") != null;
        var ownResult = script != null && QuestSteps.ResultFor(script, out _) == QuestSteps.ResultOwner.This;
        var other = InTheWayOfAccept.FirstOrDefault(Interact.IsOpen) ?? (Interact.IsOpen("JournalResult") && !ownResult ? "JournalResult" : null);
        var view = new AcceptView(QuestSteps.Accepted(quest), Scene.Busy, QuestSteps.Busy,
            offerOpen ? Clean(QuestSteps.OfferTitle() ?? "") : null, QuestSteps.Question() != null, QuestSteps.Menu()?.Entries,
            Interact.IsOpen("Talk"), AcceptEnabled: !offerOpen || QuestSteps.AcceptEnabled(), OtherWindow: other,
            Completed: Completed(quest), OwnResult: ownResult, CanComplete: ownResult && QuestSteps.CanComplete(),
            Rewards: ownResult ? QuestSteps.RewardOptions() : null, ExpectsChoice: script is { OptionalRewards.Count: > 0 },
            OwnPick: QuestSteps.OwnMenuPick(quest, accept!));
        var d = accept!.Next(view, now);
        switch (d.Step)
        {
            case AcceptStep.Done:
                Note($"quest {quest - 0x10000}: accepted (completed {view.Completed})");
                accept = null;
                if (view.Completed) ToSettle(now);
                else BeginPlay(now);
                return;
            case AcceptStep.Wait: waitUntil = now.AddSeconds(0.3); return;
            case AcceptStep.SkipTalk: Interact.SkipTalk(); waitUntil = now.AddSeconds(0.3); return;
            case AcceptStep.Pick:
                if (QuestSteps.Menu() is { } menu && d.Entry < menu.Entries.Count) { Note($"menu entry {d.Entry} of {menu.Entries.Count}"); QuestSteps.PickInAccept(accept, d.Entry); }
                waitUntil = now.AddSeconds(1);
                return;
            case AcceptStep.Accept:
                if (QuestSteps.Accept()) { accept.Pressed(now); Note($"quest {quest - 0x10000}: accept pressed"); }
                waitUntil = now.AddSeconds(1);
                return;
            case AcceptStep.Complete:
                if (QuestSteps.PressComplete()) { accept.Completing(now); Note($"quest {quest - 0x10000}: Complete pressed"); }
                waitUntil = now.AddSeconds(1);
                return;
            case AcceptStep.PickReward:
                if (d.Reward is { } reward && QuestSteps.PickReward(reward)) { accept.Picked(reward, now); Note($"quest {quest - 0x10000}: reward slot {reward.Slot}"); }
                waitUntil = now.AddSeconds(1);
                return;
            case AcceptStep.Decline:
                if (QuestSteps.Decline()) Note($"quest {quest - 0x10000}: another quest offered, declined");
                waitUntil = now.AddSeconds(1);
                return;
            case AcceptStep.Ask:
                Note($"[!] quest {quest - 0x10000}: {d.Reason}");
                Wait(d.Reason ?? L($"\"{QuestName(quest)}\" couldn't be taken on. Take it on yourself, then press Resume."), now);
                return;
        }

        var start = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Quest>().GetRowOrDefault(quest);
        var npcId = start?.IssuerStart.RowId ?? 0;
        var npc = QuestTravel.GiverNpc(start?.IssuerLocation.ValueNullable?.Territory.RowId ?? 0, npcId);
        var action = QuestTravel.ActionAtGiver(npc);
        if (npc == null || action == GiverAction.Approach)
        {
            if (++giverTrips > MaxGiverTrips) { Wait(L($"Couldn't get to the giver of \"{QuestName(quest)}\". Go there yourself, then press Resume."), now); return; }
            ToTravel(now);
            return;
        }
        if (action == GiverAction.Dismount) { QuestSteps.GetOff(); waitUntil = now.AddSeconds(1.5); return; }
        if (Interact.Refusal(npc) is { } refused) { Wait(L($"The giver of \"{QuestName(quest)}\" couldn't be talked to ({refused}). Press Resume to try again."), now); return; }
        if (!Interact.TryStart(npc).HasValue) { waitUntil = now.AddSeconds(0.5); return; }
        accept.Talked();
        Note($"quest {quest - 0x10000}: talk to {npcId}, try {accept.Talks} of {QuestAccept.MaxTalks}");
        waitUntil = now.AddSeconds(1.5);
    }

    private void BeginPlay(DateTime now)
    {
        phase = Phase.Play;
        phaseUntil = now + PlayLimit;
        settleUntil = default;
        lastState = StepperState.Idle;
        // Every step the engine knows; cutscenes skipped, /say left to the player (another plugin started this run).
        stepper.Begin(quest, new StepOptions(PauseForCutscenes: false, LeaveOutSay: true, core.Config.Combat.ClassJob));
        Running(L("Playing the quest"));
    }

    private void TickPlay(DateTime now)
    {
        if (now < waitUntil) return;
        // Before the step engine: the quest's own question (a ride, "Travel to the Gold Saucer?") from whoever asks it.
        if (OwnQuestion(now)) return;
        stepper.Tick();
        if (stepper.TakeNotice() is { } notice) Echo.Print(notice);
        var current = stepper.State;
        if (current != lastState)
        {
            Note($"steps: {lastState} -> {current}, {stepper.Status}");
            lastState = current;
        }
        switch (current)
        {
            case StepperState.Working:
                if (stepper.Status.Length > 0 && stepper.Status != Status) Running(stepper.Status);
                settleUntil = default;
                return;
            case StepperState.Done or StepperState.WaitingForUser or StepperState.AtReport:
                // The quest reads complete at the top of the next frame; played this far without that, it's the player's.
                if (settleUntil == default) { settleUntil = now.AddSeconds(2); return; }
                if (now < settleUntil) return;
                Wait(L($"\"{QuestName(quest)}\" needs you here: {stepper.Problem ?? stepper.Status}. Provenance carries on once the quest moves on, or press Resume."), now);
                return;
            case StepperState.NeedsCraft or StepperState.NeedsGather:
                Wait(L($"\"{QuestName(quest)}\" wants an item crafted or gathered. Get it yourself, then press Resume."), now);
                return;
            default:
                Note($"[!] steps ended {current}: {stepper.Problem}");
                Wait(L($"\"{QuestName(quest)}\" couldn't go on: {stepper.Problem ?? L("the quest stopped")}. Play on yourself, then press Resume."), now);
                return;
        }
    }

    /// <summary>The quest is complete: its last question, cutscene and zone change play out, then the next quest.</summary>
    private void ToSettle(DateTime now)
    {
        stepper.Stop();
        travel.Cancel();
        accept = null;
        phase = Phase.Settle;
        settleUntil = now + SettleLimit;
        quietSince = default;
        skipMenu = default;
        var row = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Quest>().GetRowOrDefault(quest);
        handIn.Begin(row is { } q ? q.TargetEnd.RowId != 0 ? q.TargetEnd.RowId : q.IssuerStart.RowId : 0, TargetNpc());
        var done = L($"Finished \"{QuestName(quest)}\".");
        log.Add(done);
        Echo.Print(done);
        Note($"quest {quest - 0x10000} complete");
        Running(L("Finishing the quest"));
    }

    private void TickSettle(DateTime now)
    {
        handIn.Observe(TargetNpc());
        if (now >= settleUntil)
        {
            // Bounded even while the quest's question is up (a Yes that doesn't go through): then it's the player's.
            if (QuestSteps.Question() != null) Wait(L($"\"{QuestName(quest)}\" is complete, but its question is still open. Answer it yourself, then press Resume."), now);
            else phase = Phase.Next;
            return;
        }
        if (now < waitUntil) return;
        if (handIn.Ours && CutscenePrompt.Answer(ref skipMenu) is var step && step != SkipMenuStep.None)
        {
            if (step == SkipMenuStep.Click) Note($"quest {quest - 0x10000}: clicked Yes in its cutscene's skip menu");
            quietSince = default;
            waitUntil = now.AddSeconds(step == SkipMenuStep.Click ? 1 : 0.3);
            return;
        }
        if (handIn.Ours && OwnQuestion(now)) return;
        // Only the hand-in's own talk is clicked through: one the player started after it is theirs.
        if (handIn.Ours && Interact.IsOpen("Talk") && !Scene.Busy) { Interact.SkipTalk(); quietSince = default; waitUntil = now.AddSeconds(0.3); return; }
        if (GameBusy() || QuestSteps.Loading || QuestSteps.Question() != null || Interact.IsOpen("Talk")) { quietSince = default; return; }
        if (quietSince == default) { quietSince = now; return; }
        if (now - quietSince >= SettleQuiet) phase = Phase.Next;
    }

    /// <summary>
    /// Answers Yes to a question that is one of the current quest's own (its text sheet's question rows, the game's text), a
    /// few times at most per quest and never while the game has scene tasks; true while one is up, so nothing else acts.
    /// Any other question is left alone.
    /// </summary>
    private bool OwnQuestion(DateTime now)
    {
        if (QuestSteps.Question() is not { } question) return false;
        var asked = StepRules.Normal(question);
        if (asked.Length == 0 || !ownQuestions.Any(p => StepRules.Normal(p).Equals(asked, StringComparison.CurrentCultureIgnoreCase))) return false;
        if (Scene.Busy) { waitUntil = now.AddSeconds(0.3); return true; }
        if (yesAnswers >= MaxYes)
        {
            Wait(L($"\"{QuestName(quest)}\" kept asking its question. Answer it yourself, then press Resume."), now);
            return true;
        }
        // Only a click that went through counts: the button can be not ready yet while the window fades in.
        if (QuestSteps.Yes()) Note($"quest {quest - 0x10000}: answered Yes to its own question ({++yesAnswers} of {MaxYes})");
        waitUntil = now.AddSeconds(1);
        return true;
    }

    // ------------------------------------------------------------------ compact window

    public Page? Home => null;

    public CompactClaim Claim => new(Active, Holds: false, LastLoop: null, SetUp: false);

    private string Headline => requester.Length > 0 ? L($"Quests for {requester}") : L("Quests for another plugin");

    public CompactState State
    {
        get
        {
            var done = chain.Count(c => Completed(c.Row));
            var dot = state is QuestChainState.Waiting or QuestChainState.Failed ? Palette.Warn : Active ? Palette.Accent : Palette.TextMuted;
            float? fraction = Active && chain.Count > 0 ? Math.Clamp(done / (float)chain.Count, 0f, 1f) : null;
            var progress = !Active || chain.Count == 0 ? "" : L($"{done} of {chain.Count} quests done");
            return new(dot, Headline, Status, fraction, progress);
        }
    }

    public IReadOnlyList<FooterAction> Actions
    {
        get
        {
            if (!Active) return [];
            var stop = new FooterAction(L("Stop"), Ui.Kind.Secondary, FontAwesomeIcon.Stop, () => Services.Framework.RunOnFrameworkThread(() => Stop()));
            return phase == Phase.Waiting
                ? [stop, new FooterAction(L("Resume"), Ui.Kind.Primary, FontAwesomeIcon.Play, () => Services.Framework.RunOnFrameworkThread(() => Resume()))]
                : [stop];
        }
    }

    /// <summary>The quest under way with what the run is doing, the quests after it, and the run's log (also once it ended).</summary>
    public CompactDetails Details
    {
        get
        {
            var lines = RunFeed.Latest(log.Lines);
            if (!Active) return CompactDetails.Empty with { Glyph = FontAwesomeIcon.Scroll, Log = lines };
            CompactNow? now = quest != 0 ? new(QuestName(quest), Status) : null;
            var next = CompactText.First(chain.Where(c => c.Row != quest && !Completed(c.Row)).Select(c => new CompactStep(c.Name)), RunFeed.NextSteps);
            return new(FontAwesomeIcon.Scroll, now, next, lines, "");
        }
    }

    // ------------------------------------------------------------------ game data

    /// <summary>An event, a cast, a cutscene or scene tasks: nothing new is started.</summary>
    private static bool GameBusy() => Scene.Busy || QuestSteps.InCutscene || QuestSteps.Occupied;

    /// <summary>The game data id of the NPC or object the player targets (0: none, or a player, a minion…), for <see cref="HandInEvent"/>.</summary>
    private static uint TargetNpc() => Services.Targets.Target is { ObjectKind: ObjectKind.EventNpc or ObjectKind.EventObj } t ? t.BaseId : 0;

    /// <summary>The quest as the chain needs it (name, prerequisites with their join, level); null when the sheet has no such quest.</summary>
    private static ChainQuest? Read(uint row)
    {
        var sheet = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Quest>();
        if (sheet.GetRowOrDefault(row) is not { } q || q.Name.IsEmpty) return null;
        var rows = q.PreviousQuest.Where(p => p.RowId != 0).Select(p => p.RowId).ToList();
        var anyOne = q.PreviousQuestJoin == 2;
        // A gate the game keeps in its scripts, not the sheet (Open and Inviting after the Triple Triad Trial).
        if (rows.Count == 0 && QuestChainRequest.ExtraPrerequisites.TryGetValue(row, out var extra)) { rows = extra.ToList(); anyOne = false; }
        var previous = rows.Select(p => sheet.GetRowOrDefault(p) is { } pq
            ? new ChainPrerequisite(p, pq.Name.ExtractText(), ChainPrerequisite.MainScenarioSection(
                pq.JournalGenre.ValueNullable?.JournalCategory.ValueNullable?.JournalSection.RowId ?? uint.MaxValue))
            : new ChainPrerequisite(p, $"#{p - 0x10000}")).ToList();
        return new ChainQuest(row, q.Name.ExtractText(), previous, anyOne, q.ClassJobLevel.Count > 0 ? q.ClassJobLevel[0] : 0);
    }

    private static (uint Npc, uint Territory, Vector3 At)? Giver(uint questId)
    {
        var row = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Quest>().GetRowOrDefault(questId);
        if (row?.IssuerLocation.ValueNullable is not { } at || at.Territory.RowId == 0 || at.X == 0 && at.Y == 0 && at.Z == 0) return null;
        return (row.Value.IssuerStart.RowId, at.Territory.RowId, new Vector3(at.X, at.Y, at.Z));
    }

    /// <summary>The offer's title without the game's private-use glyphs, normalised as the quest names are.</summary>
    private static string Clean(string text) => StepRules.Normal(new string(text.Where(c => c is < '' or > '').ToArray()).Trim());

    private static bool Completed(uint row)
        => row != 0 && Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Quest>().GetRowOrDefault(row) is { } q && Services.Unlocks.IsQuestCompleted(q);

    private static string QuestName(uint row)
        => Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Quest>().GetRowOrDefault(row)?.Name.ExtractText() ?? "";

    private static string NpcName(uint npc)
    {
        var name = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.ENpcResident>().GetRowOrDefault(npc)?.Singular.ExtractText() ?? "";
        return name.Length == 0 ? L("the quest giver") : char.ToUpperInvariant(name[0]) + name[1..];
    }
}
