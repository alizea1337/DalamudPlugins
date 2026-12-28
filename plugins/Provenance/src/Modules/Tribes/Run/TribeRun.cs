using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Interface.ImGuiNotification;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Game.Quests;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Quests;
using Provenance.Core.Logic.Run;
using Provenance.Core.Workers;
using Provenance.Core.Workers.Gathering;
using Provenance.Core.Workers.Quests;
using Provenance.Modules.Tribes.Data;
using Provenance.Modules.Tribes.Game;
using Provenance.Modules.Tribes.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Tribes.Run;

/// <summary>
/// The allied society run: plan the day's dailies, get the crystals the crafting ones may need (bags, then retainers,
/// then gathering, else the quest is left out), then a tour of the givers. At each giver: the class change and the
/// accepts, then the visit's dailies as one batch (<see cref="TribeBatch"/>) with those of today already in the journal:
/// every one's objectives first, nearest next, each through the <see cref="QuestStepper"/> up to where only its report
/// is left; the crafting they ask for in one go (<see cref="Crafter"/>); then all the turn-ins, one giver's together.
/// The gathering is done at each quest's own nodes as one of its objectives (<see cref="Gatherer"/>); the fights are
/// the stepper's own, on the job a battle society's daily was accepted as, or for the Ixal's on the job under Settings,
/// Monster drops. A daily that fails or is left to the player doesn't stop the others: its turn-in is skipped. Dailies
/// left over from before the reset are a batch of their own (the game gives no new ones until they're handed in), done
/// from where the character is. After each visit the day is planned again: a visit can change the offers (a rank-up
/// day) and the allowances. A knock-out is handled as the order run does: back up, then the day is planned again, up
/// to the Security tab's limit; the daily that was under way is left to the player for today (it isn't fought a second
/// time). Ticked on the framework thread.
/// </summary>
/// <remarks>
/// Safety (Tribes build plan): nothing that's an addon callback is sent while the game has scene tasks pending
/// (<see cref="Scene.Busy"/>), only clicks on enabled buttons; the only Yes answered while accepting is the
/// game's own "Commence" question (Addon 102445); a quest offer that isn't the one picked is declined; the class the
/// visit takes the dailies on is put on before talking to the giver, and the stepper changes back to a quest's own class
/// after a crafting or gathering detour; /say and emotes are the stepper's (once, and one retry).
/// </remarks>
internal sealed unsafe partial class TribeRun : IActivity
{
    /// <summary>The run's steps; <see cref="Step.Unlock"/> is a society's unlock chain (<c>TribeRun.Unlock.cs</c>), never the dailies.</summary>
    private enum Step { Idle, Planning, Retainers, Gather, Tour, Unlock, Finished }
    /// <summary>
    /// A visit's parts: to the giver, the class, the accepts, then the batch (every daily's objectives, the crafting
    /// put off to one go, the turn-ins together), then leaving.
    /// </summary>
    private enum Visit { Travel, SwitchJob, Accept, Objectives, Crafts, Reports, Leave }

    /// <summary>Visits in one run at most (each plans the day again; a day has 12 allowances).</summary>
    private const int MaxVisits = 40;

    private readonly CoreContext core;
    private readonly TribesModule module;
    private readonly QuestStepper stepper;
    private readonly Defender defender;
    private readonly QuestTravel travel = new();
    private readonly Crafter crafter;
    private readonly Gatherer gatherer;
    private readonly RetainerRun retainers;
    private readonly RunLog log = new(keepRepeats: true);
    /// <summary>Quests the run gave up on today (Quest sheet row), with why: the plan leaves them out.</summary>
    private readonly Dictionary<uint, string> excluded = new();
    /// <summary>A failure while finishing yesterday's daily applies only to that instance of the quest.</summary>
    private readonly Dictionary<uint, string> excludedCarryovers = new();
    /// <summary>Givers the run couldn't get to (ENpc id), with why.</summary>
    private readonly Dictionary<uint, string> excludedGivers = new();
    /// <summary>Dailies left to the player that the player resumed without doing: they no longer hold the tour at their society.</summary>
    private readonly HashSet<uint> goOnWithout = new();
    /// <summary>The dailies the run paused for before going on to another society (<see cref="TribePlan.HoldsBefore"/>); a resume goes on without them.</summary>
    private List<uint>? heldAsked;
    /// <summary>Crystals already sought for the older dailies or for today's run. Each source is tried once per phase.</summary>
    private readonly HashSet<uint> fromRetainers = new();
    private readonly HashSet<uint> gatheredCrystals = new();
    private readonly BlockWatch journalWait = new();
    /// <summary>Crystals to have on hand while gathering them.</summary>
    private readonly Dictionary<uint, int> crystalWant = new();

    private Step step = Step.Idle;
    private DateTime waitUntil;
    private DateTime deadline;
    private int tries;
    /// <summary>When the run started, for the Security page's time limit.</summary>
    private DateTime started;
    private string? stopReason;
    private TribePlan plan = TribePlan.Empty;
    private string lastPlanLog = "";
    private string lastPlanLine = "";

    // The visit.
    private TribeVisit? visit;
    private Visit visitStep;
    private Visit afterTravel;
    private readonly List<PlannedQuest> acceptedHere = new();
    /// <summary>The visit's dailies already in the journal when it began (they join the batch with the accepts).</summary>
    private List<PlannedQuest> journalAtVisit = new();
    /// <summary>The visit's dailies done together: all objectives, then all turn-ins (null before the accepts are over).</summary>
    private TribeBatch? batch;
    private readonly Dictionary<uint, PlannedQuest> batchQuests = new();
    /// <summary>The batch's crafting in one go: the classes still to do, and the one under way.</summary>
    private readonly Queue<IReadOnlyList<BatchCraft>> craftGroups = new();
    private IReadOnlyList<BatchCraft>? craftGroup;
    private readonly HashSet<uint> skippedHere = new();
    /// <summary>
    /// The plan's visits taken into this one for their accepts (<see cref="VisitChain"/>: the same giver on another
    /// class, the society's givers close by), so their dailies are one batch.
    /// </summary>
    private readonly List<TribeVisit> chainedVisits = new();
    private PlannedQuest? pendingAccept;
    private DateTime pendingSince;
    /// <summary>It waits on a Yes to the "Commence" question alone: an offer window that comes after it still gets its Accept.</summary>
    private bool pendingByQuestion;
    private int visits;
    private int progressAtVisit;
    /// <summary>Trips back to the giver while accepting, this visit (one that isn't found where the data puts them ends it).</summary>
    private int giverTrips;
    /// <summary>The run's own trip waits while the defender fights (it's started again afterwards).</summary>
    private bool defending;
    /// <summary>Where the batch's crafting in one go is done (the first turn-in's giver), while on the way there.</summary>
    private BatchTurnIn? craftTrip;
    /// <summary>Dailies left over from before the reset when the visit began (a new one found on the way plans the day again).</summary>
    private HashSet<uint> leftoversAtVisit = new();
    /// <summary>The visit ends to plan again, not for want of progress: its quests aren't left out.</summary>
    private bool replanning;

    /// <summary>Trips back to the giver while accepting, per visit, before the giver is given up on for the day.</summary>
    private const int MaxGiverTrips = 2;

    // The quest under way.
    private PlannedQuest? quest;
    private StepperState lastState;
    private bool crafting;
    private bool gathering;
    private bool yielding;
    private int equipTries;

    // Knock-outs (as the order run handles them).
    private int knockOuts;
    private bool knockedOut;
    private DateTime knockedOutAt;
    private DateTime revivedAt;
    /// <summary>A pause was asked for when the character went down: it lands once the character is back up.</summary>
    private bool pauseWhenUp;
    /// <summary>
    /// A Yes/No question that was already open when the character went down (a quest's own, left open mid-fight): not
    /// the game's question about getting back up, so it isn't answered. Held as its kind only, never the live text.
    /// </summary>
    private string? openWhenDown;
    /// <summary>While down: a question about getting back up was answered; a question left alone was noted.</summary>
    private bool answeredDown;
    private bool strangerNoted;

    /// <summary>Down this long without a question about getting back up to answer: the run stops, with the reason.</summary>
    private static readonly TimeSpan DownFor = TimeSpan.FromSeconds(90);
    /// <summary>Down this long whatever was answered: the run stops.</summary>
    private static readonly TimeSpan DownAtMost = TimeSpan.FromMinutes(4);

    public TribeRun(CoreContext core, TribesModule module)
    {
        this.core = core;
        this.module = module;
        stepper = new QuestStepper(core, Log);
        defender = new Defender(core);
        crafter = new Crafter(core, Log);
        gatherer = new Gatherer(core, Log);
        retainers = new RetainerRun(core, Log);
    }

    // ------------------------------------------------------------------ as an activity

    string IActivity.Name => "tribes";
    string IActivity.BusyMessage => L("The allied society run is going; stop it first.");
    string? IActivity.StatusLine => Status;
    void IActivity.Stop(string? reason, bool problem, bool now) => Stop(reason, problem);
    void IActivity.Note(string text) => Log(text, true);

    /// <summary>Paused from outside (the character didn't stand up): as the Pause button, with the reason in the log.</summary>
    bool IActivity.PauseFor(string reason)
    {
        if (!Working) return false;
        Pause();
        if (!Paused && !Pausing) return false;
        Log(reason, true);
        return true;
    }
    bool IActivity.Pausable => !Stopping;
    /// <summary>Resumed from outside (another plugin over IPC): as the Resume button, with the reason in the log.</summary>
    bool IActivity.ResumeFor(string reason)
    {
        if (!Paused && !Pausing) return false;
        Resume();
        if (Paused || Pausing) return false;
        Log(reason, false);
        return true;
    }
    void IActivity.Unload() => Stop(L("Provenance was unloaded."), true);

    public bool Active => step is not (Step.Idle or Step.Finished);
    /// <summary>The run acts on its own right now: not paused, not waiting to get back up from a knock-out.</summary>
    public bool Working => Active && !Paused && !knockedOut;
    public bool Paused { get; private set; }
    public bool Pausing { get; private set; }
    /// <summary>Asked to stop: it stops once the item under way is finished.</summary>
    public bool Stopping => Active && stopReason != null;
    public string Status { get; private set; } = "";
    /// <summary>Why the run stopped, when it stopped on a problem.</summary>
    public string? Problem { get; private set; }
    /// <summary>What the player has to do before Resume (a step the run can't do, a question it won't answer); null otherwise.</summary>
    public string? Waiting { get; private set; }
    /// <summary>The wait is only a cutscene the options say to pause for.</summary>
    public bool WaitingForCutscene { get; private set; }
    public IReadOnlyList<CompactLine> Lines => log.Lines;
    /// <summary>Dailies finished since the run started.</summary>
    public int Completed { get; private set; }
    /// <summary>Dailies accepted since the run started.</summary>
    public int AcceptedCount { get; private set; }
    /// <summary>The plan the run goes by now (the rest of the day).</summary>
    public TribePlan Plan => plan;
    /// <summary>The society being visited, when there is one.</summary>
    public Tribe? Visiting => step == Step.Tour ? visit?.Tribe : null;
    /// <summary>The daily the stepper works on, when there is one.</summary>
    public TribeQuest? Doing => quest?.Quest;
    public QuestStepper Stepper => stepper;

    /// <summary>
    /// Skip cutscenes now (ECommons' AutoCutsceneSkipper, combined in Plugin.cs with the custom deliveries'): the stepper
    /// works on a quest and the options don't say to pause for them.
    /// </summary>
    public bool SkipCutscenesNow => Working && step is Step.Tour or Step.Unlock && stepper.SkipCutscenesNow;

    private TribeSettings Settings => core.Config.Tribes;
    private GameCatalog? Catalog => core.Plans.Catalog;

    // ------------------------------------------------------------------ start, stop, pause

    /// <summary>Starts the run; a reason when it can't.</summary>
    public string? Start()
    {
        if (Active) return null;
        if (core.Activities.Blocker(this) is { } busy) return busy;
        if (OtherPlugins.StartBlocker(lookFirst: true) is { } inTheWay) return inTheWay;
        if (!Services.ClientState.IsLoggedIn || Services.Objects.LocalPlayer == null) return L("Log in first.");
        if (Navigator.CantMove is { } cantMove) return cantMove;
        if (Catalog?.Tribes() is not { Tribes.Count: > 0 }) return L("Still reading the game data.");
        if (!Game.Tribes.Ready) return L("Your character's quest data isn't readable yet; try again in a moment.");
        var first = module.Planning.Build();
        if (first.Count == 0) return NothingToDo(first);
        // The framework tick checks older quests against their live objectives before deciding whether they need a craft.
        if (!first.HasCarryoverVisits && CraftingBlocker(first) is { } cantCraft) return cantCraft;

        core.Config.LastLoop = "tribes";
        // Tribes has been used: the hand watch may run from now on (when its option is on).
        Settings.Seen = true;
        core.Config.Save();
        ResetRun();
        plan = first;
        DebugLog.BeginSession("tribes");
        DebugLog.Write("tribes", $"run: goal {Settings.Goal?.ToString() ?? "automatic"} ({first.Goal}), left out [{string.Join(",", Settings.LeftOut)}], "
                                 + $"pause for cutscenes {Settings.PauseForCutscenes}, leave out /say {Settings.LeaveOutSay}, {Game.Tribes.AllowancesLeft} allowances, seed {Game.Tribes.Seed}, "
                                 + $"job {GameState.CurrentJob}, cutscene skipper hooked {Scene.CutsceneSkipperHooked?.ToString() ?? "unknown"}");
        var combat = core.Config.Combat;
        DebugLog.Write("tribes", $"fights: on the job a battle daily is accepted as; for a quest accepted as a crafter (the Ixal's) on job {combat.ClassJob} "
                                 + $"(gearset {(combat.ClassJob != 0 ? GameState.BestGearset(combat.ClassJob) + 1 : 0)}), chocobo {combat.Chocobo} stance {combat.ChocoboStance}, "
                                 + $"heal below {combat.HealBelow}%, knock-outs before the run stops {core.Config.Security.MaxKnockOuts}");
        Log("Started.", false);
        Go(Step.Planning);
        return null;
    }

