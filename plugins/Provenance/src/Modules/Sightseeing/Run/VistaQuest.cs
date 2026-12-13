using System;
using System.Linq;
using System.Numerics;
using Provenance.Core;
using Provenance.Core.Game;
using Provenance.Core.Game.Quests;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Quests;
using Provenance.Core.Workers.Quests;
using Provenance.Modules.Sightseeing.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Sightseeing.Run;

/// <summary>
/// One Sightseeing Log unlock quest, from the player's click to the hand-in: travel to the giver, put on a class high enough
/// (by its gearset), accept the quest (<see cref="QuestAccept"/>: only the offer with the quest's own title, buttons
/// clicked, nothing while the game has scene tasks), then the core's step engine (<see cref="QuestStepper"/>) plays it to the
/// report, and the class worn before is put back on. Every phase is bounded; anything the engine leaves to the player
/// stops the run with its reason, and the page then offers to resume. Ticked by <see cref="VistaTrip"/> on the framework
/// thread.
/// </summary>
internal sealed unsafe class VistaQuest
{
    private enum Phase { Travel, Class, Accept, Play, ClassBack }

    /// <summary>The whole quest at most (several talks, a trip or two, cutscenes skipped).</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromMinutes(20);
    private static readonly TimeSpan TravelLimit = TimeSpan.FromMinutes(6);
    private const int MaxGiverTrips = 2, MaxClassTries = 4;

    /// <summary>The windows that stand in the way of an accept and that the accept table doesn't handle, by addon name.</summary>
    private static readonly string[] InTheWayOfAccept =
        { "JournalResult", "Request", "TelepotTown", "Shop", "ShopExchangeItem", "ShopExchangeCurrency", "InclusionShop", "RecipeNote", "Trade" };

    private readonly CoreContext core;
    private readonly QuestStepper stepper;
    private readonly QuestTravel travel = new();
    private QuestAccept? accept;
    private Phase phase;
    private DateTime deadline, travelUntil, waitUntil;
    private int giverTrips, classTries;
    private uint job, jobBefore;
    /// <summary>The class worn before this run changed it (0: unchanged), to put back on any end.</summary>
    private uint changedFrom;
    private StepperState lastState;
    private (string Text, bool Problem)? ended;

    public VistaQuest(CoreContext core)
    {
        this.core = core;
        stepper = new QuestStepper(core, (text, problem) =>
        {
            DebugLog.Write("sightseeing", (problem ? "[!] " : "") + text);
            if (problem) Services.Chat.PrintError("[Provenance] " + text);
        });
    }

    public UnlockQuest? Quest { get; private set; }
    public bool Active => Quest != null;
    public string Status { get; private set; } = "";
    /// <summary>The step under way, for the compact view: the quest's own step text when the engine works on it.</summary>
    public string Step => phase == Phase.Play ? stepper.Status : Status;
    public bool SkipCutscenesNow => Active && phase == Phase.Play && stepper.SkipCutscenesNow;

    /// <summary>Starts on a quest the page offered (<see cref="UnlockVerdict.CanStart"/>), with the verdict read just now.</summary>
    public void Start(UnlockQuest quest, UnlockVerdict verdict)
    {
        Quest = quest;
        ended = null;
        var now = DateTime.UtcNow;
        deadline = now + Limit;
        waitUntil = default;
        giverTrips = classTries = 0;
        jobBefore = GameState.CurrentJob;
        job = verdict.Can == UnlockCan.GoAsOther ? verdict.Job : jobBefore;
        accept = null;
        lastState = StepperState.Idle;
        var security = core.Config.Security;
        Travel.AdvancedUnstuck = security.AdvancedUnstuck;
        Travel.StuckAfter = TimeSpan.FromSeconds(Math.Clamp(security.StuckSeconds, 3, 30));
        Note($"start {quest.QuestId - 0x10000} ({verdict.Can}), class {jobBefore}{(job != jobBefore ? $" -> {job}" : "")}");
        if (verdict.Can == UnlockCan.Resume) BeginPlay();
        else ToTravel(now);
    }

    /// <summary>The run's end since the last call (what to tell the player, and whether it's a problem); null while it goes on.</summary>
    public (string Text, bool Problem)? TakeEnd()
    {
        var e = ended;
        ended = null;
        return e;
    }

