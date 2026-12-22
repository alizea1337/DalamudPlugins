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
using Provenance.Core.Logic.Duties;
using Provenance.Modules.Ocean.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Ocean.Game;

/// <summary>Travels to Dryskthota, registers for one sailing, then accepts that voyage's Duty Finder offer.</summary>
internal sealed unsafe class OceanBoarding
{
    // The registrar's ENpcBase, her Level row in Limsa Lominsa Lower Decks, and "All the Fish in the Sea".
    private const uint Registrar = 1005421, RegistrarLevel = 8267820, UnlockQuest = 69379;
    private const string RegistrarText = "custom/006/CtsIkdEntrance_00663";

    private enum Step { Idle, Travel, AtDocks, Register, Queue, Aboard, Failed }
    private readonly Travel travel = new();
    private Step step;
    private DateTimeOffset opens, deadline, nextClick, confirmedAt;
    private OceanRegistration? registration;
    private uint routeId;
    private bool spoke;
    /// <summary>Where Dryskthota stands, for the trip to her and the way back when the player walked off meanwhile.</summary>
    private uint registrarZone;
    private Vector3 registrarAt;
    private int tripsBack;
    private const int MaxTripsBack = 2;
    private int? loggedQueue;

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
        if (!OceanDuty.CharacterReady) { Fail(L("Wait for your character to finish loading.")); return; }
        if (GameState.CurrentJob != FishAccess.Fisher) { Fail(L("Change to Fisher before registering.")); return; }
        if (AlreadyQueued()) { Fail(L("Leave your current duty queue before registering for a voyage.")); return; }
        var groups = GroupManager.Instance();
        if (groups != null && groups->MainGroup.MemberCount > 1
            && !groups->MainGroup.IsEntityIdPartyLeader(Services.Objects.LocalPlayer!.EntityId))
        { Fail(L("The party leader must register with Dryskthota.")); return; }

        opens = registrationOpens;
        var now = DateTimeOffset.FromUnixTimeSeconds(GameState.ServerTime());
        if (now >= opens.AddMinutes(15)) { Fail(L("Registration closed for this sailing.")); return; }
        if (route == null || route.Name.Length == 0 || route.DutyId == 0) { Fail(L("The sailing has no destination in the game data.")); return; }
        if (!RouteUnlocked(route)) { Fail(L("This voyage is locked. Check the route with Dryskthota.")); return; }
        routeId = route.Id;

        // Rows 9–11 evaluate the actual IKDRoute destination, and row 11 also the actual prerequisite quest.
        var text = Services.Data.GetExcelSheet<RawRow>(name: RegistrarText);
        var register = Text(4);
        var destination = Text(9);
        var question = Text(10);
        if (register.Length == 0 || destination.Length == 0 || question.Length == 0)
        { Fail(L("The registration dialogue could not be read.")); return; }
        registration = new(register, destination, question, route.UnlockQuest == 0 ? "" : Text(11), route.DutyId);
        string Text(uint id)
        {
            if (text.GetRowOrDefault(id) is not { } row) return "";
            SeStringParameter[] parameters = [new(routeId), new(route.UnlockQuest)];
            return GenericHelpers.GetText(Services.SeStrings.Evaluate(row.ReadStringColumn(1), parameters));
        }

