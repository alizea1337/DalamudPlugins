using System;
using System.Linq;
using System.Numerics;
using Provenance.Core;
using Provenance.Core.Game;
using Provenance.Core.Game.Quests;
using Provenance.Core.Logic.Quests;
using Provenance.Core.Workers.Quests;
using Provenance.Modules.Levequests.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Levequests.Run;

/// <summary>
/// Opens the next locked leve counter of the page's class (<see cref="LeveUnlocks.Next"/>): travels to the quest's giver,
/// takes the quest on with the bounded acceptance of the guild unlocks (<see cref="QuestAccept"/>: a few talks, Accept,
/// the journal checked), then plays the quest with the quest stepper for talking and travelling only
/// (<see cref="UnlockSteps.Plays"/>). Before any other step (a fight, a battle trial, a scene, an item) it stops and tells
/// the player what to do; started again, it picks up from the quest's progress in the game, so nothing is saved. A quest
/// missing before it, or a level, stops with the reason. Cutscenes are the player's (the stepper pauses for them). Every
/// phase is bounded. Framework thread; run inside <see cref="LeveRun"/>, the module's one activity.
/// </summary>
internal sealed unsafe class UnlockRun
{
    private enum Phase { Idle, SwitchJob, Travel, Accept, Play }

    /// <summary>The class change before setting out: one press, a second after this, the phase bounded by <see cref="SwitchLimit"/>.</summary>
    private static readonly TimeSpan SwitchAgain = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan SwitchLimit = TimeSpan.FromSeconds(6);
    private uint job;
    private int switchPresses;
    private DateTime lastSwitch;

    private static readonly TimeSpan TravelLimit = TimeSpan.FromMinutes(6);
    /// <summary>The quest's talk-and-travel steps at most, from accepted to done or a step for the player.</summary>
    private static readonly TimeSpan PlayLimit = TimeSpan.FromMinutes(20);
    private const int MaxGiverTrips = 2;

    private static readonly string[] InTheWayOfAccept =
        { "Request", "TelepotTown", "Shop", "ShopExchangeItem", "ShopExchangeCurrency", "InclusionShop", "RecipeNote", "Trade" };

    private readonly CoreContext core;
    private readonly QuestStepper stepper;
    private readonly QuestTravel travel = new();
    private QuestAccept? accept;
    private Phase phase;
    private uint quest;
    /// <summary>The counter's own quest: only its completion opens the counter for certain.</summary>
    private uint ownQuest;
    private DateTime deadline, waitUntil, settleUntil;
    private int giverTrips;
    /// <summary>Only to the giver of a battle quest: the trip ends on arrival.</summary>
    private bool visitOnly;
    /// <summary>The battle level the visited quest still asks for (0: only a battle class).</summary>
    private int visitLevel;

    public UnlockRun(CoreContext core)
    {
        this.core = core;
        stepper = new QuestStepper(core, (text, problem) => Note((problem ? "[!] " : "") + text));
    }

    public bool Active => phase != Phase.Idle;
    public string Status { get; private set; } = "";
    /// <summary>How the last unlock ended (shown and printed by the run), and whether it needs the player.</summary>
    public string? Result { get; private set; }
    public bool Problem { get; private set; }

    private static void Note(string text) => DebugLog.Write("levequests", "unlock: " + text);

    /// <summary>Starts on the next locked counter; why it can't, or null.</summary>
    /// <param name="preferredJob">The page's class: the run changes to it from a battle class (or to any crafting or gathering set).</param>
    public string? Begin(CounterStatus? next, Func<uint, string> questName, uint preferredJob)
    {
        Result = null;
        Problem = false;
        visitOnly = false;
        switch (UnlockSteps.For(next))
        {
            case UnlockMove.NothingLocked: return L("No counter of this class waits on a quest.");
            case UnlockMove.Unknown: return L("Provenance doesn't know which quest opens the next counter.");
            case UnlockMove.NeedsQuest:
                return next!.Value.Missing != 0
                    ? L($"{questName(next.Value.Quest)} needs {questName(next.Value.Missing)} completed first (main scenario or the quest before it).")
                    : L($"{questName(next.Value.Quest)} needs its city's main scenario quest first.");
            case UnlockMove.NeedsLevel: return L($"{questName(next!.Value.Quest)} needs a higher level ({next.Value.Level}).");
            case UnlockMove.NeedsBattleTrial:
                return L($"{questName(next!.Value.Quest)} needs a battle class and a fight; take it on and do the battle part yourself.");
        }
        if (QuestSteps.InCombat) return InFight;
        job = UnlockSteps.JobFor(GameState.CurrentJob, preferredJob, j => GameState.BestGearset(j) >= 0);
        if (job == 0) return L("Make a gearset for a crafting or gathering class first: the unlock never runs on a battle class.");
        var status = next!.Value;
        quest = status.Quest;
        ownQuest = status.Counter.Quests.Count > 0 ? status.Counter.Quests[0].Quest : quest;
        giverTrips = 0;
        accept = null;
        Note($"start: counter {status.Counter.Counter}, quest {quest}, state {status.State}");
        if (GameState.CurrentJob != job) ToSwitch();
        else Proceed();
        return Active ? null : Result;
    }

