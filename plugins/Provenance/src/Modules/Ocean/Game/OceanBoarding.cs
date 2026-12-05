using System;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.Text.Evaluator;
using ECommons;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Enums;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Group;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Modules.Ocean.Logic;

namespace Provenance.Modules.Ocean.Game;

/// <summary>Travels to Dryskthota, registers for one sailing, then accepts that voyage's Duty Finder offer.</summary>
internal sealed unsafe class OceanBoarding
{
    // The registrar's ENpcBase, her Level row in Limsa Lominsa Lower Decks, and "All the Fish in the Sea".
    private const uint Registrar = 1005421, RegistrarLevel = 8267820, UnlockQuest = 69379;
    private const string RegistrarText = "custom/006/CtsIkdEntrance_00663";

    private enum Step { Idle, Travel, AtDocks, Register, Queue, Boarding, Aboard, Failed }
    private readonly Travel travel = new();
    private Step step;
    private DateTimeOffset opens, deadline, nextClick, confirmedAt;
    private DateTimeOffset QueueExpectedBy => confirmedAt.AddSeconds(12);
    private OceanRegistration? registration;
    private uint routeId;
    private bool spoke, sawQueue;

    public string Status { get; private set; } = "";
    public string? Failure { get; private set; }
    public bool Boarded => step == Step.Aboard;

    public static DateTimeOffset NextRegistration(DateTimeOffset now) => OceanDepartures.NextRegistration(now);

    public static bool RouteUnlocked(OceanRoute? route)
        => OceanDuty.CharacterReady && route is { Id: > 0 } && QuestManager.IsQuestComplete(UnlockQuest)
           && (route.UnlockQuest == 0 || QuestManager.IsQuestComplete(route.UnlockQuest));

    public void Start(OceanRoute? route, DateTimeOffset registrationOpens)
    {
        Stop();
        Failure = null;
        Status = "";
        if (!OceanDuty.CharacterReady) { Fail("Wait for your character to finish loading."); return; }
        if (GameState.CurrentJob != FishAccess.Fisher) { Fail("Change to Fisher before registering."); return; }
        if (AlreadyQueued()) { Fail("Leave your current duty queue before registering for a voyage."); return; }
        var groups = GroupManager.Instance();
        if (groups != null && groups->MainGroup.MemberCount > 1
            && !groups->MainGroup.IsEntityIdPartyLeader(Services.Objects.LocalPlayer!.EntityId))
        { Fail("The party leader must register with Dryskthota."); return; }

        opens = registrationOpens;
        var now = DateTimeOffset.FromUnixTimeSeconds(GameState.ServerTime());
        if (now >= opens.AddMinutes(15)) { Fail("Registration closed for this sailing."); return; }
        if (route == null || route.Name.Length == 0 || route.DutyId == 0) { Fail("The sailing has no destination in the game data."); return; }
        if (!RouteUnlocked(route)) { Fail("This voyage is locked. Check the route with Dryskthota."); return; }
        routeId = route.Id;

        // Rows 9–11 evaluate the actual IKDRoute destination, and row 11 also the actual prerequisite quest.
        var text = Services.Data.GetExcelSheet<RawRow>(name: RegistrarText);
        var register = Text(4);
        var destination = Text(9);
        var question = Text(10);
        if (register.Length == 0 || destination.Length == 0 || question.Length == 0)
        { Fail("The registration dialogue could not be read."); return; }
        registration = new(register, destination, question, route.UnlockQuest == 0 ? "" : Text(11), route.DutyId);
        string Text(uint id)
        {
            if (text.GetRowOrDefault(id) is not { } row) return "";
            SeStringParameter[] parameters = [new(routeId), new(route.UnlockQuest)];
            return GenericHelpers.GetText(Services.SeStrings.Evaluate(row.ReadStringColumn(1), parameters));
        }

        if (Services.Data.GetExcelSheet<Level>().GetRowOrDefault(RegistrarLevel) is not { } place
            || place.Object.RowId != Registrar || place.Territory.RowId == 0)
        { Fail("Dryskthota's position could not be read."); return; }
        spoke = sawQueue = false;
        nextClick = default;
        step = Step.Travel;
        deadline = now.AddMinutes(7);
        travel.GoTo("Dryskthota", place.Territory.RowId, new Vector2(place.X, place.Z), 3f, () => FindRegistrar()?.Position, place.Y);
        Status = "Travelling to Dryskthota";
    }

