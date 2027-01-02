using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using ECommons.Automation.UIInput;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Enums;
using FFXIVClientStructs.FFXIV.Client.Game.Group;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using Provenance.Core.Game;
using Provenance.Core.Game.Quests;
using Provenance.Core.Logic.Duties;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Diadem.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Diadem.Game;

/// <summary>Aurvael in the Firmament, the current Diadem duty and the personal Leave button on its duty menu.</summary>
internal sealed unsafe class DiademAccess
{
    public const uint Territory = Logic.DiademNodes.CurrentTerritory;
    private const uint Duty = 753, Aurvael = 1031694;
    private const string EntranceText = "custom/006/CtsHwdSkyIsland_00636";
    private enum Step { Idle, Travel, Talk, Offer, Entering, Exit, Leaving, Done, Failed }
    private readonly Travel travel = new();
    private DiademArrival arrival = new();
    private Step step;
    private DateTime deadline, next;
    private bool spoke, requested, leaveClicked;
    private long registeredAt;
    private uint registeredJob;
    private DiademRegistration? registration;
    private int? loggedQueue;
    private string lastExitLog = "";
    private string? lastQuestion;
    private string questionShown = "";
    // The personal Leave button reads "Leave" (2508) or "Abandon Duty" (10064); its Yes/No reads 108, 109 or 2545.
    private static readonly Lazy<string[]> LeaveLabels = new(() => [DiademWindows.AddonText(2508), DiademWindows.AddonText(10064)]);
    private static readonly Lazy<string[]> LeaveQuestions =
        new(() => [DiademWindows.AddonText(108), DiademWindows.AddonText(109), DiademWindows.AddonText(2545)]);

    public static bool Inside => DiademWindows.Ready && Services.ClientState.TerritoryType == Territory;
    public bool Done => step is Step.Done or Step.Failed;
    public string Status { get; private set; } = "";
    public string? Failure { get; private set; }
    public bool SafetyStop { get; private set; }
    public bool Entering => step is Step.Offer or Step.Entering;

    private static bool Solo => GroupManager.Instance() is var group && group != null && group->MainGroup.MemberCount <= 1;

    public void StartEntry()
    {
        Reset();
        if (Inside) { Finish(L("In the Diadem")); return; }
        if (!DiademWindows.Ready) { Fail(L("Wait for your character to finish loading.")); return; }
        if (GameState.CurrentJob is not (16 or 17 or 18) || GameState.JobLevel(GameState.CurrentJob) < 10)
        { Fail(L("Equip a miner, botanist or fisher of level 10 or higher.")); return; }
        if (DiademWindows.InDuty || Queued())
        { Fail(L("Leave your current duty or queue before travelling to the Diadem.")); return; }
        if (!Solo) { Fail(L("Leave your party before registering for a solo Diadem expedition.")); return; }
        step = Step.Travel;
        deadline = DateTime.UtcNow.AddMinutes(7);
        // Firmament planevent, ENpcBase 1031694. Never load a zone layout from the running game.
        travel.GoTo("Aurvael", Travel.Firmament, new Vector2(-18.57948f, 139.0149f), 3f,
            () => DiademWindows.Npc(Aurvael)?.Position, -16f, variedEnd: true);
        Status = L("Travelling to Aurvael");
    }

    public void StartExit()
    {
        Reset();
        if (!Inside) { Fail(L("You must be in the Diadem to leave this expedition.")); return; }
        step = Step.Exit;
        deadline = DateTime.UtcNow.AddSeconds(35);
        Status = L("Leaving the Diadem");
    }

    private bool Leaving => step is Step.Exit or Step.Leaving;
    private uint Destination => Leaving ? Travel.Firmament : Territory;

    public void PauseArrival(DateTime now, uint territory) => arrival.Pause(now, deadline, territory == Destination);