    /// <summary>Why a plan with nothing in it can't start, in plain words.</summary>
    private static string NothingToDo(TribePlan p)
    {
        if (p.Blocked != null && !p.Quests.Any())
            return p.NeedsPlayerHandIn || Game.Tribes.AllowancesLeft > 0 ? p.Blocked : L($"No allowances left today; they come back at {Game.Tribes.NextReset:HH:mm}.");
        var reasons = p.LeftOut.Select(l => $"{l.Quest.Name}: {l.Reason}").Take(3).ToList();
        if (reasons.Count == 0 && p.Notices.Count > 0) reasons.AddRange(p.Notices.Select(n => $"{n.Tribe.Name}: {n.Text}").Take(2));
        if (reasons.Count == 0) return L("Nothing the run can do today: no society is unlocked and ticked, or today's dailies are done.");
        var reasonList = string.Join("; ", reasons);
        return L($"Nothing the run can do today ({reasonList}).");
    }

    /// <summary>A fresh run's state, for the dailies (<see cref="Start"/>) and for an unlock (<see cref="StartUnlock"/>).</summary>
    private void ResetRun()
    {
        log.Clear();
        excluded.Clear();
        excludedCarryovers.Clear();
        excludedGivers.Clear();
        goOnWithout.Clear();
        heldAsked = null;
        playStarts.Clear();
        fromRetainers.Clear();
        gatheredCrystals.Clear();
        crystalWant.Clear();
        journalWait.Reset();
        Problem = null;
        Waiting = null;
        WaitingForCutscene = false;
        Completed = AcceptedCount = 0;
        started = DateTime.UtcNow;
        visits = 0;
        replanning = false;
        visit = null;
        SetBatch(null);
        quest = null;
        unlock = null;
        crafting = gathering = false;
        Paused = Pausing = false;
        stopReason = null;
        knockOuts = 0;
        knockedOut = false;
        pauseWhenUp = false;
        lastPlanLog = lastPlanLine = "";
        LastUnlock = null;
        plan = TribePlan.Empty;
        Travel.AdvancedUnstuck = core.Config.Security.AdvancedUnstuck;
        Travel.StuckAfter = TimeSpan.FromSeconds(Math.Clamp(core.Config.Security.StuckSeconds, 3, 30));
    }

    /// <summary>Stops: right away, except mid-craft, where the item under way is finished first (its materials would be lost).</summary>
    public void Stop(string? reason = null, bool problem = false)
    {
        core.HandInSkipper.End();
        if (!Active) return;
        reason ??= L("Stopped.");
        if (crafting && crafter.FinishingCraft && !problem && !Paused)
        {
            stopReason = reason;
            // The stop takes the place of a pause asked for before it: taking that one back would undo the stop.
            Pausing = false;
            crafter.RequestPause(stopping: true);
            Status = L("Stopping after this craft");
            return;
        }
        Finish(reason, problem);
    }

    /// <summary>Pauses after the item being crafted, the node being gathered or the retainer open; otherwise right away.</summary>
    public void Pause()
    {
        // A stop on its way ends the run at the end of this craft: a pause would lose it.
        if (!Active || Paused || Pausing || Stopping) return;
        core.HandInSkipper.End();
        if (crafting && crafter.Started && !crafter.Finished)
        {
            crafter.RequestPause();
            Pausing = true;
            Status = L("Pausing after this craft");
            Log(L("Pause asked for; finishing the item being crafted first."), false);
            return;
        }
        if ((gathering || step == Step.Gather) && (gatherer.OnNode || Services.Condition[ConditionFlag.Gathering]))
        {
            Pausing = true;
            Status = L("Pausing after this node");
            Log(L("Pause asked for; finishing the node first."), false);
            return;
        }
        if (step == Step.Retainers)
        {
            retainers.RequestPause();
            Pausing = true;
            Status = L("Pausing after this retainer");
            return;
        }
        // Mid-fight: the enemy being fought is finished first (stopping there would leave it on the character).
        if (step is Step.Tour or Step.Unlock && quest != null && stepper.MidFight)
        {
            stepper.HoldAfterFight = true;
            Pausing = true;
            Status = L("Pausing after this fight");
            Log(L("Pause asked for; finishing the enemy being fought first."), false);
            return;
        }
        if (quest == null && (defender.Fighting || defender.Attacked))
        {
            Pausing = true;
            Status = L("Pausing after this fight");
            Log(L("Pause asked for; finishing the fight first."), false);
            return;
        }
        PauseNow();
    }

    private void PauseNow()
    {
        play?.Clock.Pause(DateTime.UtcNow);
        travel.Cancel();
        stepper.Pause();
        if (gathering || step == Step.Gather) gatherer.Pause();
        defender.Reset();
        Navigator.Stop();
        Pausing = false;
        Paused = true;
        Status = L("Paused");
        Log(L("Paused.") + WaitingNote(), false);
    }

    /// <summary>Carries on where it paused: the quest's step (after the player did it), the craft, the node, the trip.</summary>
    public void Resume()
    {
        if (!Active || !(Paused || Pausing)) return;
        if (rankPrompt != null) _ = RunRankAction(ResumeOnFrame);
        else ResumeOnFrame();
    }

    private void ResumeOnFrame()
    {
        if (!Active || !(Paused || Pausing) || rankPrompt != null && !CanResumeReports()) return;
        journalWait.Reset();
        var wasPaused = Paused;
        Paused = Pausing = false;
        Waiting = null;
        WaitingForCutscene = false;
        Log(L("Resumed."), false);
        if (heldAsked != null)
        {
            // Resumed with the daily still open: the player lets the run go on to the other societies without it.
            goOnWithout.UnionWith(heldAsked);
            heldAsked = null;
        }
        if (rankTrip != null) return;
        if (play != null) { ResumePlay(wasPaused); return; }
        // Between the unlock's quests (after a stop inside one, or a knock-out): the chain's next quest, judged again.
        // Paused while down: the knock-out goes on being handled (its time limits from now: the pause wasn't the game's), and
        // pauses again once back up.
        // Otherwise the next frame's tick judges the chain again and starts its next quest (not from the click's draw).
        if (unlock != null)
        {
            if (knockedOut) knockedOutAt = DateTime.UtcNow;
            unlock.RankSince = default;
            Wait(0.1);
            return;
        }
        if (rankPrompt != null)
        {
            // Re-read accepted quests, offers, rank and allowances, including anything done while paused.
            AfterVisit();
            return;
        }
        if (!wasPaused)
        {
            // Never mind the pause asked for.
            if (crafting) crafter.Resume();
            if (step == Step.Retainers) retainers.Resume();
            stepper.HoldAfterFight = false;
            return;
        }
        equipTries = 0;
        if (stepper.State == StepperState.WaitingForUser || stepper.Paused) stepper.Resume();
        if (crafting && crafter.IsPaused) crafter.Resume();
        if (gathering || step == Step.Gather) gatherer.Resume();
        if (step == Step.Retainers) retainers.Resume();
        if (step == Step.Tour && visitStep == Visit.Travel && visit != null) TravelToGiver(afterTravel);
        else if (step == Step.Tour && visitStep == Visit.Crafts && craftTrip != null) GoToCraft(craftTrip);
        // The visit's step afresh: its tries and its time limit start over (a long pause isn't a giver that doesn't answer).
        else if (step == Step.Tour && visit != null && visitStep is Visit.SwitchJob or Visit.Accept or Visit.Leave) To(visitStep);
        Wait(0.3);
    }

    private void Finish(string reason, bool problem)
    {
        reason += WaitingNote();
        defender.Reset();
        Paused = Pausing = false;
        crafter.Release("the run ended");
        Waiting = null;
        WaitingForCutscene = false;
        stepper.Stop();
        travel.Cancel();
        if (step == Step.Retainers) retainers.Cancel();
        gatherer.Pause();
        gatherer.Stop();
        crafting = gathering = false;
        quest = null;
        visit = null;
        SetBatch(null);
        if (problem)
        {
            Problem = reason;
            Notify(reason, true);
        }
        Log(reason, problem);
        Status = problem ? L($"Stopped: {reason}") : reason;
        DebugLog.Write("tribes", $"run ends: {Completed} done, {AcceptedCount} accepted, {visits} visits; given up on [{string.Join(", ", excluded.Select(e => $"{e.Key - 0x10000}: {e.Value}"))}]");
        unlock = null;
        step = Step.Finished;
    }

    /// <summary>
    /// The player has to do something (a step the run can't do, a question it won't answer, a craft that couldn't
    /// start): the run pauses, says what, and Resume carries on after it.
    /// </summary>
    /// <param name="logged">The stepper already wrote it to the run's log.</param>
    private void AwaitUser(string what, bool cutscene = false, bool logged = false)
    {
        play?.Clock.Pause(DateTime.UtcNow);
        travel.Cancel();
        // A step nearer that flies lands first (cut short, the mount drops wherever it is): its trip's own limits bound it.
        if (!Travel.OwnTripLanding) Interact.StopApproach();
        if (gathering || step == Step.Gather) gatherer.Pause();
        defender.Reset();
        Paused = true;
        Pausing = false;
        var note = WaitingNote();
        Waiting = what + note;
        WaitingForCutscene = cutscene;
        Status = cutscene ? L("Paused for the cutscene") : L("Waiting for you");
        DebugLog.Write("tribes", $"[!] waiting for the player{(quest != null ? $" ({quest.Quest.Number})" : "")}: {what}");
        if (!logged) Log(what + note, !cutscene);
        else if (note.Length > 0) Log(note.Trim(), false);
        Notify(cutscene ? L("Paused for a quest cutscene; Resume on the Tribes page carries on.") + note : what + note, !cutscene);
    }

    /// <summary>
    /// The society dailies in the journal that are done and wait to be handed in, per giver, for every message when the
    /// run stops, pauses or waits (" 2 dailies are done and waiting to be handed in at Fibubb Gah."); empty when there
    /// are none. From the journal (at the report, nothing left to make or gather there), or the batch's own count.
    /// </summary>
    private string WaitingNote()
    {
        if (Catalog?.Tribes() is not { } data) return "";
        // Dailies only: a rank or unlock quest at its hand-in isn't one.
        bool AtReport(AcceptedTribeQuest a)
            => a.Quest.IsDaily
               && (batch?.Quests.Any(b => b.Quest == a.Quest.RowId && b.State == BatchState.AtReport) == true
                   || QuestSteps.Sequence(a.Quest.RowId) == 255 && QuestSteps.Script(a.Quest.RowId) is { } script && StepRules.ReportOnly(script, 255, a.AcceptClassJob));
        var parts = Game.Tribes.Accepted(data).Where(AtReport).GroupBy(a => a.Quest.TurnIn)
            .Select(g => g.Count() == 1
                ? L($"{g.Count()} daily is done and waiting to be handed in at {GiverName(g.Key)}.")
                : L($"{g.Count()} dailies are done and waiting to be handed in at {GiverName(g.Key)}."))
            .ToList();
        return parts.Count > 0 ? " " + string.Join(" ", parts) : "";
    }

    private string GiverName(uint npc)
        => visit?.Tribe.Givers.FirstOrDefault(g => g.NpcId == npc)?.Name
           ?? Catalog?.Tribes()?.Tribes.SelectMany(t => t.Givers).FirstOrDefault(g => g.NpcId == npc)?.Name
           ?? L("the giver");