    /// <summary>A frame; <see cref="TakeEnd"/> says when it's over.</summary>
    public void Tick()
    {
        if (Quest is not { } q) return;
        var now = DateTime.UtcNow;
        if (now >= deadline && phase != Phase.ClassBack)
        {
            End(L($"“{q.Name}” took more than {Limit.TotalMinutes:0} minutes. Finish it yourself, or resume the quest."), true);
            return;
        }
        if (GameState.InDuty) { End(L($"You entered a duty, so “{q.Name}” stopped."), true); return; }
        if (Services.Objects.LocalPlayer is { IsDead: true }) { End(L($"You were knocked out, so “{q.Name}” stopped."), true); return; }
        // Until the quest is accepted nothing fights for the character: an attack stops the run (the engine defends after that).
        if (phase is Phase.Travel or Phase.Class or Phase.Accept && QuestSteps.InCombat)
        {
            End(L($"You were attacked, so “{q.Name}” stopped."), true);
            return;
        }
        switch (phase)
        {
            case Phase.Travel: TickTravel(q, now); break;
            case Phase.Class: TickClass(q, now); break;
            case Phase.Accept: TickAccept(q, now); break;
            case Phase.Play: TickPlay(q, now); break;
            case Phase.ClassBack: TickClassBack(q, now); break;
        }
    }

    private void ToTravel(DateTime now)
    {
        phase = Phase.Travel;
        travelUntil = now + TravelLimit;
        travel.Cancel();
        if (Giver() is not { } giver)
        {
            End(L($"Couldn't tell where “{Quest!.Name}” starts. Accept it yourself, then resume the quest."), true);
            return;
        }
        travel.OnFoot = travel.NoFly = travel.KeepMount = false;
        travel.GoTo(NpcName(giver.Npc), giver.Territory, giver.At, StepRules.TalkWithin, null, knownHeight: true, giver: giver.Npc);
        Note($"to giver {giver.Npc} in {giver.Territory}");
    }

    private (uint Npc, uint Territory, Vector3 At)? Giver()
    {
        var row = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Quest>().GetRowOrDefault(Quest!.QuestId);
        if (row?.IssuerLocation.ValueNullable is not { } at || at.Territory.RowId == 0 || at.X == 0 && at.Y == 0 && at.Z == 0) return null;
        return (row.Value.IssuerStart.RowId, at.Territory.RowId, new Vector3(at.X, at.Y, at.Z));
    }

    private void TickTravel(UnlockQuest q, DateTime now)
    {
        if (QuestSteps.InCutscene || QuestSteps.Loading) return;
        if (now >= travelUntil)
        {
            End(L($"The trip to the start of “{q.Name}” took too long. Travel there yourself, then press the button again."), true);
            return;
        }
        travel.Tick();
        Status = travel.Status;
        if (!travel.Done) return;
        if (travel.Current != QuestTravel.State.Arrived)
        {
            End(L($"Couldn't reach the start of “{q.Name}” ({travel.Failure ?? L("the trip failed")}). Travel there yourself, then press the button again."), true);
            return;
        }
        Note("at the giver");
        phase = job != GameState.CurrentJob ? Phase.Class : Phase.Accept;
        accept ??= new QuestAccept(q.Name, now);
    }

    private void TickClass(UnlockQuest q, DateTime now)
    {
        if (now < waitUntil) return;
        Status = L($"Changing to {ClassJobs.Abbreviation(job)} for “{q.Name}”");
        if (changedFrom == 0) changedFrom = jobBefore;
        if (GameState.CurrentJob == job)
        {
            phase = Phase.Accept;
            accept = new QuestAccept(q.Name, now);
            return;
        }
        if (QuestSteps.Busy || Scene.Busy) { waitUntil = now.AddSeconds(0.5); return; }
        var set = GameState.BestGearset(job);
        if (++classTries > MaxClassTries || set < 0)
        {
            End(L($"Couldn't change to {ClassJobs.Abbreviation(job)} for “{q.Name}”. Change class yourself, then press the button again."), true);
            return;
        }
        if (GameState.InCraftingStance) Interact.Close("RecipeNote");
        else GameState.EquipGearset(set);
        Note($"class: gearset {set + 1} for {job}, try {classTries}");
        waitUntil = now.AddSeconds(2);
    }

    private static string? OtherWindow()
    {
        foreach (var name in InTheWayOfAccept)
            if (Interact.IsOpen(name)) return name;
        return null;
    }