    public void Tick(DateTime now, bool observeOnly)
    {
        if (step is Step.Idle or Step.Done or Step.Failed) return;
        if (!DiademWindows.Ready) return; // the owning run bounds unavailable frames
        var leaving = Leaving;
        var territory = Services.ClientState.TerritoryType;
        var seen = arrival.Seen;
        var crossing = arrival.Observe(now, deadline, (territory, GameState.AreaLoads.Sequence),
            Destination, observeOnly || QuestSteps.InCutscene || Scene.Busy, DiademWindows.InDuty);
        if (!seen && arrival.Seen)
            DebugLog.Write("diadem", $"[{step}] reached territory {territory}, load {GameState.AreaLoads.Sequence}, duty flag {DiademWindows.InDuty}, scene {Scene.Busy || QuestSteps.InCutscene}");
        if (crossing == DiademArrival.Result.Settling)
        {
            Status = leaving ? L("Returning to the Firmament") : L("Entering the Diadem");
            return;
        }
        if (crossing == DiademArrival.Result.Arrived)
        {
            Finish(leaving ? L("Returned to the Firmament") : L("In the Diadem"));
            return;
        }
        if (crossing == DiademArrival.Result.Changed) { Fail(L("Your character can no longer continue this expedition.")); return; }
        if (crossing == DiademArrival.Result.TimedOut)
        {
            if (step is Step.Exit or Step.Leaving)
                DebugLog.Write("diadem", $"[leave] timed out ({step}, Leave clicked: {leaveClicked}, loading: {!DiademWindows.Ready}, last: {lastExitLog})");
            Fail(L($"Timed out while {Status.TrimEnd('.').ToLowerInvariant()}."));
            return;
        }
        if (observeOnly)
        {
            // The player can accept the offer while a scene holds our click back.
            if (Entering && now >= next) TickOffer(now, observeOnly: true);
            return;
        }
        if (leaving)
        {
            if (!Inside) { Fail(L("The character left the Diadem for another area.")); return; }
            if (step == Step.Exit && now >= next) TickExit(now);
            return;
        }
        if (DiademWindows.InDuty && !(Entering && Services.ClientState.TerritoryType == Travel.Firmament))
        { Fail(L("A different duty started.")); return; }
        if (step == Step.Travel)
        {
            travel.Tick();
            Status = travel.Status;
            if (travel.Current == Travel.State.Failed) { Fail(travel.Failure ?? L("Could not reach Aurvael.")); return; }
            if (travel.Current == Travel.State.Arrived)
            {
                step = Step.Talk;
                Status = L("Registering with Aurvael");
                deadline = now.AddSeconds(75);
            }
            return;
        }
        if (now < next) return;
        if (step == Step.Talk) TickAurvael(now);
        else if (Entering) TickOffer(now, observeOnly: false);
    }

    private void TickAurvael(DateTime now)
    {
        if (!Solo) { Fail(L("Leave your party before registering for a solo Diadem expedition.")); return; }
        if (Queued())
        { Fail(L("Another duty queue started before Aurvael confirmed your registration.")); return; }
        if (!spoke)
        {
            if (DiademWindows.AnyDialogue || Scene.Busy || DiademWindows.Npc(Aurvael) is not { } npc) return;
            if (Interact.RefusalOnFoot(npc) is { } reason) { Fail(reason); return; }
            spoke = Interact.With(npc);
            next = now.AddSeconds(1);
            return;
        }
        if (Services.Targets.Target?.BaseId != Aurvael) return;
        if (requested && DiademWindows.Answer(DiademWindows.Script(EntranceText, 38)))
        {
            registeredAt = GameState.ServerTime();
            registeredJob = GameState.CurrentJob;
            registration = new DiademRegistration(Duty, registeredAt);
            loggedQueue = null;
            step = Step.Offer;
            deadline = now.AddMinutes(3);
            Status = L("Waiting to enter the Diadem");
        }
        else if (!requested && DiademWindows.Choose(DiademWindows.Script(EntranceText, 34))) requested = true;
        else if (!Interact.IsOpen("SelectYesno")) Interact.SkipTalk();
        next = now.AddMilliseconds(600);
    }

    // Aurvael's registration as Ocean's (0.52.2): the first queue after the Yes is ours and the Diadem's own pop decides;
    // the queue's entries, class job and entry time only matter for withdrawal (see DiademRegistration).
    private void TickOffer(DateTime now, bool observeOnly)
    {
        if (registration == null) return;
        var time = GameState.ServerTime();
        var finder = ContentsFinder.Instance();
        if (finder == null)
        {
            if (registration.Problem(DutyQueueState.Other, time) is { } problem) Fail(problem);
            return;
        }
        ref var queue = ref finder->QueueInfo;
        var state = DutyFinderQueue.State(queue.QueueState);
        uint? popped = 0;
        if (state == DutyQueueState.Ready && queue.PoppedQueueEntry.Id != 0)
            popped = queue.PoppedQueueEntry.ContentType == ContentsType.Regular ? queue.PoppedQueueEntry.Id : null;
        var outcome = registration.Problem(state, time, queue.EnteredQueueTimestamp, popped, queue.QueueReadyTimestamp);
        LogQueue(ref queue, outcome);
        if (outcome is { } reason) { Fail(reason); return; }
        if (step == Step.Offer && registration.Commenced) { AwaitDuty(now); return; } // the player was faster
        if (observeOnly || state != DutyQueueState.Ready || queue.PoppedQueueEntry.Id == 0 || Scene.Busy) return;
        var confirm = (AddonContentsFinderConfirm*)Interact.Ready("ContentsFinderConfirm");
        if (confirm == null || !Interact.ButtonReady(confirm->CommenceButton) ||
            !registration.ClaimClick(queue.PoppedQueueEntry.Id, queue.QueueReadyTimestamp, time)) return;
        AwaitDuty(now);
        new AddonMaster.ContentsFinderConfirm((nint)confirm).Commence();
    }