    public void Tick()
    {
        if (!Active) return;
        if (!Services.ClientState.IsLoggedIn && (plan.HasCarryoverVisits || plan.NeedsPlayerHandIn || replanning))
        {
            Finish(L("Logged out while finishing dailies from before the reset."), false);
            return;
        }
        if (!Services.ClientState.IsLoggedIn && unlock != null)
        {
            Finish(L("Logged out; the unlock stopped. Press Unlock again to carry on."), false);
            return;
        }
        if (Paused) return;
        try
        {
            if (HandleKnockOut()) return;
            if (stopReason != null || Pausing && crafting)
            {
                crafter.Tick();
                if (!(crafter.IsPaused || crafter.Finished)) return;
                if (stopReason is { } reason) { stopReason = null; Finish(reason, false); return; }
                // The pause lands after the craft: a rank quest's play clock stops here too.
                play?.Clock.Pause(DateTime.UtcNow);
                Pausing = false;
                Paused = true;
                Status = L("Paused");
                Log(L("Paused.") + WaitingNote(), false);
                return;
            }
            if (Pausing && step == Step.Retainers)
            {
                retainers.Tick();
                if (retainers.IsPaused || retainers.Finished) PauseNow();
                return;
            }
            if (Pausing && (gathering || step == Step.Gather))
            {
                gatherer.Tick();
                // It failed as it finished: a window it couldn't close is the player's now, anything else shows again on Resume.
                if (gatherer.NeedsReview) Stop(gatherer.Failure, problem: true);
                else if (gatherer.Failure != null || !gatherer.OnNode && !Services.Condition[ConditionFlag.Gathering]) PauseNow();
                return;
            }
            if (Pausing && step is Step.Tour or Step.Unlock && stepper.MidFight)
            {
                // The enemy being fought is finished, and whatever still attacks; the stepper starts on no other.
                TickStepper();
                return;
            }
            if (Pausing && defender.Ask == null && (defender.Fighting || defender.Attacked))
            {
                // A pause asked for mid-fight on the run's own work: the fight is finished first, and whatever still
                // attacks; it lands once nothing does (or the defender has to ask the player).
                defender.Tick(DateTime.UtcNow, false);
                return;
            }
            if (Pausing) { PauseNow(); return; }

            // The Security page's time limit. Not in the middle of a node, a hand-in or a fight (each has its own limits, after
            // which the run asks the player); an item being crafted is finished by Stop.
            var minutes = core.Config.Security.MaxRunMinutes;
            if (TribeTimeLimit.Reached(started, DateTime.UtcNow, minutes, busy: !crafting && QuestSteps.Busy))
            {
                Stop(L($"The run reached its time limit of {minutes} minutes (Security tab)."));
                return;
            }

            // Outside a quest's steps nothing else defends the character: the run's own work waits for the defender.
            if (OwnWork() && Defend()) return;

            if (play != null) { TickPlay(); return; }
            if (rankTrip != null) { TickRankTrip(); return; }

            // The stepper, the crafter and the gatherer need every frame.
            if (step == Step.Tour && visitStep is Visit.Objectives or Visit.Crafts or Visit.Reports) { TickBatch(); return; }
            if (step == Step.Gather) { TickGatherCrystals(); return; }
            if (step == Step.Retainers) { TickRetainers(); return; }
            if (DateTime.UtcNow < waitUntil) return;
            switch (step)
            {
                case Step.Planning: TickPlanning(); break;
                case Step.Tour: TickTour(); break;
                case Step.Unlock: TickUnlock(); break;
            }
        }
        catch (Exception e)
        {
            Services.Log.Error(e, "Allied society run tick failed");
            Finish(L($"Something went wrong: {e.Message}"), true);
        }
    }

    /// <summary>
    /// Knocked out: what the order run does. A moment for someone passing to raise, then what the game offers is taken
    /// (a raise, or the way back to the home point). Once back up, the day is planned again, without the daily that was
    /// under way: it's still in the journal, but a fight that was lost isn't fought again (it's left to the player for
    /// today). Past the Security tab's limit the run stops, with the reason; so it does when no way back up comes
    /// within <see cref="DownFor"/>. True while the character is down or just getting up.
    /// </summary>
    /// <remarks>
    /// Yes is answered only to the game's own questions about getting back up, known by their text
    /// (<see cref="Questions.KnockOut"/>). Any other question (a quest's own, which the stepper leaves open mid-fight, or
    /// a stranger's invite) isn't answered: with it in the way no question about getting back up may come, and the run
    /// stops after <see cref="DownFor"/>.
    /// </remarks>
    private bool HandleKnockOut()
    {
        var me = Services.Objects.LocalPlayer;
        var now = DateTime.UtcNow;
        if (me is { IsDead: true })
        {
            if (!knockedOut)
            {
                knockedOut = true;
                knockedOutAt = now;
                revivedAt = default;
                knockOuts++;
                var max = core.Config.Security.MaxKnockOuts;
                // Live question text can name another player (an invite, a raise): only its kind reaches the log.
                openWhenDown = QuestSteps.Question() is { } openText ? QuestWindowLog.Question(openText, QuestSteps.KnownQuestions) : null;
                answeredDown = false;
                strangerNoted = false;
                DebugLog.Write("tribes", $"[!] knocked out ({knockOuts} of {max}) in zone {Services.ClientState.TerritoryType}{(quest != null ? $", on {quest.Quest.Number}" : "")}, "
                                         + $"step {step}/{visitStep}, stepper {stepper.State} \"{stepper.Status}\""
                                         + (openWhenDown != null ? $", {openWhenDown}" : ""));
                foreach (var l in stepper.DescribeFight()) DebugLog.Write("tribes", "  " + l);
                // The daily under way isn't tried a second time today: what knocked the character out is still there. One
                // that had only its turn-in left isn't left to the player: the next plan turns it in with the others.
                var atReport = quest != null && batch?.Quests.FirstOrDefault(b => b.Quest == quest.Quest.RowId)?.State == BatchState.AtReport;
                if (unlock != null)
                {
                    // An unlock quest isn't left out of anything: the run pauses once back up, and Resume tries it again.
                    unlock.DownOn = play?.Quest.Name;
                    if (unlock.DownOn != null) Log(L($"You were knocked out during \"{unlock.DownOn}\"."), true);
                }
                else if (quest != null && atReport) Log(L($"Knocked out while handing in \"{quest.Quest.Name}\"; it's handed in after getting back up."), true);
                else if (quest != null)
                {
                    ExclusionsFor(quest)[quest.Quest.RowId] = L("You were knocked out during it; it's left to you today");
                    Log(L($"You were knocked out during \"{quest.Quest.Name}\"; it's left to you today."), true);
                }
                // Whatever was under way ends here.
                stepper.Stop();
                travel.Cancel();
                if (step == Step.Retainers) retainers.Cancel();
                StopGatherer();
                Navigator.Stop();
                crafting = gathering = false;
                var waiting = WaitingNote();
                quest = null;
                visit = null;
                SetBatch(null);
                defender.Reset();
                pauseWhenUp = Pausing;
                Pausing = false;
                if (stopReason is { } asked)
                {
                    stopReason = null;
                    Finish(asked, false);
                    return true;
                }
                if (knockOuts > max)
                {
                    Finish(L($"Knocked out {knockOuts} times; stopping.{waiting}"), true);
                    return true;
                }
                Status = L("Knocked out");
                if (unlock != null) Log(L($"Knocked out ({knockOuts} of {max}); getting back up."), true);
                else
                {
                    Log(L($"Knocked out ({knockOuts} of {max}); getting back up, then planning the day again."), true);
                    // Whatever part of a visit was under way is over (a Resume meanwhile finds no visit to go on with).
                    Go(Step.Planning);
                }
            }
            if (now - knockedOutAt > TimeSpan.FromSeconds(4) && now >= waitUntil && QuestSteps.Question() != null)
            {
                // Only the game's own questions about getting back up; anything else (a party invite, a quest's question
                // left open mid-fight) is left alone, and the limits below end the wait.
                switch (Questions.Answer(Questions.KnockOut))
                {
                    case QuestionAnswer.Answered:
                        answeredDown = true;
                        DebugLog.Write("tribes", "down: the game's own question about getting back up -> Yes");
                        Wait(1);
                        break;
                    case QuestionAnswer.Unclickable:
                        Finish(L($"Knocked out, and {Questions.UnclickableReason}. Get back up yourself, then start again."), true);
                        return true;
                    case QuestionAnswer.NotOurs when !strangerNoted:
                        strangerNoted = true;
                        DebugLog.Write("tribes", "[!] down: a question that isn't about getting back up is open; left alone");
                        break;
                }
            }
            if (!answeredDown && now - knockedOutAt > DownFor)
            {
                Finish(QuestSteps.Question() != null
                    ? L($"Knocked out, and the game didn't ask about getting back up within {DownFor.TotalSeconds:0} seconds: another question is in the way. Answer it and get back up yourself, then start again.")
                    : L($"Knocked out, and the game didn't ask about getting back up within {DownFor.TotalSeconds:0} seconds. Get back up yourself, then start again."), true);
                return true;
            }
            if (now - knockedOutAt > DownAtMost)
            {
                Finish(L($"Knocked out, and still down after {DownAtMost.TotalMinutes:0} minutes. Get back up yourself, then start again."), true);
                return true;
            }
            return true;
        }
        if (!knockedOut) return false;
        // On the way to the home point there's no character for a moment.
        if (me == null || QuestSteps.Loading)
        {
            revivedAt = default;
            return true;
        }
        if (revivedAt == default) revivedAt = now;
        if (now - revivedAt < TimeSpan.FromSeconds(4)) return true;
        knockedOut = false;
        revivedAt = default;
        if (unlock != null)
        {
            UnlockBackUp();
            return true;
        }
        Go(Step.Planning);
        if (pauseWhenUp)
        {
            // The pause asked for before the knock-out lands now; Resume plans the day again.
            pauseWhenUp = false;
            Log(L("Back up."), false);
            PauseNow();
            return true;
        }
        Log(L("Back up; planning the day again."), false);
        Wait(1);
        return false;
    }

    // ------------------------------------------------------------------ planning and crystals

    private static string? CraftingBlocker(TribePlan work)
        => work.Quests.Any(q => q.Crafts > 0) && Raphael.ExecutablePath() == null
            ? L("Provenance's crafting solver (raphael-cli.exe) is missing next to it, so the crafting dailies can't be done. Reinstalling Provenance brings it back.")
            : null;

    private void TickPlanning()
    {
        if (!Services.ClientState.IsLoggedIn)
        {
            Finish(L("You logged out."), false);
            return;
        }
        if (plan.WaitForJournal(QuestSteps.Loading, Game.Tribes.Ready))
        {
            WaitForJournal();
            return;
        }
        var next = module.Planning.Build(excluded, excludedGivers, excludedCarryovers, goOnWithout);
        if (plan.HasCarryoverVisits != next.HasCarryoverVisits)
        {
            fromRetainers.Clear();
            gatheredCrystals.Clear();
        }
        plan = next;
        NotePlan(plan);
        if (plan.Visits.Count == 0)
        {
            if (plan.NeedsPlayerHandIn)
            {
                AwaitUser(L($"{plan.Blocked} Then resume."));
                return;
            }
            Finish(Completed == 0 && AcceptedCount == 0
                ? NothingToDo(plan)
                : DoneText(), false);
            return;
        }
        // A society's daily is the player's to do: the run doesn't go on to another society while it's open (owner, 2026-12-20).
        if (plan.HoldsBefore(plan.Visits[0]) is { Count: > 0 } holds)
        {
            heldAsked = holds.Select(h => h.Quest.RowId).ToList();
            var names = string.Join(", ", holds.Select(h => $"\"{h.Quest.Name}\" ({h.Tribe.Name})"));
            var onTo = plan.Visits[0].Tribe.Name;
            DebugLog.Write("tribes", $"holding before {onTo}: left to the player [{string.Join(",", holds.Select(h => h.Quest.Number))}]");
            AwaitUser(holds.Count == 1
                ? L($"{names} is left to you. Do it, then resume. If you resume without doing it, the run goes on to {onTo}.")
                : L($"{names} are left to you. Do them, then resume. If you resume without doing them, the run goes on to {onTo}."));
            return;
        }

        var preparation = plan.ForPreparation();
        if (preparation.Quests.FirstOrDefault(q => q.Crafts == null) is { } pending)
        {
            WaitForJournal(L($"Checking the crafting objective for \"{pending.Quest.Name}\""),
                L($"The game still won't show the crafting objective for \"{pending.Quest.Name}\". Close any open dialogue and go to the quest area, or hand it in yourself, then resume."));
            return;
        }
        journalWait.Reset();
        if (CraftingBlocker(preparation) is { } cantCraft) { Finish(cantCraft, true); return; }
        // Crystals for the dailies we can work on now: bags first, then retainers, then gathering.
        var needs = module.Planning.Crystals(preparation).Where(n => n.Short > 0).ToList();
        if (needs.Count > 0)
        {
            DebugLog.Write("tribes", "crystals short: " + string.Join(", ", needs.Select(n => $"{n.ItemId} need {n.Needed}, have {n.OnHand}, retainers {n.Retainers}")));
            var fromThem = needs.Where(n => n.Retainers > 0 && !fromRetainers.Contains(n.ItemId)).ToList();
            if (fromThem.Count > 0 && RetainerWork(fromThem) is { Count: > 0 } work)
            {
                foreach (var n in fromThem) fromRetainers.Add(n.ItemId);
                Log(L($"Taking crystals from your retainers: {string.Join(", ", fromThem.Select(n => $"{Math.Min(n.Short, n.Retainers)} {Catalog!.ItemNamePlural(n.ItemId)}"))}."), false);
                retainers.Begin(work);
                Go(Step.Retainers);
                Status = L("Taking crystals from your retainers");
                return;
            }
            var toGather = needs.Where(n => !gatheredCrystals.Contains(n.ItemId) && CanGather(n.ItemId)).ToList();
            if (toGather.Count > 0)
            {
                crystalWant.Clear();
                foreach (var n in toGather)
                {
                    gatheredCrystals.Add(n.ItemId);
                    crystalWant[n.ItemId] = n.Needed;
                }
                Log(L($"Gathering crystals: {string.Join(", ", toGather.Select(n => $"{n.Short} {Catalog!.ItemNamePlural(n.ItemId)}"))}."), false);
                gatherer.Begin(toGather.Select(n => new GatherTarget(n.ItemId, Supply.Gather, n.Short, (uint)n.Needed)),
                    t => Math.Max(0, crystalWant.GetValueOrDefault(t.ItemId) - Game.Tribes.OnHand(t.ItemId)), () => new HashSet<uint>());
                Go(Step.Gather);
                Status = L("Gathering crystals");
                return;
            }
            // Still short: the dailies not accepted yet that the crystals don't cover are left out.
            if (LeaveOutShort(preparation)) { Wait(0.1); return; }
        }
        BeginVisit(plan.Visits[0]);
    }