    private static string Clean(string text) => StepRules.Normal(new string(text.Where(c => c is < '' or > '').ToArray()).Trim());

    private void TickAccept(UnlockQuest q, DateTime now)
    {
        if (now < waitUntil) return;
        var row = q.QuestId;
        var script = QuestSteps.Script(row);
        var offerOpen = Interact.Ready("JournalAccept") != null;
        var ownResult = script != null && QuestSteps.ResultFor(script, out _) == QuestSteps.ResultOwner.This;
        var other = OtherWindow();
        if (ownResult && other == "JournalResult") other = null;
        var view = new AcceptView(QuestSteps.Accepted(row), Scene.Busy, QuestSteps.Busy,
            offerOpen ? Clean(QuestSteps.OfferTitle() ?? "") : null, QuestSteps.Question() != null, QuestSteps.Menu()?.Entries,
            Interact.IsOpen("Talk"), AcceptEnabled: !offerOpen || QuestSteps.AcceptEnabled(), OtherWindow: other,
            Completed: Completed(row), OwnResult: ownResult, CanComplete: ownResult && QuestSteps.CanComplete());
        var d = accept!.Next(view, now);
        Status = L($"Accepting “{q.Name}”");
        switch (d.Step)
        {
            case AcceptStep.Done:
                Note($"accepted (completed {view.Completed})");
                if (view.Completed && !view.Accepted) Finish(q);
                else BeginPlay();
                return;
            case AcceptStep.Wait: waitUntil = now.AddSeconds(0.3); return;
            case AcceptStep.SkipTalk: Interact.SkipTalk(); waitUntil = now.AddSeconds(0.3); return;
            case AcceptStep.Pick:
                if (QuestSteps.Menu() is { } menu && d.Entry < menu.Entries.Count)
                {
                    Note($"menu entry {d.Entry} of {menu.Entries.Count}");
                    menu.Select(d.Entry);
                }
                waitUntil = now.AddSeconds(1);
                return;
            case AcceptStep.Accept:
                if (QuestSteps.Accept())
                {
                    accept.Pressed(now);
                    Note("accept pressed");
                }
                waitUntil = now.AddSeconds(1);
                return;
            case AcceptStep.Complete:
                if (QuestSteps.PressComplete())
                {
                    accept.Completing(now);
                    Note($"the quest's result came with the accept: Complete pressed ({accept.Completes} of {QuestAccept.MaxCompletes})");
                }
                waitUntil = now.AddSeconds(1);
                return;
            case AcceptStep.Decline:
                if (QuestSteps.Decline()) Note("another quest offered: declined");
                waitUntil = now.AddSeconds(1);
                return;
            case AcceptStep.Ask:
                // The reasons carry no question text (it can name another player): only the quest and a window name.
                End(d.Reason!, true);
                return;
        }

        var start = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Quest>().GetRowOrDefault(row);
        var npcId = start?.IssuerStart.RowId ?? 0;
        var territory = start?.IssuerLocation.ValueNullable?.Territory.RowId ?? 0;
        var npc = QuestTravel.GiverNpc(territory, npcId);
        var action = QuestTravel.ActionAtGiver(npc);
        if (npc == null || action == GiverAction.Approach)
        {
            if (++giverTrips > MaxGiverTrips)
            {
                End(L($"Couldn't get to {NpcName(npcId)} to accept “{q.Name}”. Accept it yourself, then resume the quest."), true);
                return;
            }
            ToTravel(now);
            return;
        }
        if (action == GiverAction.Dismount) { QuestSteps.GetOff(); waitUntil = now.AddSeconds(1.5); return; }
        if (Interact.Refusal(npc) is { } refused)
        {
            End(L($"Couldn't talk to {NpcName(npcId)} ({refused}). Accept “{q.Name}” yourself, then resume the quest."), true);
            return;
        }
        if (!Interact.TryStart(npc).HasValue) { waitUntil = now.AddSeconds(0.5); return; }
        accept.Talked();
        Note($"talk to {npcId}, try {accept.Talks} of {QuestAccept.MaxTalks}");
        waitUntil = now.AddSeconds(1.5);
    }

    private static bool Completed(uint row)
        => Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Quest>().GetRowOrDefault(row) is { } quest && Services.Unlocks.IsQuestCompleted(quest);