    private void AwaitDuty(DateTime now)
    {
        MoveIntent.Expect(50, "entering the Diadem");
        if (step != Step.Entering) deadline = now + DiademOrder.LoadLimit;
        step = Step.Entering;
        Status = L("Entering the Diadem");
    }

    // What the Duty Finder holds while the registration waits, once per change. Duty ids and times only.
    private void LogQueue(ref ContentsFinderQueueInfo queue, string? outcome)
    {
        var withdrawable = OwnsQueue(ref queue);
        var evidence = registration!.Evidence;
        var hash = new HashCode();
        hash.Add(queue.QueueState);
        foreach (var e in queue.QueuedEntries) { hash.Add(e.ContentType); hash.Add(e.Id); }
        hash.Add(queue.EnteredQueueTimestamp);
        hash.Add(queue.QueueReadyTimestamp);
        hash.Add(queue.QueuedContentRouletteId);
        hash.Add(queue.QueuedClassJobId);
        hash.Add(queue.PoppedQueueEntry.ContentType);
        hash.Add(queue.PoppedQueueEntry.Id);
        hash.Add(outcome);
        hash.Add(withdrawable);
        hash.Add(evidence);
        var key = hash.ToHashCode();
        if (loggedQueue == key) return;
        loggedQueue = key;
        var entries = string.Join(" ", queue.QueuedEntries.ToArray().Where(e => e.Id != 0).Select(e => $"{e.ContentType}:{e.Id}"));
        DebugLog.Write("diadem", $"duty finder {queue.QueueState}: entries [{entries}], expected Regular:{Duty}, "
            + $"entered {Since(queue.EnteredQueueTimestamp)}, ready {Since(queue.QueueReadyTimestamp)}, roulette {queue.QueuedContentRouletteId}, "
            + $"class job {queue.QueuedClassJobId} (registered {registeredJob}), popped {queue.PoppedQueueEntry.ContentType}:{queue.PoppedQueueEntry.Id}, "
            + $"{evidence}, owned for withdrawal {withdrawable}" + (outcome == null ? "" : "; the entry stops on this reading"));
        string Since(int stamp) => stamp > 0 ? $"{stamp - registeredAt:+0;-0} s from the Yes" : $"{stamp}";
    }

    private void TickExit(DateTime now)
    {
        var menu = leaveClicked ? null : Interact.Ready("ContentsFinderMenu");
        bool shown = false, ready = false;
        var label = menu == null ? null : DiademWindows.ButtonLabel(menu, 8, out shown, out ready);
        var question = DiademWindows.Question();
        var decision = DiademExit.Next(leaveClicked, DiademWindows.AnyDialogue, Scene.Busy, menu != null, label, shown, ready,
            LeaveLabels.Value, question, LeaveQuestions.Value);
        switch (decision.Step)
        {
            case DiademExit.Step.Wait:
                ExitLog(leaveClicked && question != null ? $"{decision.Reason}: {Shown(question)}" : decision.Reason);
                return;
            case DiademExit.Step.AnswerYes:
                // A whitelisted question is the game's own text, never a player's name.
                if (!DiademWindows.Yes()) return;
                ExitLog($"answered Yes to '{question}'");
                MoveIntent.Expect(50, "returning from the Diadem");
                step = Step.Leaving;
                deadline = now + DiademOrder.LoadLimit;
                return;
            case DiademExit.Step.Open:
                var module = AgentModule.Instance();
                var agent = module == null ? null : module->GetAgentByInternalId(AgentId.ContentsFinderMenu);
                if (agent != null) agent->Show();
                ExitLog(agent != null ? "opening the Duty Menu" : "the Duty Menu agent is missing");
                next = now.AddSeconds(2);
                return;
            case DiademExit.Step.ClickLeave:
                // ui/uld/ContentsFinderMenu.uld: Functions radio 3, personal Leave 8, Vote Abandon 11. The label was checked this frame.
                if (DiademWindows.Click(menu!, 8))
                {
                    leaveClicked = true;
                    ExitLog($"clicked the Leave button '{label}'");
                }
                else ExitLog("the Leave button did not take the click");
                break;
            case DiademExit.Step.ChooseFunctions:
                // A button label is the game's own text.
                var line = label == null ? decision.Reason : $"{decision.Reason}: '{label}'";
                if (!DiademWindows.Click(menu!, 3, 10062, radio: true)) line += "; the Functions tab is not ready or relabelled";
                ExitLog(line);
                break;
        }
        next = now.AddMilliseconds(700);
    }