    private string DoneText()
    {
        var left = Game.Tribes.AllowancesLeft;
        return Completed == 1 ? left == 1 ? L($"Done: {Completed} daily, {left} allowance left today.") : L($"Done: {Completed} daily, {left} allowances left today.")
            : left == 1 ? L($"Done: {Completed} dailies, {left} allowance left today.") : L($"Done: {Completed} dailies, {left} allowances left today.");
    }

    private void WaitForJournal(string? status = null, string? ask = null)
    {
        Status = status ?? L("Waiting for your quest journal to load");
        if (journalWait.Feed(true, "", DateTime.UtcNow)) AwaitUser(ask ?? L("Your quest journal is still unavailable. Wait for the area to load, then resume."));
        else Wait(0.5);
    }

    /// <summary>A gatherer of the player's can get the crystal somewhere (a node at its level, with a gearset).</summary>
    private bool CanGather(uint crystal)
        => Catalog!.GatherPoints(crystal).Any(p => PlanService.JobLevel(p.ClassJobId) >= p.Level && GameState.BestGearset(p.ClassJobId) >= 0
                                                    && Teleporter.CanReach(p.TerritoryId));

    /// <summary>
    /// Shares out the crystals on hand among the plan's crafting dailies in tour order, and leaves out the dailies to
    /// accept that come up short (a daily in the journal goes ahead: it may need fewer crafts than counted). True when
    /// something was left out.
    /// </summary>
    private bool LeaveOutShort(TribePlan p)
    {
        var have = p.Crystals().Keys.ToDictionary(id => id, Game.Tribes.OnHand);
        var any = false;
        foreach (var q in p.Quests)
        {
            var missing = q.Crystals.Where(c => have.GetValueOrDefault(c.ItemId) < c.Amount).ToList();
            if (missing.Count == 0 || q.Accepted)
            {
                foreach (var (id, amount) in q.Crystals) have[id] = Math.Max(0, have.GetValueOrDefault(id) - amount);
                continue;
            }
            var need = string.Join(L(" and "), missing.Select(c => $"{c.Amount} {Catalog!.ItemNamePlural(c.ItemId)}"));
            var haveText = string.Join(L(" and "), missing.Select(c => Game.Tribes.OnHand(c.ItemId).ToString("N0", CultureInfo.InvariantCulture)));
            var why = L($"Not enough crystals for its crafts: up to {need} (you have {haveText}), and no more could be taken from your retainers or gathered");
            excluded[q.Quest.RowId] = why;
            Log(L($"Left out \"{q.Quest.Name}\": {why}."), true);
            any = true;
        }
        return any;
    }

    /// <summary>What to take from which retainer for the crystals short (as the retainers were last seen).</summary>
    private List<(ulong Retainer, string Name, List<(uint Item, int Amount)> Items)> RetainerWork(List<CrystalNeed> needs)
    {
        var result = new Dictionary<ulong, (string Name, List<(uint, int)> Items)>();
        if (!Services.PlayerState.IsLoaded || RetainerCache.Counted(core.Config, Services.PlayerState.ContentId) is not { } all) return new();
        foreach (var n in needs)
        {
            var need = n.Short;
            foreach (var (id, stock) in all.Where(r => !RetainerCache.WouldNotOpen(r.Key)).OrderByDescending(r => r.Value.Items.GetValueOrDefault(n.ItemId)))
            {
                if (need <= 0) break;
                var have = stock.Items.GetValueOrDefault(n.ItemId);
                if (have <= 0) continue;
                var take = Math.Min(have, need);
                if (!result.TryGetValue(id, out var entry)) result[id] = entry = (stock.Name, new List<(uint, int)>());
                entry.Items.Add((n.ItemId, take));
                need -= take;
            }
        }
        return result.Select(kv => (kv.Key, kv.Value.Name, kv.Value.Items)).ToList();
    }

    private void TickRetainers()
    {
        if (DateTime.UtcNow < waitUntil) return;
        retainers.Tick();
        Status = retainers.Status;
        if (!retainers.Finished) return;
        if (retainers.Failure is { } why) Log(L($"Retainers: {why}"), true);
        // The others are asked for what a skipped one held. It ends: each round needs a retainer skipped for the first time.
        else if (retainers.Skipped) fromRetainers.Clear();
        Go(Step.Planning);
    }

    private void TickGatherCrystals()
    {
        gatherer.Tick();
        Status = gatherer.Status;
        if (gatherer.NeedsReview) { Stop(gatherer.Failure, problem: true); return; }
        if (gatherer.Failure is { } why)
        {
            Log(L($"Gathering crystals: {why}"), true);
            StopGatherer();
            Go(Step.Planning);
            return;
        }
        var done = crystalWant.All(kv => Game.Tribes.OnHand(kv.Key) >= kv.Value);
        // Only closed timed nodes for what's left: no waiting for their window.
        if (!done && gatherer.Waiting && !gatherer.WaitingToRetry && !gatherer.OnNode)
        {
            Log(L("No node for the crystals left is up now; going on with what's in the bags."), true);
            StopGatherer();
            Go(Step.Planning);
            return;
        }
        if (!done || gatherer.OnNode || gatherer.UpkeepBusy || Services.Condition[ConditionFlag.Gathering]) return;
        StopGatherer();
        Log(L("Gathered the crystals."), false);
        Go(Step.Planning);
    }

    private void StopGatherer()
    {
        gatherer.Pause();
        gatherer.Stop();
    }

    /// <summary>Writes the plan to the debug log when it changed, and a line of it to the run's log.</summary>
    private void NotePlan(TribePlan p)
    {
        var lines = new List<string>
        {
            $"plan: goal {p.Goal}, {p.Allowances} allowances, {p.ToAccept} to accept, {p.Count} in all" + (p.Blocked != null ? $", no new dailies: {p.Blocked}" : ""),
        };
        foreach (var v in p.Visits)
            lines.Add($"  visit {v.Tribe.Name}, giver {v.Giver.NpcId} ({v.Giver.Name}) as {ClassJobs.Abbreviation(v.ClassJob)}: "
                      + string.Join("; ", v.Quests.Select(q => $"{q.Quest.Number} \"{q.Quest.Name}\"" + (q.Accepted ? $" in the journal as {ClassJobs.Abbreviation(q.ClassJob)}{(q.Leftover ? ", left over" : "")}" : "")
                                                               + (q.Crystals.Count > 0 ? $", crystals {string.Join("+", q.Crystals.Select(c => $"{c.Amount}x{c.ItemId}"))}" : ""))));
        foreach (var l in p.LeftOut) lines.Add($"  left out {l.Quest.Number} \"{l.Quest.Name}\" ({l.Tribe.Name}): {l.Reason}");
        foreach (var n in p.Notices) lines.Add($"  notice {n.Tribe.Name}: {n.Text}");
        var text = string.Join("\n", lines);
        if (text == lastPlanLog) return;
        lastPlanLog = text;
        foreach (var l in lines) DebugLog.Write("tribes", l);

        if (p.Count == 0) return;
        var visited = string.Join(", ", p.Visits.GroupBy(v => v.Tribe.Id).Select(g => $"{g.First().Tribe.Name} ({g.Sum(v => v.Quests.Count)})"));
        var summary = p.Count == 1 ? L($"Plan: {p.Count} daily ({p.ToAccept} to accept) at {visited}.") : L($"Plan: {p.Count} dailies ({p.ToAccept} to accept) at {visited}.");
        if (summary == lastPlanLine) return;
        lastPlanLine = summary;
        Log(summary, false);
    }

    // ------------------------------------------------------------------ the tour

    private void BeginVisit(TribeVisit v)
    {
        if (++visits > MaxVisits)
        {
            Finish(L($"Stopped after {MaxVisits} visits: something keeps the dailies from getting done (see the log)."), true);
            return;
        }
        visit = v;
        acceptedHere.Clear();
        SetBatch(null);
        batchQuests.Clear();
        skippedHere.Clear();
        chainedVisits.Clear();
        chainedVisits.Add(v);
        pendingAccept = null;
        quest = null;
        tries = 0;
        giverTrips = 0;
        replanning = false;
        leftoversAtVisit = Leftovers();
        progressAtVisit = Completed + AcceptedCount;
        journalAtVisit = v.InJournal.ToList();
        var parts = new List<string>();
        if (v.ToAccept.Any())
            {
            var acceptNames = string.Join(", ", v.ToAccept.Select(q => $"\"{q.Quest.Name}\""));
            parts.Add(L($"accept {acceptNames} as {ClassJobs.Abbreviation(v.ClassJob)}"));
        }
        if (v.InJournal.Any())
            {
            var finishNames = string.Join(", ", v.InJournal.Select(q => $"\"{q.Quest.Name}\""));
            parts.Add(L($"finish {finishNames}"));
        }
        var partList = string.Join("; ", parts);
        Log(L($"To {v.Giver.Name} ({v.Tribe.Name}): {partList}."), false);
        DebugLog.Write("tribes", $"visit {visits}: {v.Tribe.Name} giver {v.Giver.NpcId} in {v.Giver.Territory} at {v.Giver.Position.X:0},{v.Giver.Position.Y:0},{v.Giver.Position.Z:0}, "
                                 + $"class {v.ClassJob}, to accept [{string.Join(",", v.ToAccept.Select(q => q.Quest.Number))}], in the journal [{string.Join(",", v.InJournal.Select(q => q.Quest.Number))}]");
        Go(Step.Tour);
        // Nothing to accept (dailies in the journal only): no trip to the giver first, the batch starts from here.
        if (!v.ToAccept.Any()) StartBatch();
        else TravelToGiver(Visit.SwitchJob);
    }

    private void TravelToGiver(Visit then)
    {
        defending = false;
        // No visit under way (it ended with a knock-out): the day is planned again.
        if (visit == null)
        {
            Go(Step.Planning);
            return;
        }
        var g = visit.Giver;
        afterTravel = then;
        visitStep = Visit.Travel;
        travel.OnFoot = travel.NoFly = travel.KeepMount = false;
        // A giver without a Level row has no known height. The trip follows the live giver once in sight.
        travel.GoTo(g.Name, g.Territory, g.Position, StepRules.TalkWithin, null, knownHeight: g.Position != Vector3.Zero, giver: g.NpcId);
        Status = L($"On the way to {g.Name}");
    }

    /// <summary>On to a part of the visit: its tries start over, with a time limit (a short one for leaving).</summary>
    private void To(Visit next)
    {
        visitStep = next;
        tries = 0;
        deadline = DateTime.UtcNow.AddSeconds(next == Visit.Leave ? 20 : 90);
    }

    private void TickTour()
    {
        if (visit == null) { Go(Step.Planning); return; }
        switch (visitStep)
        {
            case Visit.Travel: TickTravel(); return;
            case Visit.SwitchJob: TickSwitchJob(); return;
            case Visit.Accept: TickAccept(); return;
            case Visit.Leave: TickLeave(); return;
        }
    }

    /// <summary>
    /// The run's own work outside a quest's steps: a trip to a giver or to the crafting spot, the class change, the
    /// accepts and leaving at the giver, and the planning between visits. Nothing else defends the character then.
    /// </summary>
    private bool OwnWork()
        => rankTrip != null || play is { Phase: not PlayPhase.Play } || step == Step.Planning || step == Step.Unlock && play == null
           || step == Step.Tour && (visitStep is Visit.Travel or Visit.SwitchJob or Visit.Accept or Visit.Leave
                                    || visitStep == Visit.Crafts && craftTrip != null && !crafting);