    public void Tick()
    {
        if (step is Step.Idle or Step.Aboard or Step.Failed || !OceanDuty.CharacterReady) return;
        var now = DateTimeOffset.FromUnixTimeSeconds(GameState.ServerTime());
        if (OceanDuty.Read() is { } ship)
        {
            if (ship.RouteId == 0) return;
            if (ship.RouteId != routeId) { Fail("A different voyage started."); return; }
            step = Step.Aboard;
            Status = "Aboard the Endeavor";
            return;
        }
        if (step is Step.Queue or Step.Boarding) { TickQueue(now); return; }
        if (now >= opens.AddMinutes(15)) { Fail("Registration closed before you boarded."); return; }
        if (AlreadyQueued()) { Fail("Another duty queue started before registration finished."); return; }
        switch (step)
        {
            case Step.Travel:
                if (now >= deadline) { Fail("Could not reach Dryskthota in time."); return; }
                travel.Tick();
                Status = travel.Status;
                if (travel.Current == Travel.State.Failed) { Fail(travel.Failure ?? "Could not reach Dryskthota."); return; }
                if (travel.Current == Travel.State.Arrived) step = Step.AtDocks;
                break;
            case Step.AtDocks:
                if (now < opens) { Status = $"Waiting for registration at {opens.ToLocalTime():HH:mm}"; return; }
                step = Step.Register;
                deadline = now.AddSeconds(35);
                Status = "Registering with Dryskthota";
                break;
            case Step.Register:
                if (now >= deadline) { Fail("Dryskthota did not confirm the selected sailing in time."); return; }
                if (now >= nextClick) TickRegistrar(now);
                break;
        }
    }

    private static IGameObject? FindRegistrar() => Interact.Nearest(ObjectKind.EventNpc, id => id == Registrar);

    private void TickRegistrar(DateTimeOffset now)
    {
        if (registration == null) return;
        var npc = FindRegistrar();
        if (npc == null || Interact.Distance(npc) > 6f) return;
        if (!spoke)
        {
            if (Scene.Busy || Interact.IsOpen("Talk") || Interact.IsOpen("SelectString") ||
                Interact.IsOpen("SelectIconString") || Interact.IsOpen("SelectYesno")) return;
            if (Interact.Refusal(npc) is { } reason) { Fail(reason); return; }
            spoke = Interact.With(npc);
            nextClick = now.AddSeconds(1);
            return;
        }
        if (Services.Targets.Target?.BaseId != Registrar) return;

        if (Interact.Ready("SelectYesno") is var dialog && dialog != null)
        {
            if (dialog->AtkValues == null || dialog->AtkValuesCount == 0
                || dialog->AtkValues[0].Type is not (AtkValueType.String or AtkValueType.ManagedString or AtkValueType.ConstString)
                || dialog->AtkValues[0].String.Value == null) return;
            var shown = new AddonMaster.SelectYesno((nint)dialog).Text;
            if (registration.TryConfirm(shown, () => Interact.ButtonReady(((AddonSelectYesno*)dialog)->YesButton)
                    && Interact.Yes(dialog, respectDisabled: true)))
            {
                step = Step.Queue;
                Status = "Waiting to board the Endeavor";
                confirmedAt = now;
                // At the fifteen-minute cutoff the game matches the remaining crew, even on a partly filled boat.
                deadline = opens.AddMinutes(17);
            }
            return;
        }
        if (Interact.SkipTalk()) { nextClick = now.AddSeconds(1); return; }
        if (Scene.Busy || Interact.Menu() is not { Count: > 0 } menu) return;
        if (registration.TrySelect(menu.Select(x => x.Text).ToArray(), index => menu[index].Select()))
            nextClick = now.AddSeconds(1);
    }