    /// <summary>
    /// Takes the player to the giver of a battle counter's quest (<see cref="UnlockSteps.CanVisitGiver"/>) and stops there:
    /// no class change, no talk, no quest taken on. Why it can't, or null.
    /// </summary>
    public string? BeginVisit(CounterStatus status)
    {
        Result = null;
        Problem = false;
        if (!UnlockSteps.CanVisitGiver(status)) return L("This counter's quest has no giver to visit now.");
        if (QuestSteps.InCombat) return L("You're in a fight: finish it, then start the trip again.");
        quest = status.Quest;
        ownQuest = status.Counter.Quests.Count > 0 ? status.Counter.Quests[0].Quest : quest;
        giverTrips = 0;
        accept = null;
        visitOnly = true;
        visitLevel = status.State == UnlockState.NeedsLevel ? status.Level : 0;
        Note($"visit: counter {status.Counter.Counter}, quest {quest}, state {status.State}");
        ToTravel(DateTime.UtcNow);
        return Active ? null : Result;
    }

    private static string InFight => L("You're in a fight: finish it, then press Unlock again.");

    private void Proceed()
    {
        if (QuestSteps.Accepted(quest)) BeginPlay();
        else ToTravel(DateTime.UtcNow);
    }

    private void ToSwitch()
    {
        phase = Phase.SwitchJob;
        deadline = DateTime.UtcNow + SwitchLimit;
        switchPresses = 0;
        Status = L("Changing to a crafting or gathering class");
    }

    private void TickSwitch(DateTime now)
    {
        if (GameState.CurrentJob == job) { Note($"class {job} on"); Proceed(); return; }
        if (GameState.Occupied || GameState.InCraftingStance) return;
        if (switchPresses >= 2 || switchPresses == 1 && now - lastSwitch < SwitchAgain) return;
        var set = GameState.BestGearset(job);
        if (set < 0) { End(L("Make a gearset for a crafting or gathering class first: the unlock never runs on a battle class."), true); return; }
        // A press counts only when the gearset change was sent.
        if (GameState.EquipGearset(set)) { switchPresses++; lastSwitch = now; }
    }

    public void Tick()
    {
        if (!Active) return;
        var now = DateTime.UtcNow;
        // A screen change: everything waits (the phase deadline still bounds it).
        if (QuestSteps.Loading || GameState.AreaLoads.Loading) return;
        if (Completed(quest))
        {
            // Another starter route's quest only probably opens it (not confirmed yet): said so, as on the page.
            End(quest == ownQuest ? L($"Counter opened: {QuestName(quest)} is complete.")
                : L($"{QuestName(quest)} is complete, which should open the counter too (not confirmed yet)."), false);
            return;
        }
        if (now >= deadline)
        {
            End(visitOnly ? L("The trip to the quest giver took too long.")
                : phase == Phase.SwitchJob && (GameState.Occupied || GameState.InCraftingStance)
                ? L("Close the crafting log or gathering window, then press Unlock again.")
                : L("The unlock took too long. Press Unlock to try again."), true);
            return;
        }
        if (GameState.InDuty) { End(visitOnly ? L("You entered a duty, so the trip stopped.") : L("You entered a duty, so the unlock stopped. Press Unlock again afterwards."), true); return; }
        if (Services.Objects.LocalPlayer is { IsDead: true }) { End(visitOnly ? L("You were knocked out, so the trip stopped.") : L("You were knocked out, so the unlock stopped."), true); return; }
        // The unlock never fights, in any phase: the player finishes the fight and starts it again.
        if (QuestSteps.InCombat) { End(visitOnly ? L("You're in a fight, so the trip stopped.") : InFight, true); return; }
        switch (phase)
        {
            case Phase.SwitchJob: TickSwitch(now); break;
            case Phase.Travel: TickTravel(now); break;
            case Phase.Accept: TickAccept(now); break;
            case Phase.Play: TickPlay(now); break;
        }
    }