    private void ExitLog(string line)
    {
        if (line == lastExitLog) return;
        lastExitLog = line;
        DebugLog.Write("diadem", $"[leave] {line}");
    }

    // An unlisted Yes/No may carry a player's name (an invite, a raise): log only its Addon row, or its length.
    private string Shown(string question)
    {
        if (question != lastQuestion)
        {
            lastQuestion = question;
            questionShown = DiademWindows.AddonRowOf(question) is { } row ? $"Addon {row}" : $"{MenuText.Plain(question).Length} chars";
        }
        return questionShown;
    }

    private void Reset()
    {
        Stop();
        arrival = new();
        spoke = requested = leaveClicked = false;
        lastExitLog = "";
        lastQuestion = null;
        registeredAt = 0;
        registeredJob = 0;
        registration = null;
        loggedQueue = null;
        next = default;
        Failure = null;
        SafetyStop = false;
    }

    private static bool Queued() => DutyFinderQueue.Active();

    // Withdrawal only: the registration's proof plus the queue naming the Diadem alone, for the class that registered.
    private bool OwnsQueue(ref ContentsFinderQueueInfo queue)
        => registration?.OwnsQueuedDuty(Solo ? DutyFinderQueue.OnlyQueuedDuty(ref queue, registeredJob) : null, queue.EnteredQueueTimestamp) == true;

    public string? Stop()
    {
        if (step == Step.Travel) travel.Cancel();
        if (step == Step.Talk) Interact.StopApproach();
        string? status = null;
        // A handed-off offer already told the player it's theirs (as Ocean's).
        if (Entering && !arrival.Seen && registration?.HandedOff != true)
        {
            var f = DiademWindows.Ready ? ContentsFinder.Instance() : null;
            if (f != null && !Scene.Busy && f->QueueInfo.QueueState is ContentsFinderQueueState.Queued or ContentsFinderQueueState.Pending
                && OwnsQueue(ref f->QueueInfo)) f->QueueInfo.CancelQueue();
            else if (f == null || f->QueueInfo.QueueState != ContentsFinderQueueState.None || registration?.AwaitingQueue(GameState.ServerTime()) != false)
                status = L("Check your Diadem registration in the Duty Finder.");
        }
        registration = null;
        step = Step.Idle;
        return status;
    }

    private void Finish(string message) { step = Step.Done; Status = message; }
    private void Fail(string message)
    {
        SafetyStop = !DiademWindows.Ready || step is Step.Exit or Step.Leaving || DiademWindows.AnyDialogue || Queued() || DiademWindows.InDuty;
        var queue = Stop();
        SafetyStop |= queue != null;
        step = Step.Failed;
        Status = Failure = queue == null ? message : $"{message} {queue}";
    }
}

internal static unsafe class DiademWindows
{
    public static bool CharacterLoaded => Services.Framework.IsInFrameworkUpdateThread && Services.ClientState.IsLoggedIn
        && Services.PlayerState.IsLoaded && !Services.Condition[ConditionFlag.LoggingOut];
    public static bool Ready => CharacterLoaded && Services.Objects.LocalPlayer != null
        && !Services.Condition[ConditionFlag.BetweenAreas] && !Services.Condition[ConditionFlag.BetweenAreas51];
    public static bool InDuty => Services.Condition[ConditionFlag.BoundByDuty] || Services.Condition[ConditionFlag.BoundByDuty56]
        || Services.Condition[ConditionFlag.BoundByDuty95];
    public static bool AnyDialogue => Interact.IsOpen("Talk") || Interact.IsOpen("SelectString") ||
        Interact.IsOpen("SelectIconString") || Interact.IsOpen("SelectYesno");
    public static IGameObject? Npc(uint id) => Interact.Nearest(ObjectKind.EventNpc, baseId => baseId == id);
    public static string AddonText(uint id) => Services.Data.GetExcelSheet<Addon>().GetRowOrDefault(id)?.Text.ExtractText() ?? "";
    public static string Script(string sheet, uint id)
        => Services.Data.GetExcelSheet<RawRow>(name: sheet).GetRowOrDefault(id)?.ReadStringColumn(1).ExtractText() ?? "";