    /// <summary>
    /// What attacks during the run's own work is fought first (<see cref="Defender"/>): the work stops for it, and goes
    /// on once nothing attacks (a trip starts again; a part of the visit gets its time limit afresh, so a fight never
    /// drops a giver's dailies). On a trip on the ground in this zone, on one's own mount, it rides on for a while first.
    /// True while the work waits.
    /// </summary>
    private bool Defend()
    {
        if (travel.AtPortal) return false;
        var here = Services.ClientState.TerritoryType;
        // A trip on the ground in this zone may go on in combat; not at a teleport or an aethernet hop (to get there or
        // unstuck), which the game refuses in combat: the trip would fail and the giver be dropped.
        var ground = step == Step.Tour && !travel.Hopping
                     && (visitStep == Visit.Travel && visit?.Giver.Territory == here || visitStep == Visit.Crafts && craftTrip?.Spot?.Territory == here);
        if (defender.Tick(DateTime.UtcNow, ground))
        {
            if (!defending)
            {
                defending = true;
                travel.Cancel();
                DebugLog.Write("tribes", $"attacked or in combat during the run's own work ({step}/{visitStep}): that comes first");
            }
            Status = defender.Status;
            if (defender.Ask is { } ask)
            {
                defending = false;
                AwaitUser(ask);
            }
            return true;
        }
        if (!defending) return false;
        defending = false;
        DebugLog.Write("tribes", $"nothing attacks any more: on with {step}/{visitStep}");
        if (step == Step.Tour && visit != null)
        {
            if (visitStep == Visit.Travel) TravelToGiver(afterTravel);
            else if (visitStep == Visit.Crafts && craftTrip != null) GoToCraft(craftTrip);
            else if (visitStep is Visit.SwitchJob or Visit.Accept or Visit.Leave) To(visitStep);
        }
        return true;
    }

    private void TickTravel()
    {
        if (QuestSteps.InCutscene) { Wait(0.5); return; }
        var g = visit!.Giver;
        travel.Tick();
        Status = travel.Status;
        if (travel.Current == QuestTravel.State.Failed)
        {
            var why = L($"Couldn't get to {g.Name}: {travel.Failure}");
            excludedGivers[g.NpcId] = why;
            // Back to a giver after accepting there: the dailies already accepted are done, as when the talk fails.
            if (acceptedHere.Count > 0)
            {
                FailAccepts(travel.Failure ?? why);
                return;
            }
            Log(why, true);
            visit = null;
            SetBatch(null);
            Go(Step.Planning);
            Wait(1);
            return;
        }
        if (travel.Current != QuestTravel.State.Arrived) return;
        if (afterTravel == Visit.SwitchJob && !visit.ToAccept.Any()) StartBatch();
        else To(afterTravel);
    }

    /// <summary>The visit's class on before talking to the giver: the dailies lock to the class they're accepted on.</summary>
    private void TickSwitchJob()
    {
        var job = visit!.ClassJob;
        if (GameState.CurrentJob == job)
        {
            To(Visit.Accept);
            return;
        }
        if (DateTime.UtcNow > deadline) { FailAccepts(L($"couldn't change to {ClassJobs.Abbreviation(job)} (the game stayed busy)")); return; }
        if (GameState.InCraftingStance) { Interact.Close("RecipeNote"); Wait(1); return; }
        if (QuestSteps.Busy) { Wait(0.5); return; }
        if (Services.Condition[ConditionFlag.Mounted])
        {
            if (QuestTravel.FlyingToGiver) TravelToGiver(Visit.SwitchJob);
            else { QuestSteps.GetOff(); Wait(1.5); }
            return;
        }
        var set = GameState.BestGearset(job);
        if (set < 0) { FailAccepts(L($"there's no gearset for {ClassJobs.Abbreviation(job)} to change to")); return; }
        if (++tries > 3) { FailAccepts(L($"couldn't change to {ClassJobs.Abbreviation(job)}")); return; }
        DebugLog.Write("tribes", $"changing to gearset {set + 1} ({ClassJobs.Abbreviation(job)}) to accept");
        GameState.EquipGearset(set);
        Status = L($"Changing to {ClassJobs.Abbreviation(job)}");
        Wait(2);
    }

    private Dictionary<uint, string> ExclusionsFor(PlannedQuest q) => q.Leftover ? excludedCarryovers : excluded;

    /// <summary>The dailies to accept here couldn't be: left out for today, and on.</summary>
    private void FailAccepts(string why)
    {
        var text = L($"{visit!.Giver.Name}: {why}");
        foreach (var q in visit.ToAccept.Where(q => !QuestSteps.Accepted(q.Quest.RowId))) excluded.TryAdd(q.Quest.RowId, Capital(why));
        Log(text, true);
        StartBatch();
    }

    private static readonly Lazy<string> DailyListTitle = new(() =>
        StepRules.Normal(Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Addon>().GetRowOrDefault(102442)?.Text.ExtractText() ?? ""));

    /// <summary>
    /// At the giver: talk, pick each planned daily in its "Daily Quests" list, accept it (declining any other offer),
    /// and answer the game's own "Commence" question for a planned daily; anything else is the player's. The class is
    /// checked again right before Accept and Commence (a daily locks to the class it's accepted on).
    /// </summary>
    private void TickAccept()
    {
        var v = visit!;
        var g = v.Giver;
        if (Scene.Busy)
        {
            // Scene tasks pending: wait, but not past the step's time limit.
            if (DateTime.UtcNow > deadline) { FailAccepts(L("the game stayed busy at the giver")); return; }
            Wait(0.2);
            return;
        }
        if (GameState.CurrentJob != v.ClassJob && !QuestSteps.Busy && Interact.Menu() == null && Interact.Ready("JournalAccept") == null
            && Interact.Ready("SelectYesno") == null)
        {
            To(Visit.SwitchJob);
            return;
        }
        Status = L($"Accepting dailies from {g.Name}");

        // A daily just accepted: count it.
        if (pendingAccept is { } p)
        {
            if (QuestSteps.Accepted(p.Quest.RowId))
            {
                acceptedHere.Add(p);
                AcceptedCount++;
                Log(L($"Accepted \"{p.Quest.Name}\" as {ClassJobs.Abbreviation(GameState.CurrentJob)}."), false);
                DebugLog.Write("tribes", $"accepted {p.Quest.Number} as {GameState.CurrentJob} (accept class {QuestSteps.AcceptJob(p.Quest.RowId)}), {Game.Tribes.AllowancesLeft} allowances left");
                pendingAccept = null;
                tries = 0;
            }
            else if (DateTime.UtcNow - pendingSince > TimeSpan.FromSeconds(10)) pendingAccept = null;
        }

        // The journal or the giver's list can reveal a carryover before the quest offer opens.
        if (Leftovers().Except(leftoversAtVisit).ToList() is { Count: > 0 } left)
        {
            ReplanForLeftovers(left);
            return;
        }

        if (Interact.Ready("JournalAccept") != null)
        {
            var title = StepRules.Normal(TribeData.CleanName(QuestSteps.OfferTitle() ?? ""));
            var mine = v.ToAccept.FirstOrDefault(q => !QuestSteps.Accepted(q.Quest.RowId)
                                                      && StepRules.Normal(TribeData.CleanName(q.Quest.Name)).Equals(title, StringComparison.CurrentCultureIgnoreCase));
            if (mine != null && QuestSteps.OfferRefusals().Any(r => TribeLeftovers.IsCarryoverReason(r, QuestSteps.PreviousDayRequirement)))
            {
                ReplanForLeftovers(Leftovers(giverBlocked: true));
                return;
            }
            if (DateTime.UtcNow >= deadline)
            {
                AwaitUser(mine == null
                    ? L("Close the unplanned quest offer, then resume.")
                    : L($"The game hasn't accepted \"{mine.Quest.Name}\". Check the quest window, then resume."));
                return;
            }
            if (mine == null || Game.Tribes.AllowancesLeft <= 0)
            {
                if (QuestSteps.Decline())
                    DebugLog.Write("tribes", $"offer \"{title}\" declined ({(mine == null ? "not in the plan" : "no allowances left")})");
                if (mine != null) { FailAccepts(L("no allowances are left")); return; }
                Wait(1);
                return;
            }
            // Not on the visit's class (changed meanwhile): declined, and the class put on first.
            if (GameState.CurrentJob != v.ClassJob)
            {
                if (QuestSteps.Decline())
                {
                    DebugLog.Write("tribes", $"offer \"{title}\" declined: on {GameState.CurrentJob}, not {v.ClassJob}");
                    To(Visit.SwitchJob);
                }
                Wait(1);
                return;
            }
            if ((pendingAccept == null || pendingByQuestion) && QuestSteps.Accept())
            {
                DebugLog.Write("tribes", $"accept \"{title}\"");
                pendingAccept = mine;
                pendingSince = DateTime.UtcNow;
                pendingByQuestion = false;
            }
            Wait(1);
            return;
        }

        if (QuestSteps.Question() is { } question)
        {
            // "Commence “…”?" for a daily of this visit's plan, on the visit's class: Yes. Anything else is the player's.
            var commenced = StepRules.Filled(question, QuestSteps.CommenceQuestion);
            var planned = commenced == null ? null
                : v.ToAccept.FirstOrDefault(q => !QuestSteps.Accepted(q.Quest.RowId)
                                                 && StepRules.Normal(TribeData.CleanName(q.Quest.Name)).Equals(StepRules.Normal(TribeData.CleanName(commenced)), StringComparison.CurrentCultureIgnoreCase));
            if (planned != null && GameState.CurrentJob == v.ClassJob)
            {
                if (DateTime.UtcNow >= deadline) { AwaitUser(L($"The game hasn't accepted \"{planned.Quest.Name}\". Check the quest window, then resume.")); return; }
                if (QuestSteps.Yes())
                {
                    DebugLog.Write("tribes", $"commence \"{commenced}\" -> Yes");
                    // Asked without an Accept before it: the daily is counted from here.
                    if (pendingAccept == null)
                    {
                        pendingAccept = planned;
                        pendingSince = DateTime.UtcNow;
                        pendingByQuestion = true;
                    }
                }
                Wait(0.8);
                return;
            }
            if (planned != null)
            {
                // Not on the visit's class (changed meanwhile): No, and the class put on first.
                DebugLog.Write("tribes", $"commence \"{commenced}\" -> No: on {GameState.CurrentJob}, not {v.ClassJob}");
                Interact.No();
                To(Visit.SwitchJob);
                Wait(1);
                return;
            }
            // Live question text can name another player (a party invite): it reaches no log, chat line or report.
            DebugLog.Write("tribes", $"[!] {(commenced != null ? "a daily not in the plan in the commence question" : QuestWindowLog.Question(question, QuestSteps.KnownQuestions))} while accepting");
            AwaitUser(L("The game asks a question the run doesn't answer; answer it yourself, then resume."));
            return;
        }
        if (Interact.SkipTalk()) { Wait(0.3); return; }

        var next = v.ToAccept.FirstOrDefault(q => !QuestSteps.Accepted(q.Quest.RowId) && !skippedHere.Contains(q.Quest.RowId) && q != pendingAccept);
        if (next == null)
        {
            if (pendingAccept != null) { Wait(0.3); return; }
            // The list closed before the quests start (the stepper would take it for a menu of the quest's).
            if (DateTime.UtcNow < deadline && CloseGiverWindows()) return;
            // The same giver's dailies on another class, or another giver of the society close by: those accepts first,
            // then all the quests as one batch.
            if (Game.Tribes.AllowancesLeft > 0
                && VisitChain.Next(plan.Visits, v, w => chainedVisits.Any(c => ReferenceEquals(c, w)), excludedGivers.ContainsKey,
                    q => !QuestSteps.Accepted(q.Quest.RowId) && !excluded.ContainsKey(q.Quest.RowId)) is { } more)
            {
                chainedVisits.Add(more);
                var sameGiver = more.Giver.NpcId == v.Giver.NpcId;
                var moreNames = string.Join(", ", more.ToAccept.Select(q => $"\"{q.Quest.Name}\""));
                var moreJob = ClassJobs.Abbreviation(more.ClassJob);
                Log(sameGiver ? L($"Also at {more.Giver.Name}: accept {moreNames} as {moreJob}.") : L($"Also to {more.Giver.Name} close by: accept {moreNames} as {moreJob}."), false);
                DebugLog.Write("tribes", $"visit goes on to giver {more.Giver.NpcId} ({Vector3.Distance(more.Giver.Position, v.Giver.Position):0} yalms away) to accept [{string.Join(",", more.ToAccept.Select(q => q.Quest.Number))}] "
                                         + $"before the quests; accepted so far [{string.Join(",", acceptedHere.Select(q => q.Quest.Number))}]");
                visit = more;
                skippedHere.Clear();
                pendingAccept = null;
                giverTrips = 0;
                if (sameGiver) To(Visit.SwitchJob);
                else TravelToGiver(Visit.SwitchJob);
                return;
            }
            StartBatch();
            return;
        }

        if (QuestSteps.Menu() is { } menu)
        {
            // The list (or the menu before it) comes back again and again: the game doesn't take the daily.
            if (DateTime.UtcNow >= deadline) { AwaitUser(L($"The game hasn't accepted \"{next.Quest.Name}\". Check the quest window, then resume.")); return; }
            if (QuestSteps.PickDaily(next.Quest.Name, out var missing))
            {
                DebugLog.Write("tribes", $"picked \"{next.Quest.Name}\" in {g.Name}'s list");
                Wait(1);
                return;
            }
            if (!missing) { Wait(0.3); return; }
            var entries = menu.Entries.Select(StepRules.Normal).ToList();
            var dailies = v.Tribe.DailiesOf(g.NpcId).Select(q => StepRules.Normal(TribeData.CleanName(q.Name))).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
            var isList = StepRules.Normal(menu.Prompt).Equals(DailyListTitle.Value, StringComparison.CurrentCultureIgnoreCase)
                         || entries.Any(dailies.Contains);
            if (isList)
            {
                // The list doesn't have it (taken elsewhere today, or the giver offers others): not today.
                var why = L($"{g.Name}'s list didn't have it");
                excluded[next.Quest.RowId] = why;
                skippedHere.Add(next.Quest.RowId);
                Log(L($"\"{next.Quest.Name}\": {why}."), true);
                DebugLog.Write("tribes", $"[!] list of {g.Name}: [{string.Join(" / ", entries)}] has no \"{next.Quest.Name}\"");
                return;
            }
            // A menu in front of the list: its "Daily Quests" entry.
            var at = DailyListTitle.Value.Length > 0 ? entries.FindIndex(e => e.Equals(DailyListTitle.Value, StringComparison.CurrentCultureIgnoreCase)) : -1;
            if (at >= 0)
            {
                DebugLog.Write("tribes", $"menu of {g.Name}: [{string.Join(" / ", entries)}] -> \"{entries[at]}\"");
                menu.Select(at);
                Wait(1);
                return;
            }
            DebugLog.Write("tribes", $"[!] menu of {g.Name}: \"{menu.Prompt}\" [{string.Join(" / ", entries)}] has no daily quests");
            FailAccepts(L($"the menu showed no daily quests ({string.Join(" / ", entries)})"));
            return;
        }

        // Nothing open: talk to the giver (once any event of the last talk is over).
        if (QuestSteps.Busy)
        {
            if (DateTime.UtcNow > deadline) { FailAccepts(L("the game stayed busy at the giver")); return; }
            Wait(0.3);
            return;
        }
        if (DateTime.UtcNow > deadline || tries >= 6) { FailAccepts(L("the daily quest list didn't open")); return; }
        var npc = QuestTravel.GiverNpc(g.Territory, g.NpcId);
        var action = QuestTravel.ActionAtGiver(npc);
        if (npc == null || action == GiverAction.Approach)
        {
            // Back to the giver, a couple of times; one who isn't found where the data puts them ends the visit.
            if (++giverTrips > MaxGiverTrips)
            {
                var why = npc == null ? L($"{g.Name} wasn't found where the game data puts them") : L($"couldn't reach {g.Name} from a spot where the game would let you talk");
                excludedGivers[g.NpcId] = why;
                DebugLog.Write("tribes", $"[!] {why} ({(npc == null ? "not in view" : $"{Interact.Distance(npc):0.0} yalms away")}) after {MaxGiverTrips} trips back; giver left out today");
                FailAccepts(why);
                return;
            }
            TravelToGiver(Visit.Accept);
            return;
        }
        if (action == GiverAction.Dismount) { QuestSteps.GetOff(); Wait(1.5); return; }
        if (Interact.Refusal(npc) is { } refused) { FailAccepts($"couldn't talk to them: {refused}"); return; }
        if (!Interact.TryStart(npc).HasValue) { Wait(0.5); return; }
        tries++;
        DebugLog.Write("tribes", $"talk to {g.Name} ({g.NpcId}) {Interact.Distance(npc):0.0} yalms away, try {tries}");
        Wait(1.5);
    }

