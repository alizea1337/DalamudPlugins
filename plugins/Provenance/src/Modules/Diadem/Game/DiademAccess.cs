using System;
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
using Provenance.Core.Logic.Nav.Links;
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
    private Step step;
    private DateTime deadline, next;
    private bool spoke, requested, leaveClicked;
    private long registeredAt;
    private int enteredAt, clicks;
    private uint registeredJob;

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

    public void Tick()
    {
        if (step is Step.Idle or Step.Done or Step.Failed) return;
        var now = DateTime.UtcNow;
        if (now >= deadline) { Fail(L($"Timed out while {Status.TrimEnd('.').ToLowerInvariant()}.")); return; }
        if (!DiademWindows.Ready) return;
        if (step is Step.Exit or Step.Leaving)
        {
            if (!Inside)
            {
                if (Services.ClientState.TerritoryType == Travel.Firmament) Finish(L("Returned to the Firmament"));
                else Fail(L("The character left the Diadem for another area."));
                return;
            }
            if (step == Step.Exit && now >= next) TickExit(now);
            return;
        }
        if (Inside) { Finish(L("In the Diadem")); return; }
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
        else if (Entering) TickOffer(now);
    }

    private void TickAurvael(DateTime now)
    {
        if (!Solo) { Fail(L("Leave your party before registering for a solo Diadem expedition.")); return; }
        if (Queued())
        { Fail(L("Another duty queue started before Aurvael confirmed your registration.")); return; }
        if (!spoke)
        {
            if (DiademWindows.AnyDialogue || Scene.Busy || DiademWindows.Npc(Aurvael) is not { } npc) return;
            if (Interact.Refusal(npc) is { } reason) { Fail(reason); return; }
            spoke = Interact.With(npc);
            next = now.AddSeconds(1);
            return;
        }
        if (Services.Targets.Target?.BaseId != Aurvael) return;
        if (requested && DiademWindows.Answer(DiademWindows.Script(EntranceText, 38)))
        {
            registeredAt = GameState.ServerTime();
            registeredJob = GameState.CurrentJob;
            step = Step.Offer;
            deadline = now.AddMinutes(3);
            Status = L("Waiting to enter the Diadem");
        }
        else if (!requested && DiademWindows.Choose(DiademWindows.Script(EntranceText, 34))) requested = true;
        else if (!Interact.IsOpen("SelectYesno")) Interact.SkipTalk();
        next = now.AddMilliseconds(600);
    }

    private void TickOffer(DateTime now)
    {
        var finder = ContentsFinder.Instance();
        if (finder == null) return;
        if (finder->QueueInfo.QueueState is ContentsFinderQueueState.Queued or ContentsFinderQueueState.Pending)
        {
            OwnsQueue(ref finder->QueueInfo);
            return;
        }
        if (finder->QueueInfo.QueueState != ContentsFinderQueueState.Ready || clicks >= 2) return;
        var entry = finder->QueueInfo.PoppedQueueEntry;
        if (entry.Id == 0) return;
        if (entry.ContentType != ContentsType.Regular || entry.Id != Duty)
        { Fail(L("A different duty is ready. Check the Duty Finder window.")); return; }
        var confirm = (AddonContentsFinderConfirm*)Interact.Ready("ContentsFinderConfirm");
        if (confirm == null || !Interact.ButtonReady(confirm->CommenceButton)) return;
        MoveIntent.Expect(50, "entering the Diadem");
        new AddonMaster.ContentsFinderConfirm((nint)confirm).Commence();
        clicks++;
        next = now.AddSeconds(4);
        if (step != Step.Entering) deadline = now.AddSeconds(75);
        step = Step.Entering;
        Status = L("Entering the Diadem");
    }

    private void TickExit(DateTime now)
    {
        if (leaveClicked)
        {
            if (DiademWindows.Answer(DiademWindows.AddonText(108), DiademWindows.AddonText(109)))
            {
                MoveIntent.Expect(50, "returning from the Diadem");
                step = Step.Leaving;
                deadline = now.AddSeconds(75);
            }
            return;
        }
        if (DiademWindows.AnyDialogue || Scene.Busy) return;
        var menu = Interact.Ready("ContentsFinderMenu");
        if (menu == null)
        {
            var module = AgentModule.Instance();
            var agent = module == null ? null : module->GetAgentByInternalId(AgentId.ContentsFinderMenu);
            if (agent != null) agent->Show();
            next = now.AddSeconds(2);
            return;
        }
        // ui/uld/ContentsFinderMenu.uld: Functions radio 3, personal Leave 8 (Addon 2508), Vote Abandon 11.
        if (DiademWindows.Click(menu, 8, 2508)) leaveClicked = true;
        else DiademWindows.Click(menu, 3, 10062, radio: true);
        next = now.AddMilliseconds(700);
    }

    private void Reset()
    {
        Stop();
        spoke = requested = leaveClicked = false;
        registeredAt = enteredAt = clicks = 0;
        registeredJob = 0;
        next = default;
        Failure = null;
        SafetyStop = false;
    }

    private static bool Queued() => Services.Condition[ConditionFlag.InDutyQueue] || Interact.IsOpen("ContentsFinderConfirm") ||
        ContentsFinder.Instance() is var f && f != null && f->QueueInfo.QueueState is ContentsFinderQueueState.Pending or ContentsFinderQueueState.Queued
            or ContentsFinderQueueState.Ready or ContentsFinderQueueState.Accepted;

    private bool OwnsQueue(ref ContentsFinderQueueInfo queue)
    {
        if (registeredAt == 0 || !Solo || queue.QueuedContentRouletteId != 0 || queue.QueuedClassJobId != registeredJob ||
            queue.EnteredQueueTimestamp < registeredAt - 1 || queue.EnteredQueueTimestamp > registeredAt + 12) return false;
        var matches = 0;
        foreach (var e in queue.QueuedEntries)
        {
            if (e.Id == 0) continue;
            if (e.Id != Duty || e.ContentType != ContentsType.Regular) return false;
            matches++;
        }
        if (matches != 1) return false;
        if (enteredAt == 0) enteredAt = queue.EnteredQueueTimestamp;
        return enteredAt == queue.EnteredQueueTimestamp;
    }

    public string? Stop()
    {
        if (step == Step.Travel) travel.Cancel();
        string? status = null;
        if (Entering)
        {
            var f = DiademWindows.Ready ? ContentsFinder.Instance() : null;
            if (f != null && !Scene.Busy && f->QueueInfo.QueueState is ContentsFinderQueueState.Queued or ContentsFinderQueueState.Pending
                && OwnsQueue(ref f->QueueInfo)) f->QueueInfo.CancelQueue();
            else if (f == null || f->QueueInfo.QueueState != ContentsFinderQueueState.None || GameState.ServerTime() <= registeredAt + 12)
                status = L("Check your Diadem registration in the Duty Finder.");
        }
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
    public static bool Ready => Services.Framework.IsInFrameworkUpdateThread && Services.ClientState.IsLoggedIn
        && Services.PlayerState.IsLoaded && Services.Objects.LocalPlayer != null && !Services.Condition[ConditionFlag.LoggingOut]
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
    {
        var dialog = (AddonSelectYesno*)Interact.Ready("SelectYesno");
        if (dialog == null || dialog->AtkValues == null || dialog->AtkValuesCount == 0 ||
            dialog->AtkValues[0].Type is not (AtkValueType.String or AtkValueType.ManagedString or AtkValueType.ConstString) ||
            dialog->AtkValues[0].String.Value == null || !Interact.ButtonReady(dialog->YesButton)) return false;
        var question = new AddonMaster.SelectYesno((nint)dialog).Text;
        return allowed.Any(a => MenuText.Same(question, a)) && Interact.Yes((AtkUnitBase*)dialog, respectDisabled: true);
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