        if (Services.Data.GetExcelSheet<Level>().GetRowOrDefault(RegistrarLevel) is not { } place
            || place.Object.RowId != Registrar || place.Territory.RowId == 0)
        { Fail(L("Dryskthota's position could not be read.")); return; }
        spoke = false;
        loggedQueue = null;
        nextClick = default;
        registrarZone = place.Territory.RowId;
        registrarAt = new Vector3(place.X, place.Y, place.Z);
        tripsBack = 0;
        SetOut(now);
    }

    private void SetOut(DateTimeOffset now)
    {
        step = Step.Travel;
        deadline = now.AddMinutes(7);
        travel.GoTo("Dryskthota", registrarZone, new Vector2(registrarAt.X, registrarAt.Z), 3f, () => FindRegistrar()?.Position, registrarAt.Y, variedEnd: true);
        Status = L("Travelling to Dryskthota");
    }

    public void Tick()
    {
        if (step is Step.Idle or Step.Aboard or Step.Failed || !OceanDuty.CharacterReady) return;
        var now = DateTimeOffset.FromUnixTimeSeconds(GameState.ServerTime());
        if (OceanDuty.Read() is { } ship)
        {
            if (ship.RouteId == 0) return;
            if (ship.RouteId != routeId) { Fail(L("A different voyage started.")); return; }
            step = Step.Aboard;
            Status = L("Aboard the Endeavor");
            return;
        }
        if (step == Step.Queue) { TickQueue(now); return; }
        if (now >= opens.AddMinutes(15)) { Fail(L("Registration closed before you boarded.")); return; }
        if (AlreadyQueued()) { Fail(L("Another duty queue started before registration finished.")); return; }
        switch (step)
        {
            case Step.Travel:
                if (now >= deadline) { Fail(L("Could not reach Dryskthota in time.")); return; }
                travel.Tick();
                Status = travel.Status;
                if (travel.Current == Travel.State.Failed) { Fail(travel.Failure ?? L("Could not reach Dryskthota.")); return; }
                if (travel.Current == Travel.State.Arrived) step = Step.AtDocks;
                break;
            case Step.AtDocks:
                if (now < opens) { Status = L($"Waiting for registration at {opens.ToLocalTime():HH:mm}"); return; }
                step = Step.Register;
                deadline = now.AddSeconds(35);
                Status = L("Registering with Dryskthota");
                break;
            case Step.Register:
                if (now >= deadline) { Fail(L("Dryskthota did not confirm the selected sailing in time.")); return; }
                if (now >= nextClick) TickRegistrar(now);
                break;
        }
    }

    /// <summary>One of the windows a talk with her shows is open.</summary>
    private static bool Talking => Interact.IsOpen("Talk") || Interact.IsOpen("SelectString") ||
        Interact.IsOpen("SelectIconString") || Interact.IsOpen("SelectYesno");

    private static IGameObject? FindRegistrar() => Interact.Nearest(ObjectKind.EventNpc, id => id == Registrar);

    private void TickRegistrar(DateTimeOffset now)
    {
        if (registration == null) return;
        // The registration stays open for fifteen minutes (Tick ends it then): one click that came to nothing doesn't lose the sailing.
        if (spoke && registration.TalkAgain(!Scene.Busy && !Talking, now.ToUnixTimeSeconds()))
        {
            spoke = false;
            deadline = now.AddSeconds(35);
            DebugLog.Write("ocean", "the talk to Dryskthota came to nothing: talking to her again");
        }
        var npc = FindRegistrar();
        if (npc == null || Interact.Distance(npc) > 6f)
        {
            // The player may have strolled off during the wait at the docks.
            if (spoke || tripsBack >= MaxTripsBack) return;
            // Gone to another zone, they have something else to do: no teleport is paid to fetch the character back.
            if (Services.ClientState.TerritoryType != registrarZone) { Fail(L("You left the docks while the run waited for registration.")); return; }
            tripsBack++;
            DebugLog.Write("ocean", $"Dryskthota isn't at hand for the registration: back to her ({tripsBack} of {MaxTripsBack})");
            SetOut(now);
            return;
        }
        if (!spoke)
        {
            if (Scene.Busy || Talking) return;
            if (Interact.RefusalOnFoot(npc) is { } reason) { Fail(reason); return; }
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
                    && Interact.Yes(dialog, respectDisabled: true), now.ToUnixTimeSeconds()))
            {
                step = Step.Queue;
                Status = L("Waiting to board the Endeavor");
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
        if (now >= deadline) { Fail(L("The duty did not begin before the boarding time limit.")); return; }
        var finder = ContentsFinder.Instance();
        if (registration == null) return;
        var confirmed = confirmedAt.ToUnixTimeSeconds();
        var time = now.ToUnixTimeSeconds();
        if (finder == null)
        {
            if (registration.QueueProblem(DutyQueueState.Other, time) is { } problem) Fail(problem);
            return;
        }
        ref var queue = ref finder->QueueInfo;
        var state = DutyFinderQueue.State(queue.QueueState);
        uint? poppedDuty = 0;
        if (state == DutyQueueState.Ready && queue.PoppedQueueEntry.Id != 0)
            // Only a roulette pop is known to be something else; a voyage row can't be queued from the Duty Finder.
            poppedDuty = queue.PoppedQueueEntry.ContentType == ContentsType.Roulette ? null : queue.PoppedQueueEntry.Id;
        var outcome = registration.QueueProblem(state, time, queue.EnteredQueueTimestamp, poppedDuty, queue.QueueReadyTimestamp);
        LogQueue(ref queue, confirmed, outcome);
        if (outcome is { } reason)
        {
            Fail(reason);
            return;
        }
        switch (state)
        {
            case DutyQueueState.Queued:
                // The game can put us back in the same queue if another player misses the duty confirmation.
                Status = registration.Verifying ? L("Waiting to verify the voyage registration") : L("Waiting to board the Endeavor");
                return;
            case DutyQueueState.Ready:
                var entry = queue.PoppedQueueEntry;
                if (entry.Id == 0) return;
                var confirm = (AddonContentsFinderConfirm*)Interact.Ready("ContentsFinderConfirm");
                if (confirm == null || !Interact.ButtonReady(confirm->CommenceButton) ||
                    !registration.ClaimClick(entry.Id, queue.QueueReadyTimestamp, time)) return;
                MoveIntent.Expect(50, "boarding the Endeavor");
                new AddonMaster.ContentsFinderConfirm((nint)confirm).Commence();
                Status = L("Boarding the Endeavor");
                return;
        }
    }

    private static bool AlreadyQueued() => DutyFinderQueue.Active();

    private bool OwnedQueue(ref ContentsFinderQueueInfo queue)
        => registration?.OwnsQueuedDuty(DutyFinderQueue.OnlyQueuedDuty(ref queue, FishAccess.Fisher), queue.EnteredQueueTimestamp) == true;

    // What the Duty Finder holds while the registration waits, once per change (report 2026-12-20 had none of it).
    private void LogQueue(ref ContentsFinderQueueInfo queue, long confirmed, string? outcome)
    {
        // The registration's own reading of this sample, after QueueProblem took it.
        var confirmOpen = Interact.IsOpen("ContentsFinderConfirm");
        var withdrawable = OwnedQueue(ref queue);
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
        hash.Add(confirmOpen);
        hash.Add(outcome);
        hash.Add(withdrawable);
        hash.Add(evidence);
        var key = hash.ToHashCode();
        if (loggedQueue == key) return;
        loggedQueue = key;
        var entries = string.Join(" ", queue.QueuedEntries.ToArray().Where(e => e.Id != 0).Select(e => $"{e.ContentType}:{e.Id}"));
        DebugLog.Write("ocean", $"duty finder {queue.QueueState}: entries [{entries}], expected Regular:{registration.DutyId}, "
            + $"entered {Since(queue.EnteredQueueTimestamp)}, ready {Since(queue.QueueReadyTimestamp)}, roulette {queue.QueuedContentRouletteId}, "
            + $"class job {queue.QueuedClassJobId}, popped {queue.PoppedQueueEntry.ContentType}:{queue.PoppedQueueEntry.Id}, "
            + $"confirm window {(confirmOpen ? "open" : "closed")}, {evidence}, owned for withdrawal {withdrawable}"
            + (outcome == null ? "" : "; the boarding stops on this reading"));
        string Since(int stamp) => stamp > 0 ? $"{stamp - confirmed:+0;-0} s from the click" : $"{stamp}";
    }

    public string? Stop()
    {
        if (step == Step.Travel) travel.Cancel();
        // A refused talk's own step nearer to her.
        if (step == Step.Register) Interact.StopApproach();
        string? status = null;
        if (step == Step.Queue && registration?.Confirmed == true)
        {
            var finder = OceanDuty.CharacterReady ? ContentsFinder.Instance() : null;
            if (finder != null && !Scene.Busy && finder->QueueInfo.QueueState is ContentsFinderQueueState.Pending or ContentsFinderQueueState.Queued &&
                OwnedQueue(ref finder->QueueInfo))
                finder->QueueInfo.CancelQueue();
            else if (finder == null || finder->QueueInfo.QueueState != ContentsFinderQueueState.None ||
                registration.AwaitingQueue(GameState.ServerTime()))
                status = L("Check your voyage registration in the Duty Finder.");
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