    /// <summary>
    /// Leaving the giver the way a player does: the offer declined, the menu's last entry ("Nothing", "Cancel") when it
    /// isn't one of the society's quests (otherwise the list is closed), the talk over; then the day is planned again.
    /// </summary>
    private void TickLeave()
    {
        if (DateTime.UtcNow > deadline)
        {
            if (replanning && Interact.Ready("JournalAccept") != null)
            {
                AwaitUser(L("Close the quest offer, then resume to finish the older dailies."));
                return;
            }
            DebugLog.Write("tribes", $"leaving {visit?.Giver.Name}: windows still open after a while; going on");
            AfterVisit();
            return;
        }
        if (CloseGiverWindows()) return;
        if (Services.Condition[ConditionFlag.OccupiedInEvent] || Services.Condition[ConditionFlag.OccupiedInQuestEvent]) { Wait(0.3); return; }
        AfterVisit();
    }

    /// <summary>
    /// The giver's windows closed the way a player does: talk clicked through, an offer declined, a menu left by its
    /// own "Nothing" / "Cancel" entry (the game's texts), otherwise the menu closed. Nothing is sent while scene tasks
    /// are pending. True while something was open.
    /// </summary>
    private bool CloseGiverWindows()
    {
        if (Interact.SkipTalk()) { Wait(0.3); return true; }
        if (Scene.Busy || Interact.Ready("SelectYesno") != null) { Wait(0.3); return true; }
        if (Interact.Ready("JournalAccept") != null) { QuestSteps.Decline(); Wait(0.8); return true; }
        if (Interact.Menu() is not { Count: > 0 } menu) return false;
        var leave = StepRules.LeaveEntry(menu.Select(e => e.Text).ToList(), QuestSteps.LeaveTexts);
        if (leave >= 0) menu[leave].Select();
        else
        {
            Interact.Close("SelectIconString");
            Interact.Close("SelectString");
        }
        Wait(0.8);
        return true;
    }

    /// <summary>The society dailies in the journal left over from before the reset (Quest sheet rows).</summary>
    private HashSet<uint> Leftovers(bool giverBlocked = false)
        => Catalog?.Tribes() is { } data ? Game.Tribes.Accepted(data, giverBlocked).Where(a => a.Leftover).Select(a => a.Quest.RowId).ToHashSet() : new HashSet<uint>();

    private void ReplanForLeftovers(IReadOnlyCollection<uint> rows)
    {
        replanning = true;
        To(Visit.Leave);
        if (rows.Count == 0)
        {
            AwaitUser(L("The game says an allied society daily from before the reset is still active. Close this offer, hand in the older daily in your journal, then resume."));
            return;
        }
        var data = Catalog?.Tribes();
        var names = rows.Select(r => data?.Quest(r)?.Name ?? L($"Quest {r - 0x10000}"));
        Log(L($"Finishing {string.Join(", ", names)} from before the daily reset first."), false);
        DebugLog.Write("tribes", $"planning again for prior-day dailies [{string.Join(",", rows.Select(r => r - 0x10000))}]");
    }

    private void AfterVisit()
    {
        var v = visit;
        deadline = default;
        if (replanning)
        {
            replanning = false;
            DebugLog.Write("tribes", $"visit to {v?.Giver.Name} ends to plan the day again");
        }
        else if (v != null && Completed + AcceptedCount == progressAtVisit)
        {
            // Nothing came of it: not planned again today.
            foreach (var q in v.Quests)
                ExclusionsFor(q).TryAdd(q.Quest.RowId, L($"Nothing came of the visit to {v.Giver.Name} (see the log)"));
            DebugLog.Write("tribes", $"[!] visit to {v.Giver.Name} made no progress; its quests are left out for today");
        }
        visit = null;
        SetBatch(null);
        quest = null;
        Go(Step.Planning);
        Wait(0.5);
    }

    // ------------------------------------------------------------------ the quests: the batch

    private void SetBatch(TribeBatch? next)
    {
        if (batch?.HasCarryovers == true) Services.Chat.LogMessage -= OnQuestLog;
        batch = next;
        rankBefore = null;
        rankCheck = null;
        reported = null;
        rankTrip = null;
        rankPrompt = null;
        rankDestination = null;
        play = null;
        rankOffers = Array.Empty<RankOffer>();
        if (batch?.HasCarryovers == true) Services.Chat.LogMessage += OnQuestLog;
    }

    private void OnQuestLog(ILogMessage entry)
    {
        if (entry.LogMessageId is 1601 or 1602 or 1604 && entry.TryGetIntParameter(0, out var row)
            && batch?.ObserveQuestLog(entry.LogMessageId, row) == true)
            Game.Tribes.NoteReaccepted((uint)row);
    }

    /// <summary>
    /// The visit's dailies as one batch: the ones in the journal and the ones just accepted (on every class the giver
    /// gave them on). Every one's objectives first, nearest next; the crafting they ask for put off to one go at the
    /// first turn-in's giver; then the turn-ins, one giver's together.
    /// </summary>
    private void StartBatch()
    {
        var all = journalAtVisit.Concat(acceptedHere).GroupBy(q => q.Quest.RowId).Select(g => g.First()).ToList();
        batchQuests.Clear();
        foreach (var q in all) batchQuests[q.Quest.RowId] = q;
        SetBatch(new TribeBatch(all.Select(q => q.Quest.RowId), all.Where(q => q.Leftover).Select(q => q.Quest.RowId).ToHashSet()));
        craftGroups.Clear();
        craftGroup = null;
        craftTrip = null;
        quest = null;
        if (all.Count == 0)
        {
            To(Visit.Leave);
            return;
        }
        if (all.Count > 1) Log(L($"Doing {all.Count} dailies together: their objectives first, then all the turn-ins."), false);
        DebugLog.Write("tribes", $"batch [{string.Join(",", all.Select(q => q.Quest.Number))}]");
        To(Visit.Objectives);
    }

    /// <summary>A batch quest's number, for the log.</summary>
    private string Number(uint row) => batchQuests.TryGetValue(row, out var pq) ? pq.Quest.Number.ToString(CultureInfo.InvariantCulture) : "?";

    /// <summary>Where a quest's next objective is: the nearest place its current to-do lines mark (this zone first).</summary>
    private static BatchSpot? ObjectiveSpot(uint row, uint territory, Vector3 at)
    {
        if (QuestSteps.Script(row) is not { } script || QuestSteps.Sequence(row) is not { } sequence) return null;
        var spot = script.TodosAt(sequence).SelectMany(t => t.Spots)
            .OrderBy(p => p.Territory == territory ? 0 : 1)
            .ThenBy(p => Vector3.DistanceSquared(p.Position, at))
            .FirstOrDefault();
        return spot != null ? new BatchSpot(spot.Territory, spot.Position) : null;
    }

    /// <summary>Who a quest is turned in to, and where they stand.</summary>
    private static BatchTurnIn TurnInOf(uint row)
    {
        if (QuestSteps.Script(row) is not { } script) return new BatchTurnIn(0, null);
        var spot = StepRules.TurnInSpot(script);
        return new BatchTurnIn(StepRules.TurnIn(script), spot != null ? new BatchSpot(spot.Territory, spot.Position) : null);
    }