    private void TickQueue(DateTimeOffset now)
    {
        if (now >= deadline) { Fail("The duty did not begin before the boarding time limit."); return; }
        var finder = ContentsFinder.Instance();
        if (finder == null || registration == null) return;
        ref var queue = ref finder->QueueInfo;
        switch (queue.QueueState)
        {
            case ContentsFinderQueueState.None:
                if (step != Step.Boarding && (sawQueue || now >= QueueExpectedBy))
                    Fail(registration.QueueEndedReason);
                return;
            case ContentsFinderQueueState.Pending:
            case ContentsFinderQueueState.Queued:
                // The game can put us back in the same queue if another player misses the duty confirmation.
                sawQueue = true;
                if (!OwnedQueue(ref queue))
                {
                    Status = "Waiting to verify the voyage registration";
                    return;
                }
                step = Step.Queue;
                deadline = opens.AddMinutes(17);
                Status = "Waiting to board the Endeavor";
                return;
            case ContentsFinderQueueState.Ready:
                var entry = queue.PoppedQueueEntry;
                if (entry.Id == 0) return;
                if (entry.ContentType != ContentsType.Regular || !registration.MatchesDuty(entry.Id))
                { Fail("A different duty is ready. Check the Duty Finder window."); return; }
                var queuedDuty = QueuedDuty(ref queue, ready: true);
                if (registration.OfferProblem(entry.Id, confirmedAt.ToUnixTimeSeconds(), queue.EnteredQueueTimestamp,
                        queuedDuty == 0 || queuedDuty == entry.Id) is { } problem)
                {
                    // Stop tracking before cleanup so the player's offer remains theirs.
                    registration = null;
                    Fail(problem);
                    return;
                }
                var confirm = (AddonContentsFinderConfirm*)Interact.Ready("ContentsFinderConfirm");
                if (confirm == null || !Interact.ButtonReady(confirm->CommenceButton) ||
                    !registration.ClaimClick(entry.Id, confirmedAt.ToUnixTimeSeconds(), queue.EnteredQueueTimestamp,
                        queue.QueueReadyTimestamp, now.ToUnixTimeSeconds())) return;
                MoveIntent.Expect(50, "boarding the Endeavor");
                new AddonMaster.ContentsFinderConfirm((nint)confirm).Commence();
                if (step != Step.Boarding) deadline = now.AddSeconds(75);
                step = Step.Boarding;
                Status = "Boarding the Endeavor";
                return;
        }
    }

    private static bool AlreadyQueued()
    {
        var finder = ContentsFinder.Instance();
        return Services.Condition[ConditionFlag.InDutyQueue] || Interact.IsOpen("ContentsFinderConfirm")
            || finder != null && finder->QueueInfo.QueueState is ContentsFinderQueueState.Pending
                or ContentsFinderQueueState.Queued or ContentsFinderQueueState.Ready or ContentsFinderQueueState.Accepted;
    }

    private bool OwnedQueue(ref ContentsFinderQueueInfo queue)
        => registration?.OwnsQueuedDuty(QueuedDuty(ref queue, ready: false) ?? 0, confirmedAt.ToUnixTimeSeconds(),
            queue.EnteredQueueTimestamp) == true;

    // Zero entries can be normal for an immediate pop. An incompatible queue is never ours.
    private static uint? QueuedDuty(ref ContentsFinderQueueInfo queue, bool ready)
    {
        if (queue.QueuedContentRouletteId != 0) return null;
        if (queue.QueuedClassJobId != FishAccess.Fisher && !(ready && queue.QueuedClassJobId == 0)) return null;
        uint onlyDuty = 0;
        foreach (var e in queue.QueuedEntries)
        {
            if (e.Id == 0) continue;
            if (onlyDuty != 0 || e.ContentType != ContentsType.Regular) return null;
            onlyDuty = e.Id;
        }
        return onlyDuty;
    }

    public string? Stop()
    {
        if (step == Step.Travel) travel.Cancel();
        string? status = null;
        if (step is Step.Queue or Step.Boarding && registration?.Confirmed == true)
        {
            var finder = OceanDuty.CharacterReady ? ContentsFinder.Instance() : null;
            if (finder != null && !Scene.Busy && finder->QueueInfo.QueueState is ContentsFinderQueueState.Pending or ContentsFinderQueueState.Queued &&
                OwnedQueue(ref finder->QueueInfo))
                finder->QueueInfo.CancelQueue();
            else if (finder == null || finder->QueueInfo.QueueState != ContentsFinderQueueState.None ||
                !sawQueue && GameState.ServerTime() < QueueExpectedBy.ToUnixTimeSeconds())
                status = "Check your voyage registration in the Duty Finder.";
        }
        registration = null;
        step = Step.Idle;
        return status;
    }

    private void Fail(string reason)
    {
        var queue = Stop();
        step = Step.Failed;
        Failure = Status = queue == null ? reason : $"{reason} {queue}";
    }
}