    public void Stop(string? reason = null)
    {
        if (!Active) return;
        End(reason ?? L("Stopped."), false);
    }

    private void End(string text, bool problem)
    {
        stepper.Stop();
        travel.Cancel();
        if (phase == Phase.Accept) Interact.StopApproach();
        accept = null;
        phase = Phase.Idle;
        Result = text;
        Problem = problem;
        Status = text;
        Note((problem ? "[!] " : "") + "end: " + text);
    }

    // ------------------------------------------------------------------ travel and accept (after the guild unlocks)

    private void ToTravel(DateTime now)
    {
        travel.Cancel();
        if (Giver(quest) is not { } giver) { End(L("Provenance can't tell where the unlock quest starts."), true); return; }
        phase = Phase.Travel;
        deadline = now + TravelLimit;
        travel.OnFoot = travel.NoFly = travel.KeepMount = false;
        travel.GoTo(NpcName(giver.Npc), giver.Territory, giver.At, StepRules.TalkWithin, null, knownHeight: true, giver: giver.Npc);
        Status = L($"Travelling to {NpcName(giver.Npc)} for {QuestName(quest)}");
        Note($"quest {quest}: to giver {giver.Npc} in {giver.Territory}");
    }

    private void TickTravel(DateTime now)
    {
        if (QuestSteps.InCutscene || QuestSteps.Loading) return;
        travel.Tick();
        Status = travel.Status;
        if (!travel.Done) return;
        if (travel.Current != QuestTravel.State.Arrived) { End(L($"Couldn't reach the quest giver ({travel.Failure ?? L("the trip failed")})."), true); return; }
        if (visitOnly)
        {
            var who = Giver(quest) is { } giver ? NpcName(giver.Npc) : L("the quest giver");
            End(visitLevel > 0
                ? L($"You're at {who} for {QuestName(quest)}. It needs a battle class at level {visitLevel}; the fight is yours.")
                : L($"You're at {who} for {QuestName(quest)}. Take it on with a battle class; the fight is yours."), false);
            return;
        }
        phase = Phase.Accept;
        deadline = now + QuestAccept.Limit;
        if (accept == null) accept = new QuestAccept(QuestName(quest), now);
        else accept.Arrived(now);
    }

    private void TickAccept(DateTime now)
    {
        if (now < waitUntil) return;
        var offerOpen = Interact.Ready("JournalAccept") is not null;
        var other = InTheWayOfAccept.FirstOrDefault(Interact.IsOpen) ?? (Interact.IsOpen("JournalResult") ? "JournalResult" : null);
        var view = new AcceptView(QuestSteps.Accepted(quest), Scene.Busy, QuestSteps.Busy,
            offerOpen ? Clean(QuestSteps.OfferTitle() ?? "") : null, QuestSteps.Question() != null, QuestSteps.Menu()?.Entries,
            Interact.IsOpen("Talk"), AcceptEnabled: !offerOpen || QuestSteps.AcceptEnabled(), OtherWindow: other,
            Completed: Completed(quest), OwnResult: false, CanComplete: false, Rewards: null, ExpectsChoice: false,
            OwnPick: QuestSteps.OwnMenuPick(quest, accept!));
        var d = accept!.Next(view, now);
        Status = L($"Taking on {QuestName(quest)}");
        switch (d.Step)
        {
            case AcceptStep.Done:
                // Verified: the journal shows the quest (or it is already complete).
                Note($"quest {quest}: accepted (completed {view.Completed})");
                accept = null;
                BeginPlay();
                return;
            case AcceptStep.Wait: waitUntil = now.AddSeconds(0.3); return;
            case AcceptStep.SkipTalk: Interact.SkipTalk(); waitUntil = now.AddSeconds(0.3); return;
            case AcceptStep.Pick:
                if (QuestSteps.Menu() is { } menu && d.Entry < menu.Entries.Count) { Note($"menu entry {d.Entry} of {menu.Entries.Count}"); QuestSteps.PickInAccept(accept, d.Entry); }
                waitUntil = now.AddSeconds(1);
                return;
            case AcceptStep.Accept:
                if (QuestSteps.Accept()) { accept.Pressed(now); Note($"quest {quest}: accept pressed"); }
                waitUntil = now.AddSeconds(1);
                return;
            case AcceptStep.Decline:
                if (QuestSteps.Decline()) Note($"quest {quest}: another quest offered, declined");
                waitUntil = now.AddSeconds(1);
                return;
            case AcceptStep.Talk:
                break;
            default:
                // A window or question the run doesn't answer, a reward window, or the giver's refusal: the player's.
                Note($"[!] quest {quest}: {d.Step} {d.Reason}");
                End(L($"{QuestName(quest)} couldn't be taken on (a requirement not met, or a window Provenance doesn't answer). Take it on yourself, then press Unlock."), true);
                return;
        }
        var start = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Quest>().GetRowOrDefault(quest);
        var npc = QuestTravel.GiverNpc(start?.IssuerLocation.ValueNullable?.Territory.RowId ?? 0, start?.IssuerStart.RowId ?? 0);
        var action = QuestTravel.ActionAtGiver(npc);
        if (npc == null || action == GiverAction.Approach)
        {
            if (++giverTrips > MaxGiverTrips) { End(L("Couldn't get to the quest giver."), true); return; }
            ToTravel(now);
            return;
        }
        if (action == GiverAction.Dismount) { QuestSteps.GetOff(); waitUntil = now.AddSeconds(1.5); return; }
        if (Interact.Refusal(npc) is { } refused) { End(L($"The quest giver couldn't be talked to ({refused})."), true); return; }
        if (!Interact.TryStart(npc).HasValue) { waitUntil = now.AddSeconds(0.5); return; }
        accept.Talked();
        Note($"quest {quest}: talk, try {accept.Talks} of {QuestAccept.MaxTalks}");
        waitUntil = now.AddSeconds(1.5);
    }