    /// <summary>The batch, every frame (the stepper, the crafter and the gatherer need it).</summary>
    private void TickBatch()
    {
        if (batch == null) { To(Visit.Leave); return; }
        if (visitStep == Visit.Crafts) { TickBatchCrafts(); return; }
        var reporting = visitStep == Visit.Reports;
        if (quest == null)
        {
            if (DateTime.UtcNow < waitUntil) return;
            if (Services.Objects.LocalPlayer is not { } me || QuestSteps.Loading || !Game.Tribes.Ready
                || reporting && Settings.PauseForRankQuest && !Services.PlayerState.IsLoaded)
            {
                WaitForJournal();
                return;
            }
            journalWait.Reset();
            var now = DateTime.UtcNow;
            if (rankCheck != null && CheckRank(now)) return;
            if (batch.HasCarryovers)
                foreach (var done in batch.TakeHandIns(QuestSteps.Accepted, QuestSteps.CompletedToday, now))
                {
                    Completed++;
                    Log(L($"Finished \"{batchQuests[done].Quest.Name}\"."), false);
                }
            var here = Services.ClientState.TerritoryType;
            var at = me.Position;
            var next = reporting
                ? batch.NextReport(here, at, TurnInOf)
                : batch.NextObjective(here, at, r => ObjectiveSpot(r, here, at));
            if (next is not { } row)
            {
                AfterBatchPart();
                return;
            }
            var pq = batchQuests[row];
            var carryover = batch.Carryover(row);
            var inJournal = QuestSteps.Accepted(row);
            if (StepRules.JournalOutcome(inJournal, !inJournal && QuestSteps.CompletedToday(row), now, carryover) is { } outcome)
            {
                if (outcome == StepKind.Wait) { Wait(0.3); return; }
                if (outcome == StepKind.Done)
                {
                    Completed++;
                    batch.Done(row);
                    DebugLog.Write("tribes", $"{pq.Quest.Number} was handed in meanwhile; done");
                }
                else
                {
                    DebugLog.Write("tribes", $"{pq.Quest.Number} isn't in the journal any more; skipped");
                    batch.Skip(row, "it isn't in the journal any more");
                }
                return;
            }
            quest = pq;
            lastState = StepperState.Idle;
            equipTries = 0;
            rankBefore = null;
            if (reporting)
            {
                batch.TurningIn(TurnInOf(row).Npc);
                if (Settings.PauseForRankQuest && plan.Goal == TribeGoal.RankUp)
                    WatchReport(pq.Quest);
            }
            // The combat job (Settings, Monster drops) is for a fight of a quest accepted as a crafter (the Ixal's).
            stepper.Begin(row, new StepOptions(Settings.PauseForCutscenes, Settings.LeaveOutSay, core.Config.Combat.ClassJob, Settings.HandInLosingTomestones,
                StopAtReport: !reporting, Carryover: carryover, SealsLost: Settings.HandInLosingSeals, PreferredMateriaStat: Settings.PreferredMateriaStat));
            Log(reporting ? L($"Turning in \"{pq.Quest.Name}\".") : L($"Working on \"{pq.Quest.Name}\" ({pq.Quest.Number})."), false);
            return;
        }

        if (crafting) { TickCrafting(); return; }
        if (gathering) { TickGathering(); return; }
        // After crafting or gathering (the log closing, the node letting go), the wait before the next step.
        if (DateTime.UtcNow < waitUntil) return;
        TickStepper();
        var state = stepper.State;
        var number = quest.Quest.RowId;
        if (state != lastState)
        {
            DebugLog.Write("tribes", $"{quest.Quest.Number}: {lastState} -> {state}{(stepper.Problem != null ? $" ({stepper.Problem})" : "")}, {stepper.Status}");
            lastState = state;
        }
        switch (state)
        {
            case StepperState.Working:
                Status = stepper.Status;
                return;
            case StepperState.NeedsCraft:
                // Put off to the batch's crafting in one go, once per quest, while another daily still has objectives
                // (not for the Ixal's facility, whose access the stepper renews, nor at a turn-in): the stepper lets go
                // and the next daily's objectives come.
                if (!reporting && stepper.Craft is { RequiredStatus: 0, RequiredEquip: 0, Remaining: > 0 } need && batch.MayPark(number)
                    && batch.Quests.Any(q => q.Quest != number && q.State is BatchState.Objectives or BatchState.Crafting))
                {
                    batch.Park(new BatchCraft(number, need.Product, need.Remaining, need.ClassJob, need.Hq));
                    DebugLog.Write("tribes", $"{quest.Quest.Number}: crafting {need.Remaining}x {need.Product} put off to the batch's one go");
                    stepper.Stop();
                    quest = null;
                    Wait(0.3);
                    return;
                }
                if (DateTime.UtcNow >= waitUntil) StartCrafting();
                return;
            case StepperState.NeedsGather:
                if (DateTime.UtcNow >= waitUntil) StartGathering();
                return;
            case StepperState.WaitingForUser:
                // A daily left to the player stops none of the others: its turn-in is skipped. Unless the game itself is
                // in the way (a cutscene, a fight, a window, an event, the quest's mount or what it has you carry): the
                // next daily would only run into it, so the run pauses as before.
                if (stepper.PausedForCutscene || GameWantsThePlayer(quest))
                {
                    AwaitUser(stepper.Problem ?? L("The quest needs you for a step; do it, then resume."), stepper.PausedForCutscene, logged: stepper.Problem != null);
                    return;
                }
                LeaveToPlayer(quest, stepper.Problem ?? L("it needs you for a step"));
                return;
            case StepperState.AtReport:
                batch.AtReport(number);
                DebugLog.Write("tribes", $"{quest.Quest.Number}: only the report is left; turned in with the others");
                quest = null;
                Wait(0.3);
                return;
            case StepperState.Done:
                // The stepper wrote "Finished …" to the log.
                Completed++;
                batch.Done(number);
                if (rankBefore is { } before) rankCheck = new RankCheckpoint(before, DateTime.UtcNow);
                rankBefore = null;
                DebugLog.Write("tribes", $"{quest.Quest.Number} done; {Completed} done this run");
                quest = null;
                Wait(1);
                return;
            case StepperState.Failed:
            {
                // The stepper wrote why to the log; the quest isn't planned again today, and its turn-in is skipped. On
                // its mount, or carrying what it hands over, the run pauses before the next daily.
                var why = stepper.Problem ?? L("The quest couldn't go on.");
                var inTheWay = GameWantsThePlayer(quest);
                var name = quest.Quest.Name;
                ExclusionsFor(quest)[number] = why;
                batch.Skip(number, why);
                if (stepper.Problem == null) Log(L($"\"{name}\" couldn't go on."), true);
                stepper.Stop();
                quest = null;
                if (inTheWay)
                {
                    AwaitUser(L($"\"{name}\" couldn't go on, and the game still has something of it in the way; sort it out, then resume."));
                    return;
                }
                Wait(1);
                return;
            }
            default:
                // The stepper let go without saying why (stopped from elsewhere): not picked again and again.
                batch.Skip(number, "its steps stopped without a reason");
                DebugLog.Write("tribes", $"[!] {quest.Quest.Number}: the stepper is {state}; skipped");
                quest = null;
                Wait(1);
                return;
        }
    }

    /// <summary>The batch's objectives (or turn-ins) are through: the crafting in one go, the turn-ins, or leaving.</summary>
    private void AfterBatchPart()
    {
        var b = batch!;
        if (visitStep == Visit.Objectives)
        {
            if (b.Crafts().Count > 0) { StartBatchCrafts(); return; }
            if (b.ReportsDue)
            {
                var due = b.Quests.Where(q => q.State == BatchState.AtReport).ToList();
                if (due.Count > 1) Log(L($"Objectives done; turning in {due.Count} dailies."), false);
                DebugLog.Write("tribes", $"batch: turn-ins [{string.Join(",", due.Select(q => Number(q.Quest)))}]"
                                         + (b.Skipped.Any() ? $", skipped [{string.Join(", ", b.Skipped.Select(q => $"{Number(q.Quest)}: {q.Why}"))}]" : ""));
                To(Visit.Reports);
                return;
            }
        }
        DebugLog.Write("tribes", $"batch over: {string.Join(", ", b.Quests.Select(q => $"{Number(q.Quest)} {q.State}"))}");
        To(Visit.Leave);
    }

    /// <summary>
    /// The game itself wants the player before anything else can be done: in combat, an event, a cast or a cutscene, a
    /// question, a menu, a quest's window, or (for <paramref name="q"/>) on its mount or carrying what it hands over.
    /// Another daily would only run into it. The crafting log and a gathering node aren't in it: the run closes those.
    /// </summary>
    private static bool GameWantsThePlayer(PlannedQuest? q)
    {
        var c = Services.Condition;
        if (QuestSteps.InCombat || QuestSteps.InCutscene || c[ConditionFlag.OccupiedInEvent] || c[ConditionFlag.OccupiedInQuestEvent]
            || c[ConditionFlag.Casting] || c[ConditionFlag.Casting87] || c[ConditionFlag.BetweenAreas] || c[ConditionFlag.BetweenAreas51])
            return true;
        if (QuestSteps.Question() != null || QuestSteps.Menu() != null || Interact.Ready("JournalResult") != null || Interact.Ready("JournalAccept") != null
            || QuestSteps.TradeOpen || Interact.IsOpen("Talk") || Interact.Ready("TelepotTown") != null)
            return true;
        return q != null && QuestSteps.Script(q.Quest.RowId) is { } script && QuestSteps.Snapshot(script) is { } snap && StepRules.HoldsQuestThings(script, snap);
    }

    /// <summary>A daily the stepper hands to the player: left to them for today, its turn-in skipped; the others go on.</summary>
    private void LeaveToPlayer(PlannedQuest q, string why)
    {
        var row = q.Quest.RowId;
        ExclusionsFor(q)[row] = L($"Left to you: {why}");
        batch?.Skip(row, why);
        stepper.Stop();
        quest = null;
        Log(L($"\"{q.Quest.Name}\" is left to you ({why}); going on with the other dailies."), true);
        Notify(L($"\"{q.Quest.Name}\" is left to you: {why}"), true);
        Wait(1);
    }

    /// <summary>
    /// The daily under way can't have its crafting or gathering done: in a batch it's left to the player and the
    /// others go on (<paramref name="why"/>), unless the game itself is in the way; then the run pauses (<paramref name="ask"/>).
    /// </summary>
    private void QuestProblem(string why, string ask)
    {
        // A rank quest being played isn't one of the batch's dailies: the player is asked.
        if (quest != null && batch != null && play == null && !GameWantsThePlayer(quest)) LeaveToPlayer(quest, why);
        else AwaitUser(ask);
    }

    /// <summary>
    /// The crafting put off by the batch's dailies, in one go per class, at the first turn-in's giver (a safe place,
    /// where the hand-overs mostly are), not wherever the last objective left the character.
    /// </summary>
    private void StartBatchCrafts()
    {
        craftGroups.Clear();
        foreach (var g in batch!.Crafts()) craftGroups.Enqueue(g);
        craftGroup = null;
        equipTries = 0;
        var names = batch.Quests.Where(q => q.State == BatchState.Crafting).Select(q => $"\"{batchQuests[q.Quest].Quest.Name}\"");
        Log(L($"Crafting for {string.Join(", ", names)} in one go."), false);
        To(Visit.Crafts);
        craftTrip = null;
        if (Services.Objects.LocalPlayer is { } me && batch.CraftAt(Services.ClientState.TerritoryType, me.Position, TurnInOf) is { Spot: { } spot } at
            && (spot.Territory != Services.ClientState.TerritoryType || Vector2.Distance(new Vector2(spot.Position.X, spot.Position.Z), new Vector2(me.Position.X, me.Position.Z)) > 15f))
            GoToCraft(at);
    }

    /// <summary>On the way to where the crafting in one go is done.</summary>
    private void GoToCraft(BatchTurnIn at)
    {
        craftTrip = at;
        defending = false;
        var spot = at.Spot!;
        travel.OnFoot = travel.NoFly = travel.KeepMount = false;
        travel.GoTo(GiverName(at.Npc), spot.Territory, spot.Position, 6f, () => Interact.Nearest(ObjectKind.EventNpc, id => id == at.Npc)?.Position);
        Status = L($"On the way to {GiverName(at.Npc)} to craft");
        DebugLog.Write("tribes", $"batch craft: to {at.Npc} in {spot.Territory} first");
    }

    private void TickBatchCrafts()
    {
        if (craftTrip != null)
        {
            travel.Tick();
            Status = travel.Status;
            if (travel.Current == QuestTravel.State.Failed)
            {
                DebugLog.Write("tribes", $"[!] batch craft: couldn't get to the giver ({travel.Failure}); crafting here");
                craftTrip = null;
            }
            else if (travel.Current == QuestTravel.State.Arrived) craftTrip = null;
            else return;
        }
        if (!crafting)
        {
            if (DateTime.UtcNow < waitUntil) return;
            if (craftGroup == null)
            {
                if (craftGroups.Count == 0)
                {
                    // Every quest goes on with its objectives (the hand-over); one still short crafts on the spot.
                    batch!.Crafted();
                    DebugLog.Write("tribes", "batch: crafting in one go done; back to the objectives");
                    To(Visit.Objectives);
                    return;
                }
                craftGroup = craftGroups.Dequeue();
                equipTries = 0;
            }
            if (Catalog is not { } catalog) return;
            var job = craftGroup[0].ClassJob;
            if (!OnCraftClass(job, out var cant))
            {
                if (cant == null) return;
                // Can't change: each daily crafts on its own (and is left to the player if that fails too).
                DebugLog.Write("tribes", $"batch craft: {cant}; the dailies craft on their own");
                craftGroup = null;
                return;
            }
            var jobs = new List<CraftJob>();
            foreach (var c in craftGroup)
            {
                // No recipe: that daily's own crafting step finds none either, and it's left to the player then.
                if (RecipeFor(batchQuests[c.Quest], c.Product, job) is { } recipe)
                    jobs.Add(new CraftJob(recipe, Math.Max(1, c.Remaining), c.Hq, Quality: c.Hq ? null : 0, UseConsumables: false, LiveRecipe: true));
            }
            var group = craftGroup;
            craftGroup = null;
            if (jobs.Count == 0) return;
            crafter.Begin(jobs);
            crafting = true;
            yielding = false;
            var crafting1 = string.Join(", ", group.Select(c => c.Hq ? L($"{c.Remaining}x {catalog.ItemName(c.Product)} (high quality)") : $"{c.Remaining}x {catalog.ItemName(c.Product)}"));
            Log(L($"Crafting {crafting1} as {ClassJobs.Abbreviation(job)}."), false);
            DebugLog.Write("tribes", $"batch craft as {job}: {string.Join(", ", group.Select(c => $"{c.Remaining}x {c.Product} for {Number(c.Quest)}"))}");
            return;
        }
        crafter.Tick();
        Status = crafter.Status;
        // Whatever went wrong, the dailies go on: the stepper's own crafting step tries again for any still short, and
        // that daily is left to the player if it fails too.
        if (CraftResultNeedsReview(p => Log(L($"Crafting in one go stopped: {p} Each daily tries its own crafting."), true))) return;
        if (!crafter.Finished) return;
        EndCrafting();
        if (crafter.Failure is { } failure) Log(L($"Crafting in one go stopped: {failure} Each daily tries its own crafting."), true);
        else if (crafter.History.FirstOrDefault(h => h.Skipped != null) is { Skipped: { } skipped }) Log(L($"Crafting in one go skipped something: {skipped}. Each daily tries its own crafting."), true);
    }