    public static bool Choose(params string[] labels)
    {
        if (Scene.Busy || Interact.Menu() is not { Count: > 0 } menu) return false;
        var matches = menu.Where(e => labels.Any(label => MenuText.Same(e.Text, label))).ToArray();
        if (matches.Length != 1) return false;
        matches[0].Select();
        return true;
    }

    public static bool Answer(params string[] allowed)
        => Question() is { } question && allowed.Any(a => MenuText.Same(question, a)) && Yes();

    /// <summary>The question of a ready Yes/No window whose Yes button is ready, or null.</summary>
    public static string? Question()
    {
        var dialog = (AddonSelectYesno*)Interact.Ready("SelectYesno");
        if (dialog == null || dialog->AtkValues == null || dialog->AtkValuesCount == 0 ||
            dialog->AtkValues[0].Type is not (AtkValueType.String or AtkValueType.ManagedString or AtkValueType.ConstString) ||
            dialog->AtkValues[0].String.Value == null || !Interact.ButtonReady(dialog->YesButton)) return null;
        return new AddonMaster.SelectYesno((nint)dialog).Text;
    }

    /// <summary>Clicks Yes on the ready Yes/No window (call only after <see cref="Question"/> matched this frame).</summary>
    public static bool Yes()
    {
        var dialog = (AddonSelectYesno*)Interact.Ready("SelectYesno");
        return dialog != null && Interact.ButtonReady(dialog->YesButton) && Interact.Yes((AtkUnitBase*)dialog, respectDisabled: true);
    }

    // Every Addon text as compared, to its first row; built once, on the first unlisted Yes/No that needs a name.
    private static readonly Lazy<Dictionary<string, uint>> AddonRows = new(() =>
    {
        var rows = new Dictionary<string, uint>();
        foreach (var row in Services.Data.GetExcelSheet<Addon>())
        {
            try
            {
                if (MenuText.Plain(row.Text.ExtractText()) is { Length: > 0 } text) rows.TryAdd(text, row.RowId);
            }
            catch (Exception)
            {
                // A row that can't be read just isn't named in the log.
            }
        }
        return rows;
    });

    /// <summary>The Addon row whose text reads as this text, or null.</summary>
    public static uint? AddonRowOf(string text) => AddonRows.Value.TryGetValue(MenuText.Plain(text), out var row) ? row : null;

    /// <summary>The label of a button node, or null when the node is no button or has no label; whether it is visible and ready to click.</summary>
    public static string? ButtonLabel(AtkUnitBase* window, uint nodeId, out bool visible, out bool ready)
    {
        var node = window->GetNodeById(nodeId);
        var button = node == null ? null : node->GetAsAtkComponentButton();
        visible = button != null && Shown(node);
        ready = Interact.ButtonReady(button);
        return button == null || button->ButtonTextNode == null ? null : button->ButtonTextNode->NodeText.ToString();
    }

    // Visible only when the node and every parent up to the window are: a tab can hide its contents by their container.
    private static bool Shown(AtkResNode* node)
    {
        if (node == null) return false;
        for (var depth = 0; node != null && depth < 64; node = node->ParentNode, depth++)
            if (!node->IsVisible()) return false;
        return true;
    }

    public static bool Click(AtkUnitBase* window, uint nodeId, uint label = 0, bool radio = false)
    {
        var node = window->GetNodeById(nodeId);
        if (node == null) return false;
        var button = radio ? (AtkComponentButton*)node->GetAsAtkComponentRadioButton() : node->GetAsAtkComponentButton();
        if (!Interact.ButtonReady(button)) return false;
        if (label != 0 && (button->ButtonTextNode == null || !MenuText.Same(button->ButtonTextNode->NodeText.ToString(), AddonText(label)))) return false;
        button->ClickAddonButton(window);
        return true;
    }
}