    // ------------------------------------------------------------------ play (talk and travel only)

    private void BeginPlay()
    {
        phase = Phase.Play;
        deadline = DateTime.UtcNow + PlayLimit;
        settleUntil = default;
        // Scenes stay the player's: the stepper pauses at a cutscene and the run hands it over. Any step other than talking
        // and travelling goes to the player before the stepper moves or acts on it; no combat job, so nothing is fought.
        stepper.Begin(quest, new StepOptions(PauseForCutscenes: true, LeaveOutSay: true, CombatJob: 0, Plays: UnlockSteps.Plays));
    }

    private void TickPlay(DateTime now)
    {
        if (now < waitUntil) return;
        stepper.Tick();
        // A step the run doesn't play: the stepper handed it over before acting (WaitingForUser below says what).
        if (stepper.State == StepperState.WaitingForUser && stepper.Plan is { } planned && !UnlockSteps.Plays(planned.Kind))
        {
            Note($"quest {quest}: step {planned.Kind} is the player's");
            End(L($"This part of {QuestName(quest)} is yours: {planned.What}. Do it, then press Unlock to carry on."), true);
            return;
        }
        switch (stepper.State)
        {
            case StepperState.Working:
                Status = stepper.Status;
                settleUntil = default;
                return;
            case StepperState.Done or StepperState.WaitingForUser:
                // The quest reads complete at the top of the next frame; played this far without that, it's the player's.
                if (settleUntil == default) { settleUntil = now.AddSeconds(2); return; }
                if (now < settleUntil) return;
                End(L($"{QuestName(quest)} needs you here: {stepper.Problem ?? stepper.Status}. Press Unlock to carry on afterwards."), true);
                return;
            default:
                Note($"[!] steps ended {stepper.State}: {stepper.Problem}");
                End(L($"{QuestName(quest)} couldn't go on: {stepper.Problem ?? L("the quest stopped")}."), true);
                return;
        }
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>The offer's title without the game's private-use glyphs, normalised as the quest names are (as the guild unlocks do).</summary>
    private static string Clean(string text) => StepRules.Normal(new string(text.Where(c => c is < '\uE000' or > '\uF8FF').ToArray()).Trim());

    private static (uint Npc, uint Territory, Vector3 At)? Giver(uint questId)
    {
        var row = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Quest>().GetRowOrDefault(questId);
        if (row?.IssuerLocation.ValueNullable is not { } at || at.Territory.RowId == 0 || at.X == 0 && at.Y == 0 && at.Z == 0) return null;
        return (row.Value.IssuerStart.RowId, at.Territory.RowId, new Vector3(at.X, at.Y, at.Z));
    }

    private static bool Completed(uint row)
        => Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Quest>().GetRowOrDefault(row) is { } q && Services.Unlocks.IsQuestCompleted(q);

    private static string QuestName(uint row)
        => Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Quest>().GetRowOrDefault(row)?.Name.ExtractText() ?? "";

    private static string NpcName(uint npc)
    {
        var name = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.ENpcResident>().GetRowOrDefault(npc)?.Singular.ExtractText() ?? "";
        return name.Length == 0 ? L("the quest giver") : char.ToUpperInvariant(name[0]) + name[1..];
    }
}