    /// <summary>The stepper's tick; what it has for the player's eyes at once (a fight over its three minutes) is passed on.</summary>
    private void TickStepper()
    {
        stepper.Tick();
        if (stepper.TakeNotice() is { } notice) Notify(notice, true);
    }

    /// <summary>The recipe for a quest's item on a class: the catalogue's, else the quest's own.</summary>
    private RecipeInfo? RecipeFor(PlannedQuest q, uint product, uint job)
        => Catalog is not { } catalog ? null
            : catalog.RecipesFor(product).FirstOrDefault(r => r.Job.ClassJobId() == job)
              ?? (q.Quest.Craft?.For(job) is { } qr ? catalog.Recipe(qr.RecipeId) : null);

    /// <summary>
    /// One step towards crafting as this class: out of the crafting log, then onto its gearset, four tries in all. True
    /// once on it; false while changing (a wait is set), or when it can't (<paramref name="cant"/> says why).
    /// </summary>
    private bool OnCraftClass(uint job, out string? cant)
    {
        cant = null;
        if (GameState.CurrentJob == job) return true;
        if (++equipTries > 4) { cant = L($"couldn't change to {ClassJobs.Abbreviation(job)}"); return false; }
        if (GameState.InCraftingStance) { Interact.Close("RecipeNote"); Wait(1); return false; }
        var set = GameState.BestGearset(job);
        if (set < 0) { cant = L($"there's no gearset for {ClassJobs.Abbreviation(job)}"); return false; }
        GameState.EquipGearset(set);
        Wait(2);
        return false;
    }

    /// <summary>The crafter stopped with a result to look at: the crafting ends and <paramref name="problem"/> says what. True then.</summary>
    private bool CraftResultNeedsReview(Action<string> problem)
    {
        if (!crafter.ResultNeedsReview || crafter.Failure is not { } p) return false;
        EndCrafting();
        problem(p);
        return true;
    }

    /// <summary>The quest wants its item crafted: the recipe of the class it was accepted as, fastest rotation, no food.</summary>
    private void StartCrafting()
    {
        var need = stepper.Craft;
        if (need == null || Catalog is not { } catalog) return;
        var name = catalog.ItemName(need.Product);
        var recipe = RecipeFor(quest!, need.Product, need.ClassJob);
        if (recipe == null)
        {
            QuestProblem(L($"there's no recipe for {name} as {ClassJobs.Abbreviation(need.ClassJob)}"),
                L($"No recipe for {name} as {ClassJobs.Abbreviation(need.ClassJob)}; craft it yourself, then resume."));
            return;
        }
        // The facility access gone or about to run out: renewed first (the stepper talks to the supervisor).
        if (need.RequiredStatus != 0 && !QuestSteps.StatusLasts(need.RequiredStatus, StepRules.StatusRenewBelow))
        {
            DebugLog.Write("tribes", $"craft: status {need.RequiredStatus} is gone or runs out within {StepRules.StatusRenewBelow.TotalSeconds:0} seconds; renewing it first");
            stepper.Recheck("the facility access runs out soon");
            return;
        }
        // On the quest's class first (the crafter would change to its gearset, which takes the item to wear off).
        if (!OnCraftClass(need.ClassJob, out var cant))
        {
            if (cant != null) QuestProblem(L($"{cant} to craft {name}"), L($"Change to {ClassJobs.Abbreviation(need.ClassJob)} to craft {name}, then resume."));
            return;
        }
        if (need.RequiredEquip != 0 && !GameState.Wearing(need.RequiredEquip))
        {
            var gear = catalog.ItemName(need.RequiredEquip);
            if (++equipTries > 4) { QuestProblem(L($"couldn't put on the {gear} to craft {name}"), L($"Put on the {gear} to craft {name}, then resume.")); return; }
            if (GameState.InCraftingStance) { Interact.Close("RecipeNote"); Wait(1); return; }
            if (!GameState.Equip(need.RequiredEquip)) { QuestProblem(L($"couldn't put on the {gear} to craft {name}"), L($"Put on the {gear} to craft {name}, then resume.")); return; }
            DebugLog.Write("tribes", $"putting on {need.RequiredEquip} ({gear}) to craft");
            Log(L($"Put on the {gear}."), false);
            Wait(1.5);
            return;
        }
        // The fastest rotation, unless the quest only counts the item made high quality: then full quality.
        crafter.Begin(new[] { new CraftJob(recipe, Math.Max(1, need.Remaining), need.Hq, Quality: need.Hq ? null : 0, UseConsumables: false, LiveRecipe: true) });
        crafting = true;
        yielding = false;
        Log(need.Hq ? L($"Crafting {need.Remaining}x {name} (high quality) as {ClassJobs.Abbreviation(need.ClassJob)}.") : L($"Crafting {need.Remaining}x {name} as {ClassJobs.Abbreviation(need.ClassJob)}."), false);
        DebugLog.Write("tribes", $"craft: recipe {recipe.RecipeId}, {need.Remaining}x {need.Product} from {need.Materials}, status {need.RequiredStatus}, wear {need.RequiredEquip}, high quality {need.Hq}");
    }

    private void TickCrafting()
    {
        crafter.Tick();
        if (CraftResultNeedsReview(p => QuestProblem(p, p))) return;
        // The stepper looks at the counts (and the facility access) while it wants the craft; once it doesn't, it waits
        // until the crafter has stopped at a safe point and left the crafting log.
        if (stepper.State == StepperState.NeedsCraft) stepper.Tick();
        Status = crafter.Status;
        if (stepper.State != StepperState.NeedsCraft)
        {
            if (crafter.Finished || crafter.IsPaused || !crafter.Started) { EndCrafting(); return; }
            if (!yielding)
            {
                yielding = true;
                crafter.RequestYield();
                DebugLog.Write("tribes", $"{quest?.Quest.Number}: the quest wants no more crafting now ({stepper.State}); stopping after this craft");
            }
            return;
        }
        if (!crafter.Finished) return;
        EndCrafting();
        var name = Catalog!.ItemName(stepper.Craft?.Product ?? 0);
        if (crafter.Failure is { } why) { QuestProblem(L($"crafting {name}: {why}"), L($"Crafting {name}: {why} Craft it yourself, then resume.")); return; }
        if (crafter.History.FirstOrDefault(h => h.Skipped != null) is { Skipped: { } skipped })
        {
            QuestProblem(L($"couldn't craft {name}: {skipped}"), L($"Couldn't craft {name}: {skipped}. Get what's missing, then resume."));
            return;
        }
        stepper.Supplied();
    }

    private void EndCrafting()
    {
        crafting = false;
        yielding = false;
        if (GameState.InCraftingStance && !crafter.MidCraft) Interact.Close("RecipeNote");
        Wait(1);
    }

    /// <summary>The quest wants its item gathered: at its own node, searched for in its area (the node data doesn't have it).</summary>
    private void StartGathering()
    {
        var need = stepper.Gather;
        if (need == null || Catalog is not { } catalog) return;
        var name = catalog.ItemName(need.ItemId);
        var known = quest!.Quest.GatherFor(need.ClassJob);
        var pointBase = need.PointBase != 0 ? need.PointBase : known?.PointBase ?? 0;
        if (pointBase == 0) { QuestProblem(L($"couldn't tell where {name} is gathered"), L($"Couldn't tell where {name} is gathered; gather it yourself, then resume.")); return; }
        var centre = need.Centre;
        var radius = need.Radius;
        if (new Vector2(centre.X, centre.Z) == Vector2.Zero && known != null)
        {
            centre = new Vector3(known.Centre.X, centre.Y, known.Centre.Y);
            radius = known.Radius;
        }
        var area = new GatherArea(need.Territory, centre, radius, pointBase, need.ClassJob);
        gatherer.Begin(new[] { new GatherTarget(need.ItemId, Supply.Gather, need.Remaining, 0) },
            _ => stepper.State == StepperState.NeedsGather ? stepper.Gather?.Remaining ?? 0 : 0, () => new HashSet<uint>(),
            gatherAreas: new Dictionary<uint, GatherArea> { [need.ItemId] = area });
        gathering = true;
        Log(L($"Gathering {need.Remaining}x {name} as {ClassJobs.Abbreviation(need.ClassJob)}."), false);
        DebugLog.Write("tribes", $"gather: {need.Remaining}x {need.ItemId}, base {pointBase}, zone {need.Territory}, centre {centre.X:0},{centre.Z:0}, radius {radius:0}");
    }

    private void TickGathering()
    {
        gatherer.Tick();
        if (stepper.State == StepperState.NeedsGather) stepper.Tick();
        Status = gatherer.Status;
        if (gatherer.NeedsReview) { Stop(gatherer.Failure, problem: true); return; }
        if (gatherer.Failure is { } why)
        {
            StopGatherer();
            gathering = false;
            QuestProblem(why.TrimEnd('.'), L($"{why} Then resume."));
            return;
        }
        var enough = stepper.State != StepperState.NeedsGather || (stepper.Gather?.Remaining ?? 0) <= 0;
        if (!enough || gatherer.OnNode || gatherer.UpkeepBusy || Services.Condition[ConditionFlag.Gathering]) return;
        StopGatherer();
        gathering = false;
        if (stepper.State == StepperState.NeedsGather) stepper.Supplied();
        Wait(1);
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>What the run is doing and knows, line by line, for a bug report.</summary>
    public IEnumerable<string> Describe()
    {
        yield return $"step {step}, visit step {visitStep}, {(Active ? "running" : "idle")}{(Paused ? ", paused" : "")}{(Pausing ? ", pausing" : "")}, status \"{Status}\"";
        if (Waiting != null) yield return $"waiting for the player{(WaitingForCutscene ? " (cutscene)" : "")}: {Waiting}";
        if (Problem != null) yield return "stopped on: " + Problem;
        yield return $"done {Completed}, accepted {AcceptedCount}, visits {visits}, crafting {crafting}, gathering {gathering}, "
                     + $"knock-outs {knockOuts} of {core.Config.Security.MaxKnockOuts}{(knockedOut ? " (down now)" : "")}";
        if (visit is { } v) yield return $"visiting {v.Tribe.Name}, giver {v.Giver.NpcId}, class {v.ClassJob}, accepted here [{string.Join(",", acceptedHere.Select(q => q.Quest.Number))}]";
        if (batch is { } b)
            yield return $"batch ({visitStep}): {string.Join(", ", b.Quests.Select(q => $"{Number(q.Quest)} {q.State}{(q.Supplied ? " (crafted)" : "")}{(q.Why != null ? $" ({q.Why})" : "")}"))}";
        yield return $"stepper: {stepper.State}{(stepper.Paused ? " (paused)" : "")}, quest {(stepper.Quest > 0 ? stepper.Quest - 0x10000 : 0)}, status \"{stepper.Status}\""
                     + (stepper.Problem != null ? $", problem \"{stepper.Problem}\"" : "") + (stepper.Plan != null ? $", plan {stepper.Plan}" : "");
        foreach (var l in stepper.DescribeFight()) yield return "stepper " + l;
        if (stepper.Craft is { } c) yield return "stepper wants crafted: " + c;
        if (stepper.Gather is { } g) yield return "stepper wants gathered: " + g;
        foreach (var (row, why) in excluded) yield return $"given up today: {row - 0x10000}: {why}";
        foreach (var (row, why) in excludedCarryovers) yield return $"prior-day quest left to the player: {row - 0x10000}: {why}";
        foreach (var (npc, why) in excludedGivers) yield return $"giver given up today: {npc}: {why}";
        foreach (var l in DescribePlay()) yield return l;
        foreach (var l in DescribeUnlock()) yield return l;
        if (gathering || step == Step.Gather)
            foreach (var l in gatherer.Describe()) yield return "gatherer: " + l;
        if (crafting && crafter.LastSolve.Length > 0) yield return "crafter: " + crafter.LastSolve;
    }

    private static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    private static void Notify(string text, bool problem)
    {
        Services.Notifications.AddNotification(new Notification
        {
            Title = "Provenance",
            Content = text,
            Type = problem ? NotificationType.Warning : NotificationType.Info,
        });
        var line = new SeStringBuilder().AddUiForeground("[Provenance] ", 62).AddText(text).Build();
        // Problems always reach the chat; plain updates follow Settings, General, "Updates in the chat".
        if (problem) Services.Chat.Print(line);
        else Core.Game.Echo.Print(line);
    }

    private void Log(string text, bool problem)
    {
        log.Add(text, problem);
        Services.Log.Information("[Tribes] {Text}", text);
        DebugLog.Write("tribes", (problem ? "[!] " : "") + text);
    }

    private void Go(Step next)
    {
        if (next != step)
        {
            tries = 0;
            DebugLog.Write("tribes", $"step {step} -> {next}; done {Completed}, accepted {AcceptedCount}, {Game.Tribes.AllowancesLeft} allowances left, job {GameState.CurrentJob}");
        }
        step = next;
    }

    private void Wait(double seconds) => waitUntil = DateTime.UtcNow.AddSeconds(seconds);
}