    private void BeginPlay()
    {
        phase = Phase.Play;
        lastState = StepperState.Idle;
        // Cutscenes are skipped, a /say stays allowed (none of these quests has one), fights use the combat job picked under Settings.
        stepper.Begin(Quest!.QuestId, new StepOptions(PauseForCutscenes: false, LeaveOutSay: false, core.Config.Combat.ClassJob));
    }

    private void TickPlay(UnlockQuest q, DateTime now)
    {
        if (now < waitUntil) return;
        stepper.Tick();
        if (stepper.TakeNotice() is { } notice) Echo.Print(notice);
        var state = stepper.State;
        if (state != lastState)
        {
            Note($"steps: {lastState} -> {state}, {stepper.Status}");
            lastState = state;
        }
        switch (state)
        {
            case StepperState.Working:
                Status = stepper.Status;
                return;
            case StepperState.Done:
                Finish(q);
                return;
            case StepperState.NeedsCraft or StepperState.NeedsGather:
                End(L($"“{q.Name}” needs an item made or gathered. Get it yourself, then resume the quest."), true);
                return;
            case StepperState.WaitingForUser:
                End(stepper.Problem ?? L($"“{q.Name}” needs you for a step. Do it, then resume the quest."), true);
                return;
            default:
                End(stepper.Problem ?? L($"“{q.Name}” couldn't go on. Finish it yourself, or resume the quest."), true);
                return;
        }
    }

    /// <summary>The quest is done: the class worn before goes back on (by its gearset), then the run ends.</summary>
    private void Finish(UnlockQuest q)
    {
        Note("done");
        stepper.Stop();
        classTries = 0;
        waitUntil = default;
        if (changedFrom != 0 && GameState.CurrentJob != jobBefore && GameState.BestGearset(jobBefore) >= 0)
        {
            phase = Phase.ClassBack;
            deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
            return;
        }
        End(L($"“{q.Name}” is done. Its vistas are unlocked."), false);
    }

    private void TickClassBack(UnlockQuest q, DateTime now)
    {
        if (now < waitUntil) return;
        var done = L($"“{q.Name}” is done. Its vistas are unlocked.");
        if (GameState.CurrentJob == jobBefore) { End(done, false); return; }
        if (now >= deadline || ++classTries > MaxClassTries)
        {
            End(done + " " + L($"Couldn't change back to {ClassJobs.Abbreviation(jobBefore)}."), false);
            return;
        }
        Status = L($"Changing back to {ClassJobs.Abbreviation(jobBefore)}");
        if (QuestSteps.Busy || Scene.Busy) { classTries--; waitUntil = now.AddSeconds(0.5); return; }
        GameState.EquipGearset(GameState.BestGearset(jobBefore));
        waitUntil = now.AddSeconds(2);
    }

    private void End(string text, bool problem)
    {
        Note($"{(problem ? "[!] " : "")}end in {phase}: {text}");
        stepper.Stop();
        travel.Cancel();
        // A run that stops after changing class puts the class back once if it can now; otherwise it tells the player.
        if (problem && changedFrom != 0 && GameState.CurrentJob != changedFrom)
        {
            var set = GameState.BestGearset(changedFrom);
            if (set >= 0 && !QuestSteps.Busy && !Scene.Busy && !GameState.InCraftingStance && GameState.EquipGearset(set))
            {
                Note($"class put back to {changedFrom}");
                changedFrom = 0;
            }
            else
            {
                text += " " + L($"Change back to {ClassJobs.Abbreviation(changedFrom)} yourself.");
                changedFrom = 0;
            }
        }
        if (!problem) changedFrom = 0;
        Status = text;
        Quest = null;
        ended = (text, problem);
    }

    /// <summary>Stops at once (the player's Stop, a logout, an unload).</summary>
    public void Stop()
    {
        if (Quest == null) return;
        Note($"stopped in {phase}");
        stepper.Stop();
        travel.Cancel();
        Quest = null;
        ended = null;
    }

    private static string NpcName(uint npc)
    {
        var name = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.ENpcResident>().GetRowOrDefault(npc)?.Singular.ExtractText() ?? "";
        return name.Length == 0 ? L("the quest giver") : char.ToUpperInvariant(name[0]) + name[1..];
    }

    private void Note(string text) => DebugLog.Write("sightseeing", $"unlock quest {(Quest?.QuestId ?? 0x10000) - 0x10000}: {text}");
}
