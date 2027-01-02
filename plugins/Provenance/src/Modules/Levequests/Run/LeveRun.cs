using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using Provenance.Core;
using Provenance.Core.Game;
using Provenance.Core.Game.Quests;
using Provenance.Core.Logic.Inventory;
using Provenance.Core.Logic.Run;
using Provenance.Core.Logic.Text;
using Provenance.Modules.Levequests.Data;
using Provenance.Modules.Levequests.Game;
using Provenance.Modules.Levequests.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Levequests.Run;

/// <summary>
/// One delivery leve from stock, on the player's click: reconcile with the game, change to the leve's class, accept it at
/// its counter (bound to the expected leve, class, cost and budget right before the press and at the confirmation), then
/// set by set reserve the items, talk to the recipient, fill the hand-over window from the picked stacks only, hand over
/// and confirm the set from the bags; answer "Submit additional items?" with Yes while chosen sets remain, and confirm the
/// reward and the closed journal entry at the end. The run state is saved per character before every irreversible step
/// (<see cref="LeveRunState"/>); a stop keeps it, and Continue reconciles again: a pending step the game can't settle
/// pauses for the player and is never repeated. Every phase has a hard deadline set on entry and a budget of presses per
/// action (<see cref="PhaseGuard"/>); either running out stops the run with the reason. An unknown window or question
/// stops the run. Every step writes the probe's fields to the debug log (D12). Framework thread.
/// </summary>
internal sealed unsafe class LeveRun : IActivity
{
    public const string Owner = "levequests";

    private enum Phase { Idle, Reconcile, NextLeve, Produce, SwitchJob, ToCounter, TalkCounter, Window, Confirm, Leave, ToRecipient, TalkRecipient, Fill, Handed, AfterSet, Reward }

    private static readonly TimeSpan WindowLimit = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ReceiptLimit = TimeSpan.FromSeconds(10);
    /// <summary>The reward step as a whole: the window settling (<see cref="RewardSettle.Limit"/>), one press, its receipt.</summary>
    private static readonly TimeSpan RewardLimit = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan TalkLimit = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan TravelLimit = TimeSpan.FromMinutes(6);
    /// <summary>Production as a whole: each of its steps keeps its own, shorter bound (<see cref="LevePreparation"/>).</summary>
    private static readonly TimeSpan ProduceLimit = TimeSpan.FromHours(8);
    /// <summary>After production, the crafting stance and any busy state must clear within this.</summary>
    private static readonly TimeSpan SettleLimit = TimeSpan.FromSeconds(30);
    /// <summary>Talk pages a phase may click through: clicking Talk costs nothing, the phase deadline bounds it.</summary>
    private const int TalkPages = 40;
    /// <summary>A press of the same action waits this long for the window to answer before another is fired.</summary>
    private static readonly TimeSpan InFlight = TimeSpan.FromSeconds(3);
    private const int Interactions = 3;

    /// <summary>"Use … allowances to accept …?" (Addon 1092).</summary>
    private static readonly Lazy<IReadOnlyList<QuestionShape>> AcceptQuestion = new(() => Questions.Addon(1092));
    /// <summary>"Hand over the high-quality item?" (Addon 102434), only when high quality is handed in on purpose.</summary>
    private static readonly Lazy<IReadOnlyList<QuestionShape>> QualityQuestion = new(() => Questions.Addon(102434));

    private readonly CoreContext core;
    private readonly LevequestsModule module;
    private readonly Travel travel = new() { RoofAware = true };
    private readonly PhaseGuard guard = new();
    private readonly ArrivalLook arrival = new();
    private Phase phase;
    private DateTime waitUntil, receiptBy;
    /// <summary>The character the run was started for: its saved state is the one written, even after a logout.</summary>
    private ulong character;
    private LeveEntry? entry;
    private List<PickedStack> picks = new();
    /// <summary>Per slot this run picked in the current hand-over window: the picker's reading (an unlinked copy is safe, what else it listed).</summary>
    private readonly Dictionary<int, PickerChoice> pickedHere = new();
    private HandOverWindow handOver = new(0);
    private string fillWait = "";
    private FillAction? fillAction;
    /// <summary>This run talked to the leve's recipient in this visit: only then is a hand-over window its own.</summary>
    private bool talkedToRecipient;
    /// <summary>"Decide later." was taken for an adopted leve short of its next set: once the talk is over, the set is made.</summary>
    private bool laterChosen;
    /// <summary>When the reward window's Complete was pressed in this phase (null: not yet).</summary>
    private DateTime? rewardPressed;
    private readonly RewardSettle rewardSettle = new();
    private bool answered;
    /// <summary>Per slot of the set being filled: the window asked for high quality.</summary>
    private List<bool> askedHq = new();
    private (int, int) loggedCounts = (-2, -2);
    private long gilBefore;
    private readonly LevePreparation preparation;
    /// <summary>The production pass under way (1 for the first) and how many items were missing before it.</summary>
    private int pass, missingBefore;
    /// <summary>What the run does once the bags hold the sets: accept at the counter, or go to the recipient.</summary>
    private bool produceForAccept;
    private DateTime settleBy;
    /// <summary>A stop asked for while a craft or a catch ends first: its reason and whether it is a problem.</summary>
    private (string? Reason, bool Problem)? stopAfterAction;

    public LeveRun(CoreContext core, LevequestsModule module)
    {
        this.core = core;
        this.module = module;
        preparation = new LevePreparation(core);
        unlock = new UnlockRun(core);
    }

    /// <summary>The unlock of the next counter (the page's Unlock), run inside this activity.</summary>
    private readonly UnlockRun unlock;

    /// <summary>Opens the next locked counter of the page's class (the page's Unlock). Why it can't, or null. Framework thread.</summary>
    public string? StartUnlock(CounterStatus? next, Func<uint, string> questName, uint preferredJob)
    {
        if (Blocked() is { } why) return why;
        character = Character;
        var security = core.Config.Security;
        Travel.AdvancedUnstuck = security.AdvancedUnstuck;
        Travel.StuckAfter = TimeSpan.FromSeconds(Math.Clamp(security.StuckSeconds, 3, 30));
        if (unlock.Begin(next, questName, preferredJob) is { } cannot) return cannot;
        Started();
        Status = unlock.Status;
        Log(Status);
        return null;
    }

    /// <summary>Travels to the giver of a battle counter's quest and stops there (the quest and the fight stay the player's).</summary>
    public string? StartVisit(CounterStatus status)
    {
        if (Blocked() is { } why) return why;
        character = Character;
        var security = core.Config.Security;
        Travel.AdvancedUnstuck = security.AdvancedUnstuck;
        Travel.StuckAfter = TimeSpan.FromSeconds(Math.Clamp(security.StuckSeconds, 3, 30));
        if (unlock.BeginVisit(status) is { } cannot) return cannot;
        Started();
        Status = unlock.Status;
        Log(Status);
        return null;
    }

    public string Name => "levequests";
    public string BusyMessage => L("Levequests are under way; stop them first.");
    public bool Active => phase != Phase.Idle || unlock.Active;
    /// <summary>Production may fish: AutoHook is paused meanwhile.</summary>
    public RunWork Work => Active && phase == Phase.Produce ? RunWork.Fishing : RunWork.None;
    public bool Working => Active;
    public bool Paused => false;
    public string Status { get; private set; } = "";
    public string? StatusLine => Active ? Status : null;

    /// <summary>A counter's unlock or a trip to a quest giver is under way (no leve is worked on).</summary>
    public bool Unlocking => unlock.Active;

    /// <summary>Where the run is with its current leve (meaningful while it runs a leve).</summary>
    public LeveStage Stage => phase switch
    {
        Phase.Produce => LeveStage.Making,
        Phase.SwitchJob => Mine is { Accepted: true } ? LeveStage.HandingIn : LeveStage.Accepting,
        Phase.ToCounter or Phase.TalkCounter or Phase.Window or Phase.Confirm or Phase.Leave => LeveStage.Accepting,
        Phase.ToRecipient or Phase.TalkRecipient or Phase.Fill or Phase.Handed or Phase.AfterSet => LeveStage.HandingIn,
        Phase.Reward => LeveStage.Reward,
        Phase.NextLeve => LeveStage.NextLeve,
        _ => LeveStage.Checking,
    };

    private readonly RunLog log = new();

    /// <summary>What the run did, oldest first (the last 50 steps and its end), for the compact card.</summary>
    public IReadOnlyList<CompactLine> Lines => log.Lines;

    /// <summary>A step or the end for the run's log, in the player's words; the same line twice in a row is kept once.</summary>
    private void Log(string text, bool problem = false) => log.Add(text, problem);

    /// <summary>A run starts or goes on from the player's click: a fresh log, every vendor tried afresh, and the compact card comes back to it.</summary>
    private void Started()
    {
        log.Clear();
        preparation.ForgetTurnedAway();
        core.Config.LastLoop = Owner;
        core.Config.Save();
    }

    /// <summary>The saved run of the logged-in character, or null.</summary>
    public LeveRunState? State => Character is var id and not 0 && core.Config.LeveRuns.TryGetValue(id, out var s) ? s : null;

    /// <summary>The purse can be read for this run's character (logged in as it, bags loaded).</summary>
    private bool GilReadable => Character == character && LeveGame.BagsLoaded;

    /// <summary>The saved run of the character this run belongs to.</summary>
    private LeveRunState? Mine => character != 0 && core.Config.LeveRuns.TryGetValue(character, out var s) ? s : null;

    private static ulong Character => Services.ClientState.IsLoggedIn && Services.PlayerState.IsLoaded ? Services.PlayerState.ContentId : 0;

    private bool HqForNormal => core.Config.Levequests.HqForNormalSlots;

    /// <summary>The journal holds as many leves as the game allows: a counter would refuse another one, so none is made or pressed for.</summary>
    private static bool JournalFull => JournalFullBut(0);

    /// <summary>As <see cref="JournalFull"/>, not counting this leve (a band run's finished one the journal hasn't dropped yet).</summary>
    private static bool JournalFullBut(uint leave)
        => LeveRules.JournalFull(LeveGame.JournalCounts.Listed, leave != 0 && LeveGame.InJournal(leave));

    private static string JournalFullText => L("Your journal is full of leves; finish or give up one first.");

    /// <summary>High quality normal slots may take: all with the setting on, otherwise only the copies this run made.</summary>
    private HqAllowance HqUse => HqForNormal || Mine is not { } state ? HqForNormal : HqAllowance.Made(state.MadeHq);

    // ------------------------------------------------------------------ start, continue, forget

    /// <summary>Starts a run for this leve (the page's Start); why it can't, or null. Framework thread.</summary>
    public string? Start(uint leveId)
    {
        if (Blocked() is { } why) return why;
        if (State != null) return L("A levequest run is waiting; continue or forget it first.");
        if (module.Catalogue?.Leve(leveId) is not { } leve) return L("This leve isn't a delivery leve Provenance knows.");
        var settings = core.Config.Levequests;
        var inJournal = LeveGame.InJournal(leveId);
        var allowances = LeveGame.Allowances;
        if (!inJournal)
        {
            if (JournalFull) return JournalFullText;
            if (allowances < 0) return L("Your leves can't be read yet.");
            var spendable = LeveBudget.Spendable(settings.RunLimit, 0, allowances, settings.Reserve);
            switch (LeveBudget.Refusal(leve.Info, spendable, settings.LargeScale))
            {
                case LeveRefusal.LargeScaleOff: return L("Large-scale leves are switched off in the settings.");
                case LeveRefusal.Budget: return NoAllowances();
            }
            if (GameState.BestGearset(leve.Info.Job) < 0) return MakeGearset(leve.Info.Job);
        }
        // A new leve needs every set in the bags; one already in the journal (its sets before unknown) needs the next set.
        var sets = inJournal ? 1 : leve.Info.Sets;
        if (CheckStart(leve.Info, sets) is not { } check) return L("Your bags can't be read yet.");
        if (!check.CanStart && ProductionProblem(leve.Info, sets, check) is { } cannot) return cannot;
        var id = Character;
        core.Config.LeveRuns[id] = new LeveRunState
        {
            Leve = leveId, Job = leve.Info.Job, Cost = leve.Info.AllowanceCost, Limit = settings.RunLimit, ChosenSets = leve.Info.Sets,
            Started = DateTime.UtcNow,
        };
        core.Config.Save();
        Note($"start: leve {leveId} ({leve.Name}), class {leve.Info.Job}, cost {leve.Info.AllowanceCost}, sets {leve.Info.Sets}, "
             + $"in journal {inJournal}, allowances {allowances}, reserve {settings.Reserve}, limit {settings.RunLimit}, hq for normal {settings.HqForNormalSlots}");
        Started();
        Begin(id);
        return null;
    }

    /// <summary>
    /// Starts a band run for this class (the page's band button): every leve of the band it can do, the class's journal leves
    /// first, then the most experience per allowance, until the run's limit or the class's target. Why it can't, or null.
    /// </summary>
    public string? StartBand(uint job, int band)
    {
        if (Blocked() is { } why) return why;
        if (State != null) return L("A levequest run is waiting; continue or forget it first.");
        var settings = core.Config.Levequests;
        var state = new LeveRunState { Job = job, Band = band, Limit = settings.RunLimit, Started = DateTime.UtcNow };
        previousLeve = 0;
        var pick = NextOfBand(state);
        if (pick.Leve is not { } leve) return BandEnd(pick.Stop);
        state.NextLeve(leve);
        var id = Character;
        core.Config.LeveRuns[id] = state;
        core.Config.Save();
        Note($"band start: class {job}, band {band}, first leve {leve.Id} (adopted {pick.Adopted}), limit {settings.RunLimit}, reserve {settings.Reserve}");
        Started();
        Begin(id);
        return null;
    }

    /// <summary>The band run's next leve from a fresh reading of the journal, the counters, the level and the bags.</summary>
    private LeveBandPick NextOfBand(LeveRunState state)
    {
        if (module.Catalogue is not { } catalogue || LeveReader.Read(Character, catalogue, state.Job, bands: false) is not { } read)
            return new(null, false, BandStop.NothingDoable);
        var level = read.Levels.GetValueOrDefault(state.Job);
        var plan = core.Plans.Profile?.LevelPlan;
        var target = plan != null && plan.Job == state.Job ? plan.Target : 0;
        var settings = core.Config.Levequests;
        var spendable = Spendable(state, read.Allowances);
        var books = new Dictionary<uint, bool>();
        var inJournal = read.Journal.Select(e => e.Leve).ToList();
        var pick = LeveBandRun.Next(state.Job, state.Band, level, target, catalogue.Listings, read.Access,
            leve => LeveReader.Recipe(catalogue.Leve(leve.Id), books), inJournal, spendable,
            // A journal leve stocks its next set; one this run accepted in a batch is its own and stocks every set.
            leve => Ready(leve, inJournal.Any(j => j.Id == leve.Id) && !state.BatchAccepted.Contains(leve.Id) ? 1 : leve.Sets),
            settings.LargeScale, state.FinishedLeves.ToHashSet());
        BandLeft = pick.Left;
        if (pick.Leve != null && !pick.Adopted && JournalFullBut(previousLeve)) return new(null, false, BandStop.JournalFull) { Left = pick.Left };
        if (pick.Left.Count > 0) Note($"band run leaves journal leves: {string.Join(", ", pick.Left.Select(l => $"{l.Leve.Id} {l.Reason}"))}");
        // A batch leve the bags can't serve now is passed over (never a stop the run can't get past); the end message names the rest.
        if (state.BatchAccepted.Where(id => inJournal.Any(j => j.Id == id) && pick.Leve?.Id != id).ToList() is { Count: > 0 } waiting)
            Note($"band run passes over batch leves not ready now: {string.Join(", ", waiting)}");
        return pick;
    }

    /// <summary>The class's journal leves the band run leaves alone, with the reason (the page lists them).</summary>
    public IReadOnlyList<LeftLeve> BandLeft { get; private set; } = Array.Empty<LeftLeve>();

    /// <summary>After a leve of a band run: the journal drops it (bounded), then the next one is picked.</summary>
    private static readonly TimeSpan JournalDrop = TimeSpan.FromSeconds(8);
    private DateTime nextLeveBy;
    private uint previousLeve;

    private void TickNextLeve(DateTime now)
    {
        var state = Mine!;
        if (LeveGame.InJournal(previousLeve) && now < nextLeveBy) { Status = L("Waiting for the journal to drop the finished leve"); return; }
        // A bag reading missed right after a hand-in isn't "not ready": wait for it (the phase's deadline bounds the wait).
        if (!LeveGame.BagsLoaded) { Status = L("Waiting for your bags to load"); return; }
        if (state.Band == 0) { NextTakenAlong(state); return; }
        var pick = NextOfBand(state);
        if (pick.Leve is { } next)
        {
            state.NextLeve(next, inJournal: pick.Adopted);
            core.Config.Save();
            Note($"band next: leve {next.Id} (adopted {pick.Adopted})");
            Begin(character);
            return;
        }
        core.Config.LeveRuns.Remove(character);
        core.Config.Save();
        Step($"band run ended: {pick.Stop}, leves {state.Finished}, spent {state.Spent}, batch leves left in the journal [{string.Join(",", state.BatchAccepted)}]");
        End(L($"Band run finished after {state.Finished} leves: {BandEnd(pick.Stop)}") + StillInJournal(state), false);
    }

    /// <summary>
    /// A single leve's run after a leve: the next leve it took along at the counter that the journal still lists and the
    /// bags hold or the run can make (every set: it's the run's own), or the run's end. It never accepts another leve.
    /// </summary>
    private void NextTakenAlong(LeveRunState state)
    {
        var catalogue = module.Catalogue;
        var next = LeveBatch.NextAccepted(state.BatchAccepted, LeveGame.InJournal,
            id => catalogue?.Leve(id) is { } leve && Ready(leve.Info, leve.Info.Sets));
        if (next is { } id && catalogue?.Leve(id) is { } along)
        {
            state.NextLeve(along.Info, inJournal: true);
            core.Config.Save();
            Note($"next leve taken along: {id}");
            Begin(character);
            return;
        }
        var finishedName = entry?.Name ?? "";
        core.Config.LeveRuns.Remove(character);
        core.Config.Save();
        Step($"single leve's run ended: leves {state.Finished}, spent {state.Spent}, leves taken along left in the journal [{string.Join(",", state.BatchAccepted)}]");
        End((state.Finished == 1 ? L($"Leve finished: {finishedName}.") : L($"{state.Finished} leves finished.")) + StillInJournal(state), false);
    }

    /// <summary>" A leve the run accepted is still in your journal." (or how many), for the end of a run; "" with none.</summary>
    private static string StillInJournal(LeveRunState state)
    {
        var left = state.BatchAccepted.Count(LeveGame.InJournal);
        return left == 1 ? " " + L("A leve the run accepted is still in your journal.")
            : left > 1 ? " " + L($"{left} leves the run accepted are still in your journal.") : "";
    }

    /// <summary>The bags hold the sets, or the run can make what's short.</summary>
    private bool Ready(LeveInfo leve, int sets)
    {
        if (CheckStart(leve, sets) is not { } check) return false;
        if (check.CanStart) return true;
        return check.Producible && Shortfall(leve, sets) is { } items && LevePreparation.Preview(core, items) is { CanProduce: true };
    }

    private static string BandEnd(BandStop why) => why switch
    {
        BandStop.TargetReached => L("The class has reached its target level from the Character page."),
        BandStop.AllDone => L("Every leve of this band is done for this run."),
        BandStop.Budget => L("No allowances left above the ones you keep, or above this run's limit."),
        BandStop.JournalFull => JournalFullText,
        _ => L("No leve of this band can be done now (counter, level, recipes, or items Provenance can't make)."),
    };

    /// <summary>Continues a stopped run: reconciles with the game first (the page's Continue). Why it can't, or null.</summary>
    public string? Continue()
    {
        if (Blocked() is { } why) return why;
        if (State is not { } state) return L("No levequest run is waiting.");
        // A question or the counter window left open by the stop is the player's to close first.
        if (Interact.IsOpen("SelectYesno") || Interact.IsOpen(LeveGame.CounterWindow) || Interact.IsOpen("Request"))
            return L("Close the open question or window in the game first.");
        state.Stopped = false;
        state.StopReason = "";
        // A pass a crash left open: what it spent counts now, once.
        if (state.GilPassOpen) state.EndGilPass(GameState.BagCount(1));
        core.Config.Save();
        Note($"continue: leve {state.Leve}, pending {state.Pending}, sets {state.ConfirmedSets} of {state.ChosenSets}, spent {state.Spent}");
        Started();
        Begin(Character);
        return null;
    }

    /// <summary>
    /// Forgets the saved run and lets go of its items (the page's Forget, for a run the player finished or gave up by hand).
    /// Changes nothing in the game.
    /// </summary>
    public void Forget()
    {
        if (Active || State is not { } state) return;
        Note($"forgotten by the player: leve {state.Leve}, pending {state.Pending}, sets {state.ConfirmedSets} of {state.ChosenSets}, spent {state.Spent}");
        core.Config.LeveRuns.Remove(Character);
        core.Reservations.Release(Owner);
        core.Config.Save();
    }

    private string? Blocked()
    {
        if (Active) return BusyMessage;
        if (core.Activities.Blocker(this) is { } busy) return busy;
        if (core.Recovery.Blocker is { } review) return review;
        if (OtherPlugins.StartBlocker(RunWork.None, lookFirst: true) is { } conflict) return conflict;
        if (Character == 0 || Services.Objects.LocalPlayer == null) return L("Log in first.");
        if (GameState.InDuty || Navigator.Busy) return L("Wait until you can travel freely.");
        if (!JournalReady || module.Catalogue == null) return L("Your leves can't be read yet.");
        if (!LeveGame.BagsLoaded) return L("Your bags can't be read yet.");
        return null;
    }

    /// <summary>The journal's leve list has loaded and the character has been in for a moment.</summary>
    private bool JournalReady
    {
        get
        {
            var ready = LeveRules.JournalReady(Character != 0, LeveGame.QuestManagerPresent, DateTime.UtcNow - module.CharacterSince);
            // A count that disagrees with the listed entries is only logged, once per change (never a reason to wait).
            var counts = LeveGame.JournalCounts;
            if (ready && counts.Count != counts.Listed && counts != loggedCounts)
            {
                loggedCounts = counts;
                Note($"journal: {counts.Count} accepted leves counted, {counts.Listed} listed");
            }
            return ready;
        }
    }

    private void Begin(ulong id)
    {
        character = id;
        var security = core.Config.Security;
        Travel.AdvancedUnstuck = security.AdvancedUnstuck;
        Travel.StuckAfter = TimeSpan.FromSeconds(Math.Clamp(security.StuckSeconds, 3, 30));
        entry = module.Catalogue?.Leve(Mine!.Leve);
        batchEntry = null;
        picks.Clear();
        talkedToRecipient = false;
        Enter(Phase.Reconcile, ReceiptLimit, L("Checking your journal and bags"));
    }

    // ------------------------------------------------------------------ reconcile

    private void TickReconcile()
    {
        if (Mine is not { } state || entry == null) { Stop(L("The leve couldn't be found again."), true); return; }
        var set = SetCounts(entry.Info);
        var bags = LeveGame.Counts(set.Keys);
        var inJournal = LeveGame.InJournal(state.Leve);
        var next = LeveReconcile.Run(state, JournalReady, inJournal, bags, set, state.BatchLeve != 0 && LeveGame.InJournal(state.BatchLeve));
        if (next.Step == LeveStep.Wait) { Status = L("Waiting for your journal and bags to load"); return; }
        core.Config.Save();
        Step($"reconciled: in journal {inJournal}, next {next.Step} {next.Why}, sets {state.ConfirmedSets} of {state.ChosenSets}, spent {state.Spent}");
        switch (next.Step)
        {
            case LeveStep.Accept:
                if (Spendable(state) < state.Cost)
                { Stop(NoAllowances(), true); return; }
                if (!LeveGame.InJournal(state.Leve) && JournalFull) { Stop(JournalFullText, true); return; }
                // The counter's area is checked with the leve list (LeveReader.OutOfReach); the recipient's here, before an allowance is spent.
                if (!LeveGame.InJournal(state.Leve) && RecipientOutOfReach(entry))
                { Stop(L($"You can't travel to {Core.Workers.PlaceWords.ZoneName(entry.RecipientTerritory)} yet: no aetheryte you've unlocked leads there, and it can't be walked into from one."), true); return; }
                // Every set in the bags before an allowance is spent: what's short is made first.
                StockThen(forAccept: true);
                return;
            case LeveStep.HandIn:
                StockThen(forAccept: false);
                return;
            case LeveStep.Finished:
                Finish();
                return;
            default:
                Stop(PauseText(next.Why), true);
                return;
        }
    }

    /// <summary>
    /// The trip can't reach the leve's recipient: not this area, no unlocked aetheryte there, no attuned aethernet shard and no zone line
    /// leading to it (<see cref="Teleporter.CanReach"/>). Each character has its own aetherytes. Unknown (no area, or the teleport list not read yet) isn't out of reach.
    /// </summary>
    private static bool RecipientOutOfReach(LeveEntry leve)
        => leve.RecipientTerritory != 0 && Teleporter.Unlocked().Count > 0 && !Teleporter.CanReach(leve.RecipientTerritory);

    private static string PauseText(LevePause why) => why switch
    {
        LevePause.UnresolvedAccept => L("The leve was being accepted, but your journal doesn't show it. Check the counter and your journal; Provenance won't accept it again on its own."),
        LevePause.UnexpectedHandIn => L("A hand-in took a different number of items than the set. Check your bags and your journal."),
        LevePause.LeftJournal => L("The leve left your journal before any set was handed in."),
        LevePause.SetsDone => L("Every chosen set is handed in, but the leve is still in your journal. Finish it by hand."),
        LevePause.UnresolvedContinue => L("Another set was asked for, but the leve left your journal. Check your journal."),
        _ => L("The run needs you to check the leve."),
    };

    // ------------------------------------------------------------------ tick

    public void Tick()
    {
        if (!Active) return;
        var now = DateTime.UtcNow;
        if (Character != character) { Stop(L("The character changed or logged out."), true, now: true); return; }
        if (Services.Objects.LocalPlayer == null || GameState.AreaLoads.Loading) return;
        if (unlock.Active)
        {
            unlock.Tick();
            Status = unlock.Status;
            if (!unlock.Active) End(unlock.Result ?? L("Stopped."), unlock.Problem);
            return;
        }
        // A stop already waits for production to end its action: the deadline doesn't stop it twice.
        if (guard.Expired(now) && stopAfterAction == null) { TimedOut(); return; }
        // Check even during the delay after a press. A later Request can ask for the very same items.
        if (phase == Phase.Fill && !handOver.Owns(Interact.VisibleWindow("Request")))
        {
            Stop(L("The hand-over window closed or changed. Check your journal before continuing."), true);
            return;
        }
        if (now < waitUntil) return;
        switch (phase)
        {
            case Phase.Reconcile: TickReconcile(); break;
            case Phase.NextLeve: TickNextLeve(now); break;
            case Phase.Produce: TickProduce(now); break;
            case Phase.SwitchJob: TickSwitchJob(); break;
            case Phase.ToCounter:
            case Phase.ToRecipient:
                TickTravel();
                break;
            case Phase.TalkCounter: TickTalkCounter(); break;
            case Phase.Window: TickWindow(); break;
            case Phase.Confirm: TickConfirm(); break;
            case Phase.Leave: TickLeave(); break;
            case Phase.TalkRecipient: TickTalkRecipient(); break;
            case Phase.Fill: TickFill(); break;
            case Phase.Handed: TickHanded(now); break;
            case Phase.AfterSet: TickAfterSet(); break;
            case Phase.Reward: TickReward(); break;
        }
    }

    /// <summary>A new phase: its hard deadline is set now and never pushed out; its press budgets start afresh.</summary>
    private void Enter(Phase next, TimeSpan limit, string status)
    {
        phase = next;
        guard.Enter(DateTime.UtcNow, limit);
        laterChosen = false;
        rewardPressed = null;
        rewardSettle.Reset();
        Status = status;
        Log(status);
        Note($"phase {next}: {limit.TotalSeconds:0} s");
    }

    private void Wait(double seconds) => waitUntil = DateTime.UtcNow.AddSeconds(seconds);

    /// <summary>
    /// Whether <paramref name="action"/> may be fired now (then check the window is ready, fire, and call
    /// <see cref="Fired"/> only when it was fired). False while its last press is still in flight; when its budget is
    /// spent the run stops (a press that didn't take effect is never repeated on and on).
    /// </summary>
    private bool May(string action, int max = 2, bool inFlight = true)
    {
        if (guard.CanPress(action, DateTime.UtcNow, max, inFlight ? InFlight : TimeSpan.Zero)) return true;
        if (guard.Exhausted != action) return false;
        Note($"[!] {phase}: \"{action}\" fired {max} times without effect");
        Stop(L("A window didn't respond to Provenance's presses, so the run stopped. Check the game, then press Continue."), true);
        return false;
    }

    /// <summary>The press was fired: it counts.</summary>
    private void Fired(string action) => guard.Pressed(action, DateTime.UtcNow);

    /// <summary>Clicks through a Talk page; counted only when a page was clicked, the phase deadline bounds it.</summary>
    private void SkipTalk()
    {
        if (May("talk", TalkPages, inFlight: false) && Interact.SkipTalk()) Fired("talk");
        Wait(0.3);
    }

    private void TimedOut()
    {
        // A batch leve the window never got to (nothing was pressed for it) is left at the counter, not a stop.
        if (phase == Phase.Window && batchEntry != null && Mine is { } batching)
        {
            Note($"batch: leve {batchEntry.Info.Id} timed out in the counter window");
            SkipBatchLeve(batching);
            return;
        }
        var reason = phase switch
        {
            Phase.Reconcile => L("Your journal or bags didn't load in time. Press Continue to try again."),
            Phase.Produce => L("Making the leve's items took too long."),
            Phase.SwitchJob => L("The class change didn't happen in time."),
            Phase.ToCounter or Phase.ToRecipient => L("The trip took too long."),
            Phase.TalkCounter => L("The counter's leve window didn't open."),
            Phase.Window => L("The counter window doesn't list this leve. Switch to the leve's class (the window shows that class's leves), then press Continue."),
            Phase.Confirm => L("The journal didn't show the leve in time after accepting. Check your journal, then press Continue."),
            Phase.Leave => L("The conversation at the counter didn't end."),
            Phase.TalkRecipient => L("The recipient's hand-over window didn't open."),
            Phase.Fill when fillAction == FillAction.WaitForClose => L("Close the open item list, then press Continue."),
            Phase.Fill when fillAction is FillAction.WaitForList or FillAction.Pick => L("The item list didn't load. Close the hand-over window, then press Continue."),
            Phase.Fill => L("The hand-over window couldn't be filled in time."),
            Phase.Handed => L("The bags didn't show the set handed in. Check your bags, then press Continue."),
            Phase.Reward => RewardForPlayer(),
            Phase.AfterSet => L("Nothing Provenance knows came after the set. Check the conversation, then press Continue."),
            _ => L("A step took too long."),
        };
        Note($"[!] timed out in {phase}");
        Stop(reason, true);
    }

    // ------------------------------------------------------------------ production

    /// <summary>Sets the run still means to hand in from the bags: every set left, or for an adopted leve the next one.</summary>
    private static int SetsToStock(LeveRunState state, bool forAccept)
        => forAccept ? state.ChosenSets - state.ConfirmedSets : state.Adopted ? 1 : Math.Max(1, state.ChosenSets - state.ConfirmedSets);

    /// <summary>Why the shortfall can't be produced (a merge, a hunt, a missing gearset …), or null when it can.</summary>
    private string? ProductionProblem(LeveInfo leve, int sets, StartCheck check)
    {
        if (!check.Producible) return Short(check);
        if (Shortfall(leve, sets) is not { } items) return L("Your bags can't be read yet.");
        if (LevePreparation.Preview(core, items) is not { } production) return L("The game data is still loading.");
        if (production.Problems.Count > 0) return L($"Your bags are short of what this leve asks for, and Provenance can't make all of it: {string.Join(" ", production.Problems)}");
        return null;
    }

    /// <summary>What the bags are still short of for these sets, by item and quality; null while the bags can't be read.</summary>
    public List<ShortItem>? Shortfall(LeveInfo leve, int sets)
    {
        var items = leve.Slots.Select(s => s.ItemId).Distinct().ToList();
        return LeveGame.Stacks(items) is { } bags ? DeliveryPlan.Missing(leve, sets, bags, ReservedByOthers(items), HqUse) : null;
    }

    /// <summary>The bags hold the sets: hold them and go on; short: produce first; anything else stops with the reason.</summary>
    private void StockThen(bool forAccept)
    {
        var state = Mine!;
        var sets = SetsToStock(state, forAccept);
        if (CheckStart(entry!.Info, sets) is not { } check) { Stop(L("Your bags can't be read."), true); return; }
        if (check.CanStart)
        {
            if (!ReserveRemaining(state)) return;
            // Production may have changed class (an ingredient of another class): back to the leve's class either way.
            switchThenCounter = forAccept;
            ToSwitchJob();
            return;
        }
        if (ProductionProblem(entry.Info, sets, check) is { } why) { Stop(why, true); return; }
        produceForAccept = forAccept;
        pass = 0;
        NextPass(check);
    }

    private void NextPass(StartCheck check)
    {
        var state = Mine!;
        var sets = SetsToStock(state, produceForAccept);
        if (Shortfall(entry!.Info, sets) is not { } items) { Stop(L("Your bags can't be read."), true); return; }
        pass++;
        missingBefore = check.Missing.Values.Sum();
        // The copies the hand-in takes, by quality: production never crafts with them. High quality may fill a normal
        // slot (the setting, or a craft of the run's that comes out high quality): those copies are kept back too.
        var handIn = new Dictionary<(uint, bool), int>();
        foreach (var slot in entry.Info.Slots)
        {
            handIn[(slot.ItemId, slot.HighQuality)] = handIn.GetValueOrDefault((slot.ItemId, slot.HighQuality)) + slot.Count * sets;
            if (!slot.HighQuality) handIn[(slot.ItemId, true)] = handIn.GetValueOrDefault((slot.ItemId, true)) + slot.Count * sets;
        }
        // High quality the pass makes beyond what it orders high quality is the run's own (counted when it ends).
        hqBefore = NormalSlotItems().ToDictionary(id => id, id => GameState.BagCount(id, true));
        hqAsked = items.Where(i => i.Hq).GroupBy(i => i.ItemId).ToDictionary(g => g.Key, g => g.Sum(i => i.Count));
        bagsBy = default;
        state.BeginGilPass(GameState.BagCount(1));
        core.Config.Save();
        Step($"production pass {pass}: {string.Join(", ", items.Select(i => $"{i.ItemId}{(i.Hq ? " HQ" : "")} x{i.Count}"))}");
        settleBy = default;
        preparation.Begin(items, handIn, HqForNormal, GilLeft);
        Enter(Phase.Produce, ProduceLimit, L("Making the leve's items"));
    }

    /// <summary>What the run may still spend on materials, with every purchase so far counted and saved.</summary>
    private long? GilLeft()
    {
        if (Mine is not { } state) return 0;
        GilCheckpoint(state);
        return state.GilLeft(core.Config.Security.MaxGilPerRun);
    }

    /// <summary>Counts and saves what the open pass spent so far (a logout or an unload can't lose it).</summary>
    private void GilCheckpoint(LeveRunState state)
    {
        if (!state.GilPassOpen || !GilReadable) return;
        var before = state.GilSpent;
        state.GilCheckpoint(GameState.BagCount(1));
        if (state.GilSpent != before) core.Config.Save();
    }

    /// <summary>Ends the open pass's count (pass over, run stopped, or found open on Continue).</summary>
    private void EndGilPass(LeveRunState state)
    {
        // A logout can clear the bags before the run sees it: such a reading would count the whole purse as spent. The pass
        // stays open, and Continue closes it with a reading of the same character.
        if (!state.GilPassOpen || !GilReadable) return;
        state.EndGilPass(GameState.BagCount(1));
        core.Config.Save();
        Note($"production: gil spent in this run {state.GilSpent}");
    }
    private DateTime bagsBy;

    /// <summary>Items a normal slot of the leve asks for.</summary>
    private Dictionary<uint, int>? hqBefore;
    private Dictionary<uint, int> hqAsked = new();

    private IEnumerable<uint> NormalSlotItems() => entry!.Info.Slots.Where(s => !s.HighQuality).Select(s => s.ItemId).Distinct();

    private void TickProduce(DateTime now)
    {
        if (preparation.Active)
        {
            preparation.Tick();
            Status = preparation.Status;
            // Every purchase counts as it lands, saved.
            if (Mine is { } buying) GilCheckpoint(buying);
            return;
        }
        // What the pass spent counts for the whole run, saved (Continue and a band run's next leve go on from it).
        if (Mine is { } spender) EndGilPass(spender);
        if (stopAfterAction is { } stop)
        {
            stopAfterAction = null;
            Stop(stop.Reason, stop.Problem || preparation.NeedsReview, now: true);
            return;
        }
        if (preparation.NeedsReview) { Stop(preparation.Failure ?? L("Check the result of the last craft before starting again."), true); return; }
        if (preparation.Failure is { } failure) { Stop(failure, true); return; }
        // The crafting stance and the crafting log close before the class change or the trip.
        if (settleBy == default) settleBy = now + SettleLimit;
        if (GameState.InCraftingStance || GameState.Occupied)
        {
            if (now >= settleBy) Stop(L("Crafting didn't end in time after making the leve's items."), true);
            else Status = L("Putting the crafting tools away");
            return;
        }
        var state = Mine!;
        var sets = SetsToStock(state, produceForAccept);
        if (bagsBy == default) bagsBy = now + SettleLimit;
        // Once, from bags that can be read: what came out high quality beyond the high-quality order is the run's own.
        if (hqBefore is { } before && LeveGame.BagsLoaded)
        {
            foreach (var (id, count) in before) state.RecordMadeHq(id, GameState.BagCount(id, true) - count, hqAsked.GetValueOrDefault(id));
            hqBefore = null;
            if (state.MadeHq.Count > 0) Step($"run's own high quality: {string.Join(", ", state.MadeHq.Select(m => $"{m.Key} x{m.Value}"))}");
            core.Config.Save();
        }
        if (CheckStart(entry!.Info, sets) is not { } check)
        {
            if (now >= bagsBy) Stop(L("Your bags couldn't be read after making the leve's items."), true);
            return;
        }
        bagsBy = default;
        var missingAfter = check.CanStart ? 0 : check.Missing.Values.Sum();
        var next = check.CanStart ? LeveProduce.Done : !check.Producible ? LeveProduce.NoProgress
            : DeliveryPlan.AfterPass(pass, missingBefore, missingAfter);
        Step($"production pass {pass} ended: missing {missingBefore} -> {missingAfter}, next {next}");
        switch (next)
        {
            case LeveProduce.Done:
                StockThen(produceForAccept);
                return;
            case LeveProduce.Again:
                NextPass(check);
                return;
            default:
                Stop(check.Producible
                    ? L($"Provenance made what it could, but the bags are still short: {Missing(check.Missing)}.")
                    : Short(check), true);
                return;
        }
    }

    // ------------------------------------------------------------------ class and counter

    /// <summary>The allowances this run may still spend: above the ones kept and within its limit (the balance read now unless given).</summary>
    private int Spendable(LeveRunState state, int? allowances = null) =>
        LeveBudget.Spendable(state.Limit, state.Spent, allowances ?? LeveGame.Allowances, core.Config.Levequests.Reserve);

    private static string NoAllowances() => L("Not enough allowances above the ones you keep, or above this run's limit.");

    private static string MakeGearset(uint job) => L($"Make a gearset for {JobNames.Of(job)} first: the run changes to it for the leve.");

    private void ToSwitchJob()
    {
        var job = entry!.Info.Job;
        if (GameState.CurrentJob == job) { AfterSwitch(); return; }
        if (GameState.BestGearset(job) < 0) { Stop(MakeGearset(job), true); return; }
        Enter(Phase.SwitchJob, WindowLimit, L($"Changing to {JobNames.Of(job)}"));
    }

    private void TickSwitchJob()
    {
        var job = entry!.Info.Job;
        if (GameState.CurrentJob == job) { Note($"class {job} on"); AfterSwitch(); return; }
        if (GameState.Occupied || GameState.InCraftingStance) return;
        var set = GameState.BestGearset(job);
        if (set < 0) { Stop(MakeGearset(job), true); return; }
        // Once, then the job is waited for (the phase's 5 s); one more press only after the first had 3 s.
        if (!May("gearset")) return;
        if (GameState.EquipGearset(set)) Fired("gearset");
        Wait(0.5);
    }

    /// <summary>After the class change: to the counter to accept, or to the recipient to hand in.</summary>
    private bool switchThenCounter = true;

    private void AfterSwitch()
    {
        if (switchThenCounter) ToCounter();
        else ToRecipient();
    }

    private void ToCounter()
    {
        if (entry == null || module.Catalogue?.Counters.GetValueOrDefault(entry.Listing.Counter) is not { } counter || counter.Territory == 0)
        { Stop(L("Provenance doesn't know where this leve's counter is."), true); return; }
        batchEntry = null;
        if (Interact.Ready(LeveGame.CounterWindow) != null) { Enter(Phase.Window, WindowLimit, L("Reading the counter window")); return; }
        travel.GoTo(counter.NpcName, counter.Territory, new Vector2(counter.Position.X, counter.Position.Z), 3.5f,
            () => Interact.Nearest(ObjectKind.EventNpc, id => id == counter.Npc)?.Position, height: counter.Position.Y, variedEnd: true);
        Enter(Phase.ToCounter, TravelLimit, L($"Travelling to {counter.NpcName}"));
    }

    private void TickTravel()
    {
        travel.Tick();
        Status = travel.Status;
        if (travel.Current == Travel.State.Failed) { Stop(L($"Couldn't get there: {travel.Failure ?? L("the trip failed")}."), true); return; }
        if (travel.Current != Travel.State.Arrived) return;
        answered = false;
        arrival.Begin(DateTime.UtcNow);
        if (phase == Phase.ToCounter) Enter(Phase.TalkCounter, TalkLimit, L("Talking to the levemete"));
        else Enter(Phase.TalkRecipient, TalkLimit, L("Talking to the recipient"));
    }

    private void TickTalkCounter()
    {
        if (Interact.Ready(LeveGame.CounterWindow) != null) { Enter(Phase.Window, WindowLimit, L("Reading the counter window")); return; }
        if (Scene.Busy) return;
        if (UnknownQuestion("counter talk")) return;
        if (Interact.Menu() is { Count: > 0 } menu)
        {
            // "Tradecraft Leves." for the crafting classes, "Fieldcraft Leves." for Fisher (GuildleveAssignment 3 and 2).
            var label = SheetText("leve/GuildleveAssignment", entry!.Info.Job == 18 ? 2u : 3u);
            var at = LeveMenu.Find(menu.Select(m => m.Text).ToList(), label);
            if (at < 0) { Unknown("counter menu", "SelectString"); return; }
            if (!May("counter menu")) return;
            menu[at].Select();
            Fired("counter menu");
            Note($"counter menu: entry {at} of {menu.Count}");
            Wait(0.5);
            return;
        }
        if (Interact.Ready("Talk") != null) { SkipTalk(); return; }
        Talk(module.Catalogue!.Counters[entry!.Listing.Counter].Npc);
    }

    /// <summary>Talks to the NPC: at most <see cref="Interactions"/> times a phase.</summary>
    private bool Talk(uint npcId)
    {
        if (GameState.Occupied) return false;
        var npc = Interact.Nearest(ObjectKind.EventNpc, id => id == npcId);
        if (arrival.Waiting(npc != null, DateTime.UtcNow)) { Wait(0.3); return false; }
        if (npc == null) { Stop(L("Couldn't find them here."), true); return false; }
        if (Interact.RefusalOnFoot(npc) is { } why) { Stop(L($"Couldn't talk to them: {why}."), true); return false; }
        if (!May("interact", Interactions)) return false;
        Wait(1);
        if (!Interact.With(npc)) return false;
        Fired("interact");
        return true;
    }

    private void TickWindow()
    {
        var state = Mine!;
        // The run's own leve, or a leve of the batch taken along in this visit (accepted after the run's own).
        var target = batchEntry ?? entry!;
        var batch = batchEntry != null;
        var offers = LeveGame.Offers(module.LeveNames);
        var spendable = Spendable(state);
        var check = LeveAcceptCheck.Window(target.Info, target.Name, offers, module.LevesNamed, spendable, core.Config.Levequests.LargeScale);
        // A batch leve the window doesn't offer (after a short look) or refuses is left at the counter: nothing was pressed.
        if (batch && check != AcceptRefusal.None && (check != AcceptRefusal.NotOffered || DateTime.UtcNow - windowSince >= BatchLook))
        {
            Note($"batch: leve {target.Info.Id} not accepted: {check}, {offers?.Count ?? -1} leve names shown");
            SkipBatchLeve(state);
            return;
        }
        if (check == AcceptRefusal.NotOffered) { Status = L("Waiting for the counter window to list the leve"); return; }
        if (check != AcceptRefusal.None)
        {
            Note($"[!] counter window refused: {check}, {offers?.Count ?? -1} leve names shown");
            Stop(check switch
            {
                AcceptRefusal.Ambiguous => L("Two leves share this name, so Provenance can't tell them apart. Accept it by hand."),
                AcceptRefusal.LargeScaleOff => L("Large-scale leves are switched off in the settings."),
                AcceptRefusal.OverBudget => NoAllowances(),
                _ => L("The counter window couldn't be read. Nothing was accepted."),
            }, true);
            return;
        }
        if (GameState.CurrentJob != target.Info.Job) { Stop(L("The class changed before the leve was accepted. Nothing was accepted."), true); return; }
        if (Scene.Busy) return;
        if (JournalFull)
        {
            if (batch) { Note($"batch: journal full before leve {target.Info.Id}"); SkipBatchLeve(state); return; }
            Stop(L("Your journal is full of leves; finish or give up one first. Nothing was accepted."), true);
            return;
        }
        if (batch) state.BeginBatchAccept(target.Info.Id, target.Info.AllowanceCost, LeveGame.Allowances);
        else state.BeginAccept(LeveGame.Allowances);
        core.Config.Save();
        Step($"accepting {(batch ? "batch " : "")}leve {target.Info.Id}: cost {target.Info.AllowanceCost}, allowances {state.AllowancesBefore}, spendable {spendable}");
        if (!LeveGame.Accept(target.Info.Id))
        {
            // Nothing was pressed: the decision is undone; the run's own leve stops the run (saved once, with the stop),
            // a batch leve is left at the counter.
            state.Clear();
            if (batch) { Note($"batch: leve {target.Info.Id} couldn't be pressed"); SkipBatchLeve(state); return; }
            Stop(L("The counter window couldn't be pressed. Nothing was accepted."), true);
            return;
        }
        answered = false;
        Enter(Phase.Confirm, ReceiptLimit, L("Waiting for the journal to show the leve"));
    }

    private void TickConfirm()
    {
        var state = Mine!;
        var target = batchEntry ?? entry!;
        if (LeveGame.InJournal(target.Info.Id))
        {
            if (batchEntry != null)
            {
                state.ConfirmBatchAccept();
                core.Config.Save();
                Step($"accepted batch leve {target.Info.Id}: spent {state.Spent} this run, allowances now {LeveGame.Allowances}");
                NextBatch(state);
                return;
            }
            state.ConfirmAccept();
            core.Config.Save();
            Step($"accepted leve {state.Leve}: spent {state.Spent} this run, allowances now {LeveGame.Allowances}");
            // A band run (and a single leve, when the player switched that on) takes more leves of this counter along in the
            // same visit; their items are made at their turn.
            if ((state.Band > 0 || core.Config.Levequests.BatchSingle) && PlanBatch(state) is { Count: > 0 } extras)
            {
                state.BatchToAccept = extras;
                core.Config.Save();
                Step($"batch: also accepting leves {string.Join(", ", extras)}");
            }
            NextBatch(state);
            return;
        }
        var yesno = Interact.Ready("SelectYesno");
        if (yesno == null || answered || Scene.Busy) return;
        var prompt = Questions.Prompt();
        var fits = QuestionShape.AnyFits(prompt, AcceptQuestion.Value);
        var check = LeveAcceptCheck.Prompt(target.Info, target.Name, prompt, fits, module.LeveNames);
        if (check == AcceptRefusal.NotOurs || check == AcceptRefusal.Unreadable && !fits) { Unknown("accept confirmation", "SelectYesno"); return; }
        // Right before the answer: the class and the budget once more (the spend isn't taken yet while the question is up).
        var spendable = Spendable(state);
        if (check == AcceptRefusal.None && GameState.CurrentJob != target.Info.Job) check = AcceptRefusal.OtherLeve;
        if (check == AcceptRefusal.None && spendable < target.Info.AllowanceCost) check = AcceptRefusal.OverBudget;
        if (check != AcceptRefusal.None)
        {
            Note($"[!] accept confirmation refused: {check}, class {GameState.CurrentJob}, spendable {spendable}");
            Stop(L("The acceptance asks about a different leve, class or cost than expected, or the budget no longer covers it, so it was left for you. Nothing was confirmed."), true);
            return;
        }
        if (!May("accept confirmation", 1)) return;
        switch (Questions.Answer(AcceptQuestion.Value))
        {
            case QuestionAnswer.None or QuestionAnswer.Held: return;
            case QuestionAnswer.NotOurs: Unknown("accept confirmation", "SelectYesno"); return;
            case QuestionAnswer.Unclickable: Stop(Questions.UnclickableReason, true); return;
        }
        Fired("accept confirmation");
        answered = true;
        Note("accept confirmation answered Yes");
    }

    /// <summary>A batch leve the window may take a moment to list again after an acceptance; past this it is left.</summary>
    private static readonly TimeSpan BatchLook = TimeSpan.FromSeconds(2);

    /// <summary>The batch leve being accepted now (null: the run's own leve).</summary>
    private LeveEntry? batchEntry;
    private DateTime windowSince;

    /// <summary>The next leve of the batch at the counter, or leaving the counter when none is left.</summary>
    private void NextBatch(LeveRunState state)
    {
        while (state.BatchToAccept.Count > 0)
        {
            if (module.Catalogue?.Leve(state.BatchToAccept[0]) is { } next)
            {
                batchEntry = next;
                windowSince = DateTime.UtcNow;
                Enter(Phase.Window, WindowLimit, L("Reading the counter window"));
                return;
            }
            state.BatchToAccept.RemoveAt(0);
        }
        batchEntry = null;
        Enter(Phase.Leave, TalkLimit, L("Leaving the counter"));
    }

    /// <summary>The batch leve at hand stays at the counter (nothing pressed for it); the run goes on with the next one.</summary>
    private void SkipBatchLeve(LeveRunState state)
    {
        if (state.BatchToAccept.Count > 0) state.BatchToAccept.RemoveAt(0);
        core.Config.Save();
        NextBatch(state);
    }

    /// <summary>
    /// The leves of this counter a run accepts along with its own (<see cref="LeveBatch"/>): a band run's band, a single leve's
    /// the band of its level, in the band run's order and rule, within the run's allowances, the journal's room, the free bag slots, the experience left to the class target,
    /// and only while the bags hold the whole batch or the run can make what's short. Framework thread.
    /// </summary>
    private List<uint> PlanBatch(LeveRunState state)
    {
        if (entry == null || module.Catalogue is not { } catalogue || LeveReader.Read(Character, catalogue, state.Job, bands: false) is not { } read)
            return new();
        var level = read.Levels.GetValueOrDefault(state.Job);
        var settings = core.Config.Levequests;
        var books = new Dictionary<uint, bool>();
        var inJournal = read.Journal.Select(e => e.Leve.Id).ToHashSet();
        var finished = state.FinishedLeves.ToHashSet();
        var band = LeveBatch.BandFor(state.Band, entry.Info.Level);
        var candidates = LeveChoice.ByExperience(catalogue.Listings
            .Where(l => l.Counter == entry.Listing.Counter && l.Leve.Job == state.Job && l.Leve.Id != state.Leve
                        && !inJournal.Contains(l.Leve.Id) && !finished.Contains(l.Leve.Id) && LeveDoable.InBand(l.Leve, band)
                        && LeveDoable.Of(l, level, read.Access, leve => LeveReader.Recipe(catalogue.Leve(leve.Id), books), settings.LargeScale) == LeveDoability.Doable)
            .Select(l => l.Leve))
            // Each candidate's readiness is a production preview: a counter's first dozen is plenty for one visit.
            .Take(12).ToList();
        if (candidates.Count == 0) return new();
        var items = candidates.SelectMany(c => c.Slots).Select(s => s.ItemId).Distinct().ToList();
        if (LeveGame.Stacks(items) is not { } stacks) return new();
        var plan = core.Plans.Profile?.LevelPlan;
        var target = plan != null && plan.Job == state.Job ? plan.Target : 0;
        var expLeft = LeveBatch.ExpLeft(level, target,
            l => Services.Data.GetExcelSheet<ParamGrow>().GetRowOrDefault((uint)l)?.ExpToNext ?? 0);
        var listed = LeveGame.JournalCounts.Listed;
        if (listed < 0) return new();
        var room = LeveRules.JournalCap - listed;
        // One slot spare: a craft for a normal slot can come out high quality, which needs a stack of its own.
        var bagRoom = Core.Data.Stock.FreeSlots() - core.Config.Security.MinFreeSlots - 1;
        int StackSize(uint item) => (int)Math.Max(1, Services.Data.GetExcelSheet<Item>().GetRowOrDefault(item)?.StackSize ?? 1);
        // Only an unprotected stack takes more copies, of its own quality.
        var roomInStacks = stacks.Where(b => !b.Protected).GroupBy(b => (b.ItemId, b.HighQuality))
            .ToDictionary(g => g.Key, g => g.Sum(b => Math.Max(0, StackSize(b.ItemId) - b.Count)));
        var extras = LeveBatch.Extras(entry.Info, candidates, Spendable(state), room, expLeft, bagRoom, roomInStacks, BatchReady, StackSize);
        Note($"batch plan: {candidates.Count} candidates, spendable {Spendable(state)}, journal room {room}, bag room {bagRoom}, exp left {expLeft?.ToString() ?? "no target"}, taking [{string.Join(",", extras.Select(e => e.Id))}]");
        return extras.Select(e => e.Id).ToList();
    }

    /// <summary>The bags hold every set of the batch, or the run can make what's short (one reading for all, so shared stock counts once).</summary>
    private bool BatchReady(IReadOnlyList<LeveInfo> batch)
    {
        var combined = LeveBatch.Combined(batch);
        if (CheckStart(combined, 1) is not { } check) return false;
        if (check.CanStart) return true;
        return check.Producible && Shortfall(combined, 1) is { } items && LevePreparation.Preview(core, items) is { CanProduce: true };
    }

    private void TickLeave()
    {
        if (Scene.Busy) return;
        if (Interact.IsOpen(LeveGame.CounterWindow))
        {
            if (May("close counter"))
            {
                Interact.Close(LeveGame.CounterWindow);
                Fired("close counter");
            }
            Wait(0.5);
            return;
        }
        if (UnknownQuestion("leaving the counter")) return;
        if (Interact.Menu() is { Count: > 0 } menu)
        {
            // "Nothing." (GuildleveAssignment 8).
            var at = LeveMenu.Find(menu.Select(m => m.Text).ToList(), SheetText("leve/GuildleveAssignment", 8));
            if (at < 0) { Unknown("counter menu on leaving", "SelectString"); return; }
            if (!May("leave menu")) return;
            menu[at].Select();
            Fired("leave menu");
            Wait(0.5);
            return;
        }
        if (Interact.Ready("Talk") != null) { SkipTalk(); return; }
        if (GameState.Occupied) return;
        if (!ReserveRemaining(Mine!)) return;
        ToRecipient();
    }

    // ------------------------------------------------------------------ the hand-in

    /// <summary>Holds the items for every set still to hand in, so no other activity uses them meanwhile.</summary>
    private bool ReserveRemaining(LeveRunState state)
    {
        var left = state.ChosenSets - state.ConfirmedSets;
        // An adopted leve's sets before the run are unknown: the next set is enough to go on (the prompt decides the rest).
        var sets = state.Adopted ? 1 : left;
        if (CheckStart(entry!.Info, sets) is not { } check) { Stop(L("Your bags can't be read."), true); return false; }
        if (!check.CanStart) { Stop(Short(check), true); return false; }
        core.Reservations.Release(Owner);
        foreach (var ((item, hq), count) in check.Reserve)
            if (!core.Reservations.Reserve(Owner, item, hq, count)) { Stop(L("The items for the leve couldn't be held for it."), true); return false; }
        Note($"reserved: {string.Join(", ", check.Reserve.Select(r => $"{r.Key.Item}{(r.Key.Hq ? " HQ" : "")} x{r.Value}"))}");
        return true;
    }

    private void ToRecipient()
    {
        var e = entry!;
        if (e.RecipientTerritory == 0) { Stop(L("Provenance doesn't know where this leve's recipient is."), true); return; }
        talkedToRecipient = false;
        answered = false;
        if (Interact.IsOpen("Request")) { Stop(L("A hand-over window Provenance didn't open is up. Close it, then press Continue."), true); return; }
        // Continued after a stop at "Submit additional items?" with the leve still in the journal: the question is this run's own.
        if (Interact.Menu() is { Count: > 0 } open && IsContinuation(open.Select(m => m.Text).ToList()))
        {
            Note("continuation question already open");
            talkedToRecipient = true;
            Enter(Phase.AfterSet, TalkLimit, L("Waiting for the next question or the reward"));
            return;
        }
        var name = NpcName(e.RecipientNpc);
        travel.GoTo(name, e.RecipientTerritory, new Vector2(e.RecipientPosition.X, e.RecipientPosition.Z), 3.5f,
            () => Interact.Nearest(ObjectKind.EventNpc, id => id == e.RecipientNpc)?.Position, height: e.RecipientPosition.Y, variedEnd: true);
        Enter(Phase.ToRecipient, TravelLimit, L($"Travelling to {name}"));
    }

    private void TickTalkRecipient()
    {
        if (StartFill()) return;
        if (Scene.Busy) return;
        if (UnknownQuestion("recipient talk")) return;
        if (Interact.Menu() is { Count: > 0 } menu)
        {
            var texts = menu.Select(m => m.Text).ToList();
            // Talking to the recipient again during this leve brings "Submit additional items?": this run's own question.
            if (talkedToRecipient && IsContinuation(texts))
            {
                // "Yes." was already pressed for the next set: the same menu still up is the old one closing, never a second
                // press (going back to AfterSet would reset its one-press budget and the deadline). This step's deadline ends it.
                if (Mine is { Pending: LevePending.Continue }) { Wait(0.5); return; }
                Enter(Phase.AfterSet, TalkLimit, L("Waiting for the next question or the reward"));
                return;
            }
            // Several leves for this recipient: the one with this leve's name, exactly.
            var at = LeveMenu.Find(texts, entry!.Name);
            if (at < 0 || !talkedToRecipient) { Unknown("recipient menu", "SelectString"); return; }
            if (!May("recipient menu")) return;
            menu[at].Select();
            Fired("recipient menu");
            Wait(0.5);
            return;
        }
        if (Interact.Ready("Talk") != null) { SkipTalk(); return; }
        if (Talk(entry!.RecipientNpc)) talkedToRecipient = true;
    }

    /// <summary>A Request window after "Submit additional items?" was answered: that pending answer is settled.</summary>
    private void ContinueResolved()
    {
        if (Mine is { Pending: LevePending.Continue } state)
        {
            state.Clear();
            core.Config.Save();
        }
    }

    private bool StartFill()
    {
        var request = Interact.Ready("Request");
        if (request == null) return false;
        if (!talkedToRecipient) { Stop(L("A hand-over window Provenance didn't open is up. Close it, then press Continue."), true); return true; }
        if (Mine is not { CanStartSet: true }) { Stop(L("The run needs you to check the leve."), true); return true; }
        handOver = new HandOverWindow(request->Id);
        fillWait = "initialising";
        fillAction = null;
        ContinueResolved();
        Enter(Phase.Fill, TalkLimit, L("Filling the hand-over window"));
        // As with quests, allow the request and its agent to populate before the first press.
        Wait(0.6);
        return true;
    }

    private void TickFill()
    {
        fillAction = null;
        if (Scene.Busy) { fillWait = "scene busy"; return; }
        if (UnknownQuestion("hand-over window")) return;
        var state = Mine!;
        var leve = entry!.Info;
        var asked = LeveGame.Requested(out fillWait);
        if (asked == null) return;
        // Exactly the set's slots, item by item and count by count; anything else isn't this leve's window.
        if (asked.Count != leve.Slots.Count || asked.Zip(leve.Slots).Any(p => p.First.ItemId != p.Second.ItemId || p.First.Count != p.Second.Count)
            || picks.Count != 0 && !asked.Select(s => s.HighQuality).SequenceEqual(askedHq))
        {
            Note($"[!] hand-over window asks [{string.Join(",", asked.Select(a => $"{a.ItemId}x{a.Count}{(a.HighQuality ? "HQ" : "")}"))}]");
            Stop(L("The hand-over window asks for different items than the leve. Nothing was handed in."), true);
            return;
        }
        // Slots as the window asks for them (a high-quality wish counts).
        var slots = asked;
        fillWait = "reading main bags";
        if (picks.Count == 0 && !PickSet(slots)) return;

        // Fill the next slot from its picked stack: at most two presses per slot action. A slot the game (or the player)
        // filled with anything but the chosen stack is picked again (HandOverFill), so the check below meets only the run's own.
        var fill = new List<FillSlot>(slots.Count);
        for (var i = 0; i < slots.Count; i++)
        {
            var staged = LeveGame.StagedAt(i);
            fill.Add(new FillSlot(staged != null, pickedHere.ContainsKey(i), staged is { } st && StagedItem.LinksTo(Staged(st), Picked(picks[i]))));
        }
        var at = HandOverFill.NextSlot(fill);
        fillAction = LeveGame.NextAction(handOver, at, out fillWait);
        if (fillAction is FillAction.WaitForList or FillAction.WaitForClose) return;
        if (at >= 0)
        {
            var pick = picks[at];
            if (fill[at].Staged && prefilled.Add(at) && LeveGame.StagedAt(at) is { } earlier)
                Note($"slot {at}: already filled ({earlier.ItemId}x{earlier.Count}{(earlier.Hq ? " HQ" : "")} linked {earlier.Linked} {earlier.Bag}/{earlier.BagSlot}) with a stack the run didn't choose; picking the chosen one");
            if (fillAction == FillAction.Pick)
            {
                if (!May($"pick {at}")) return;
                if (!LeveGame.PickStack(handOver, pick, out var choice, out var why))
                {
                    // Not ready yet: nothing was fired, nothing counts.
                    if (why.Length == 0) return;
                    Note($"[!] slot {at}: {why}; expected {pick.ItemId}x{pick.Count}{(pick.Hq ? " HQ" : "")} {pick.Bag}/{pick.BagSlot}, picker: {choice.Tally}");
                    Stop(L("The hand-over window's item list didn't offer the chosen stack safely. Nothing was handed in."), true);
                    return;
                }
                Fired($"pick {at}");
                pickedHere[at] = choice;
                Note($"slot {at}: chose entry {choice.At} of {choice.Tally.Entries}");
                Wait(0.4);
                return;
            }
            // One open in flight at a time: the next is fired only after the picker had its 3 s to appear.
            if (!May($"open {at}")) return;
            if (LeveGame.OpenPicker(handOver, at))
            {
                Fired($"open {at}");
                Note($"slot {at}: opened item list");
            }
            Wait(0.4);
            return;
        }
        fillWait = "waiting for hand-over button";
        if (Interact.IsOpen("ContextIconMenu") || !ItemRequest.CanHandOver) return;

        var set = SetCounts(leve);
        fillWait = "reading bag counts before hand-over";
        if (LeveGame.Stacks(set.Keys) is not { } bags) return;
        // Every slot filled: check each staged item is the stack picked for it, then the stacks once more.
        for (var i = 0; i < slots.Count; i++)
        {
            var staged = LeveGame.StagedAt(i);
            var pick = picks[i];
            var picker = pickedHere.GetValueOrDefault(i);
            // An unlinked copy counts only from the run's own pick with every possible source eligible (SafeCopies). That
            // holds for a slot pre-filled before the pick too: whether the copy is the old one or the run's, it can only
            // stand for an eligible stack of the item and quality, as the picker opened on that very slot listed them.
            if (staged is not { } s || !StagedItem.Matches(Staged(s), Picked(pick), picker.SafeCopies, bags))
            {
                // Expected against read, so the next report shows which part disagreed (ids, counts and bag slots only).
                Note($"[!] slot {i}: staged {staged?.ItemId}x{staged?.Count}{(staged?.Hq == true ? " HQ" : "")} linked {staged?.Linked} {staged?.Bag}/{staged?.BagSlot}, "
                     + $"expected {pick.ItemId}x{pick.Count}{(pick.Hq ? " HQ" : "")} {pick.Bag}/{pick.BagSlot}, picked by the run {pickedHere.ContainsKey(i)}, "
                     + $"pre-filled {prefilled.Contains(i)}, unlinked copy safe {picker.SafeCopies}, picker: {(pickedHere.ContainsKey(i) ? picker.Tally.ToString() : "not opened by the run")}");
                Stop(L("Couldn't verify that the offered items are the unprotected stacks chosen from your bags. Nothing was handed in."), true);
                return;
            }
        }
        if (!SlotPicks.LeavesReserved(picks.Select(Picked), bags, ReservedByOthers(set.Keys))
            || picks.GroupBy(p => (p.Bag, p.BagSlot)).Any(group => !LeveGame.StackStill(group.First(), group.Sum(p => p.Count))))
        {
            Stop(L("A chosen stack changed or is held for another activity. Nothing was handed in."), true);
            return;
        }
        var before = bags.GroupBy(b => b.ItemId).ToDictionary(g => g.Key, g => g.Sum(b => b.Count));
        if (!May("hand over", 1)) return;
        if (!state.BeginHandIn(before)) { Stop(L("The run needs you to check the leve."), true); return; }
        core.Config.Save();
        gilBefore = LeveGame.Gil();
        Step($"handing in set {state.ConfirmedSets + 1} of leve {state.Leve}: {string.Join(", ", picks.Select(p => $"slot {p.Slot} {p.ItemId}{(p.Hq ? " HQ" : "")} x{p.Count} from {p.Bag}/{p.BagSlot}"))}");
        if (!handOver.Owns(Interact.VisibleWindow("Request")) || Interact.IsOpen("ContextIconMenu") || !ItemRequest.HandOver())
        {
            // Nothing was pressed: undone, and saved once with the stop.
            state.Clear();
            Stop(L("The hand-over button couldn't be pressed. Nothing was handed in."), true);
            return;
        }
        Fired("hand over");
        answered = false;
        receiptBy = DateTime.UtcNow + ReceiptLimit - TimeSpan.FromSeconds(1);
        Enter(Phase.Handed, ReceiptLimit, L("Waiting for the bags to show the set handed in"));
    }

    /// <summary>Slots of this window that held an item the run didn't choose when the run opened their picker.</summary>
    private readonly HashSet<int> prefilled = new();

    private static StagedItem Staged(LeveGame.Staged s) => new(s.ItemId, s.Count, s.Hq, s.Linked, (int)s.Bag, s.BagSlot);
    private static StagedPick Picked(PickedStack p) => new(p.ItemId, p.Count, p.Hq, (int)p.Bag, p.BagSlot);

    /// <summary>Picks one stack per slot for one set; stops with the reason when it can't.</summary>
    private bool PickSet(IReadOnlyList<LeveSlot> slots)
    {
        var items = slots.Select(s => s.ItemId).Distinct().ToList();
        if (LeveGame.Stacks(items) is not { } bags) return false;
        var chosen = SlotPicks.ForSetWhole(slots, bags, ReservedByOthers(items), HqUse);
        if (chosen == null) { Stop(L("Your bags don't hold the set's items, one stack per slot (unprotected and not held for another activity)."), true); return false; }
        pickedHere.Clear();
        prefilled.Clear();
        askedHq = slots.Select(x => x.HighQuality).ToList();
        var byKey = bags.ToDictionary(b => b.Key);
        picks = chosen.OrderBy(p => p.Slot).Select(p =>
        {
            var (bag, slot) = LeveGame.FromKey(p.StackKey);
            return new PickedStack(p.Slot, bag, slot, byKey[p.StackKey].ItemId, byKey[p.StackKey].HighQuality, p.Count);
        }).ToList();
        return true;
    }

    private void TickHanded(DateTime now)
    {
        var state = Mine!;
        if (Interact.Ready("SelectYesno") != null)
        {
            if (Scene.Busy || answered) return;
            // Yes when a high-quality stack went where the window asked for high quality, or into a normal slot the
            // player's setting or the run's own high-quality copies allow.
            var hqForNormal = picks.Where(p => p.Hq && !(p.Slot < askedHq.Count && askedHq[p.Slot])).Select(p => (p.ItemId, p.Count));
            if (LeveRules.QualityYes(picks.Select(p => p.Hq).ToList(), askedHq, HqUse.Covers(hqForNormal))
                && QuestionShape.AnyFits(Questions.Prompt(), QualityQuestion.Value))
            {
                if (!May("quality question", 1)) return;
                if (Questions.Answer(QualityQuestion.Value) == QuestionAnswer.Answered)
                {
                    Fired("quality question");
                    answered = true;
                    Note("high-quality hand-over answered Yes");
                }
                return;
            }
            Unknown("set hand-over", "SelectYesno");
            return;
        }
        var set = SetCounts(entry!.Info);
        if (LeveGame.Counts(set.Keys) is not { } after) return;
        switch (SetReceipts.Check(state.BagsBefore, after, set, atDeadline: now >= receiptBy))
        {
            case SetReceipt.NotYet: return;
            case SetReceipt.Unexpected:
                Step("[!] set receipt unexpected");
                Stop(PauseText(LevePause.UnexpectedHandIn), true);
                return;
        }
        state.ConfirmSet();
        foreach (var pick in picks.Where(p => p.Hq && !(p.Slot < askedHq.Count && askedHq[p.Slot]))) state.UseMadeHq(pick.ItemId, pick.Count);
        foreach (var group in picks.GroupBy(p => (p.ItemId, p.Hq)))
            core.Reservations.Release(Owner, group.Key.ItemId, group.Key.Hq, group.Sum(p => p.Count));
        core.Config.Save();
        picks.Clear();
        Step($"set {state.ConfirmedSets} of {state.ChosenSets} handed in for leve {state.Leve}");
        Enter(Phase.AfterSet, TalkLimit, L("Waiting for the next question or the reward"));
    }

    /// <summary>
    /// The reward window after the last set (D2), a step of its own with a hard deadline (<see cref="RewardLimit"/>): the
    /// window is read only once its texts have settled (<see cref="RewardSettle"/>); the run's own (its leve's name among
    /// the texts) with nothing to choose gets one press of Complete, only while the game isn't busy. The receipt is the
    /// journal entry closed and the window gone; while the window has closed but the journal still lists the leve, the
    /// step waits. Another window, a choice of rewards, texts that don't settle, or no receipt within
    /// <see cref="ReceiptLimit"/> of the press is left to the player. Each decision is logged with the probe's full reading
    /// (D12: not seen in the game for delivery leves yet).
    /// </summary>
    private void TickReward()
    {
        var state = Mine!;
        if (LeveDone(state)) return;
        var now = DateTime.UtcNow;
        if (rewardPressed is { } at && now - at >= ReceiptLimit)
        {
            Step($"[!] reward for leve {state.Leve}: no receipt {ReceiptLimit.TotalSeconds:0} s after the press, window open {Interact.IsOpen("JournalResult")}");
            Stop(RewardForPlayer(), true);
            return;
        }
        Status = L("Waiting for the reward");
        // Closed but the journal still lists the leve (after the press, or by the player): the deadline bounds the wait.
        if (!Interact.IsOpen("JournalResult") || rewardPressed != null) return;
        if (Scene.Busy || Interact.Ready("JournalResult") == null) return;
        var texts = QuestSteps.ResultTexts();
        switch (rewardSettle.Observe(texts, now))
        {
            case SettleState.Waiting: return;
            case SettleState.TimedOut:
                Step($"[!] reward window for leve {state.Leve} left to the player: its texts didn't settle in {RewardSettle.Limit.TotalSeconds:0} s");
                Stop(RewardForPlayer(), true);
                return;
        }
        // The reward slots are read only now, with the texts settled.
        var choices = QuestSteps.RewardOptions().Count;
        switch (LeveReward.Decide(texts, entry!.Name, choices, QuestSteps.CanComplete(), pressed: false, receiptLate: false))
        {
            case RewardMove.Wait: return;
            case RewardMove.Press:
                if (!May("reward", 1)) return;
                Step($"reward window for leve {state.Leve}: ours, no choice, pressing Complete");
                if (!QuestSteps.PressComplete()) return;
                Fired("reward");
                rewardPressed = DateTime.UtcNow;
                return;
            default:
                Step($"[!] reward window for leve {state.Leve} left to the player: ours {LeveReward.Ours(texts, entry.Name)}, {choices} rewards to choose");
                Stop(RewardForPlayer(), true);
                return;
        }
    }

    /// <summary>The leve's receipt: the journal entry closed, no reward window left open, and its gil in; then the run moves on.</summary>
    private bool LeveDone(LeveRunState state)
    {
        if (!JournalReady || LeveGame.InJournal(state.Leve) || Interact.IsOpen("JournalResult")) return false;
        var gil = LeveGame.Gil();
        if (entry!.Info.Gil > 0 && gilBefore >= 0 && gil <= gilBefore) { Status = L("Waiting for the reward"); return true; }
        Step($"leve {state.Leve} left the journal; gil {gilBefore} -> {gil}");
        Finish();
        return true;
    }

    private static string RewardForPlayer() => L("A reward window opened. Collect the reward yourself, then press Continue.");

    private void TickAfterSet()
    {
        var state = Mine!;
        // The inventory debit can precede Request closing. Only a new recipient conversation
        // or a confirmed continuation goes through TalkRecipient and starts another set.
        if (Interact.IsOpen("Request")) return;
        if (LeveDone(state)) return;
        if (Scene.Busy) return;
        if (UnknownQuestion("after the set")) return;
        if (Interact.IsOpen("JournalResult")) { Enter(Phase.Reward, RewardLimit, L("Waiting for the reward")); return; }
        if (laterChosen)
        {
            // The phase's deadline bounds the wait for the conversation to end.
            if (Interact.Menu() != null) { Wait(0.3); return; }
            if (Interact.Ready("Talk") != null) { SkipTalk(); return; }
            if (GameState.Occupied) return;
            laterChosen = false;
            Step("continuation put off: making the adopted leve's next set");
            StockThen(forAccept: false);
            return;
        }
        if (Interact.Menu() is { Count: > 0 } menu)
        {
            var texts = menu.Select(m => m.Text).ToList();
            // "Submit additional items?": "Yes." / "No, complete the current order." / "Decide later." (CraftLeveClient 1–3).
            if (!IsContinuation(texts)) { Unknown("after the set", "SelectString"); return; }
            var yes = LeveMenu.Find(texts, SheetText("leve/CraftLeveClient", 1));
            var inBags = NextSetInBags();
            var answer = LeveContinue.Decide(state.ChosenSets, state.ConfirmedSets, inBags, state.Adopted,
                state.Adopted && !inBags && NextSetProducible());
            Step($"continuation asked: answer {answer}");
            switch (answer)
            {
                case ContinueAnswer.Another:
                    if (!May("continue menu", 1)) return;
                    state.BeginContinue();
                    core.Config.Save();
                    menu[yes].Select();
                    Fired("continue menu");
                    Enter(Phase.TalkRecipient, TalkLimit, L("Handing in the next set"));
                    Wait(0.5);
                    return;
                case ContinueAnswer.Later when LeveMenu.Find(texts, SheetText("leve/CraftLeveClient", 3)) is var later and >= 0:
                    // An adopted leve stocks only its next set: "Decide later." (not a decline) ends the talk, the run makes
                    // the next set, and the recipient is asked again.
                    if (!May("continue later", 1)) return;
                    menu[later].Select();
                    Fired("continue later");
                    laterChosen = true;
                    Wait(0.5);
                    return;
                case ContinueAnswer.PauseNoStock or ContinueAnswer.Later:
                    Stop(L("The leve asks for another set, but your bags don't hold it. Bring the items, then answer the question yourself."), true);
                    return;
                default:
                    Stop(L("The leve asks for another set after every chosen set. Declining further sets isn't supported yet: answer it yourself."), true);
                    return;
            }
        }
        if (Interact.Ready("Talk") != null) SkipTalk();
    }

    /// <summary>"Submit additional items?": the menu has the game's "Yes." and "No, complete the current order." (CraftLeveClient 1, 2).</summary>
    private static bool IsContinuation(IReadOnlyList<string> texts)
        => LeveMenu.Find(texts, SheetText("leve/CraftLeveClient", 1)) >= 0 && LeveMenu.Find(texts, SheetText("leve/CraftLeveClient", 2)) >= 0;

    /// <summary>The bags can be read and the next set is short of nothing Provenance can't make.</summary>
    private bool NextSetProducible()
        => CheckStart(entry!.Info, 1) is { } check && (check.CanStart || ProductionProblem(entry.Info, 1, check) == null);

    private bool NextSetInBags()
    {
        var leve = entry!.Info;
        var items = leve.Slots.Select(s => s.ItemId).Distinct().ToList();
        return LeveGame.Stacks(items) is { } bags && SlotPicks.ForSetWhole(leve.Slots, bags, ReservedByOthers(items), HqUse) != null;
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>The start gate for this leve and number of sets from the bags now; null while the bags can't be read.</summary>
    public StartCheck? CheckStart(LeveInfo leve, int sets)
    {
        var items = leve.Slots.Select(s => s.ItemId).Distinct().ToList();
        return LeveGame.Stacks(items) is { } bags ? LeveStart.Check(leve, sets, bags, ReservedByOthers(items), HqUse) : null;
    }

    private Dictionary<(uint Item, bool Hq), int> ReservedByOthers(IEnumerable<uint> items)
    {
        var book = core.Reservations.Current;
        var held = new Dictionary<(uint, bool), int>();
        foreach (var item in items)
            foreach (var hq in new[] { false, true })
                if (book.Held(item, hq, Owner) is > 0 and var n) held[(item, hq)] = n;
        return held;
    }

    private static Dictionary<uint, int> SetCounts(LeveInfo leve) => leve.Slots.GroupBy(s => s.ItemId).ToDictionary(g => g.Key, g => g.Sum(s => s.Count));

    private static string Short(StartCheck check) => check.Missing.Count > 0
        ? L($"Your bags are short of what this leve asks for: {Missing(check.Missing)}.")
        : L($"Each slot takes one stack: put these into fewer, larger stacks: {string.Join(", ", check.Merge.Select(ItemName))}.");

    private static string Missing(IReadOnlyDictionary<uint, int> missing)
        => string.Join(", ", missing.Select(m => $"{m.Value} × {ItemName(m.Key)}"));

    public static string ItemName(uint item) => Services.Data.GetExcelSheet<Item>().GetRowOrDefault(item)?.Name.ExtractText() is { Length: > 0 } n ? n : $"#{item}";

    private static string NpcName(uint npc) => Services.Data.GetExcelSheet<ENpcResident>().GetRowOrDefault(npc)?.Singular.ExtractText() ?? "";

    /// <summary>A text of a leve text sheet in the client's language ("" when it can't be read: then no menu entry matches).</summary>
    private static string SheetText(string sheet, uint row)
    {
        try
        {
            var s = Services.Data.Excel.GetSheet<RawRow>(Dalamud.Utility.ClientLanguageExtensions.ToLumina(Services.Data.Language), sheet);
            return s.GetRowOrDefault(row)?.ReadStringColumn(1).ExtractText() ?? "";
        }
        catch (Exception e)
        {
            Services.Log.Warning(e, "Levequests: {Sheet} couldn't be read", sheet);
            return "";
        }
    }

    /// <summary>A Yes/No is up that this step doesn't expect: the run stops and leaves it to the player.</summary>
    private bool UnknownQuestion(string operation)
    {
        if (!Interact.IsOpen("SelectYesno")) return false;
        Unknown(operation, "SelectYesno");
        return true;
    }

    /// <summary>An unknown window or prompt: stop. The log gets only the operation, the window's name and "no match", never its text.</summary>
    private void Unknown(string operation, string window)
    {
        Note($"[!] {operation}: {window}: no match");
        Stop(window == "SelectYesno" ? Questions.NotOursReason : L("A conversation Provenance doesn't know opened (left for you)."), true);
    }

    private void Finish()
    {
        var state = Mine;
        core.Reservations.Release(Owner);
        if (state is { GoesOn: true })
        {
            // A band run goes on with its next leve, a single leve with the ones it took along; what it spent stays with it.
            // Counted once, even when a Continue finishes the same leve again.
            if (!state.FinishedLeves.Contains(state.Leve))
            {
                state.Finished++;
                state.FinishedLeves.Add(state.Leve);
            }
            core.Config.Save();
            Step($"finished leve {state.Leve} of band {state.Band} (0: a single leve's run): sets {state.ConfirmedSets} of {state.ChosenSets}, spent {state.Spent}, leves {state.Finished}");
            previousLeve = state.Leve;
            nextLeveBy = DateTime.UtcNow + JournalDrop;
            Enter(Phase.NextLeve, JournalDrop + ReceiptLimit, L("Waiting for the journal to drop the finished leve"));
            return;
        }
        if (state != null) core.Config.LeveRuns.Remove(character);
        core.Config.Save();
        Step($"finished leve {state?.Leve}: sets {state?.ConfirmedSets} of {state?.ChosenSets}, spent {state?.Spent}");
        End(L($"Leve finished: {entry?.Name ?? ""}."), false);
    }

    /// <summary>Stops and keeps the run's own saved state (with its pending decision) for Continue, even after a logout.</summary>
    public void Stop(string? reason = null, bool problem = false, bool now = false)
    {
        if (!Active) return;
        if (unlock.Active)
        {
            unlock.Stop(reason);
            End(reason ?? L("Stopped."), problem);
            return;
        }
        if (phase == Phase.Produce && preparation.Active)
        {
            // A second Stop while production is still finishing its action stops at once, unless an order at a vendor is open.
            if (!now && (stopAfterAction == null || !preparation.CanEndNow))
            {
                // A craft or a catch ends first; the run stops once production has.
                stopAfterAction ??= (reason, problem);
                preparation.RequestStop(reason);
                Status = preparation.Status;
                return;
            }
            // Cut off mid-synthesis: the bags may not match what the run counted, so the stop asks for a look.
            if (preparation.MidCraft) problem = true;
            preparation.Cancel();
        }
        if (Mine is { } state)
        {
            EndGilPass(state);
            state.Stopped = true;
            state.StopReason = reason ?? L("Stopped.");
            core.Config.Save();
        }
        if (phase == Phase.Fill) Note($"hand-over: {fillWait}, {pickedHere.Count} chosen, {prefilled.Count} pre-filled");
        Step($"stopped in {phase}: {(problem ? "problem" : "by request")}");
        End(reason ?? L("Stopped."), problem);
    }

    private void End(string text, bool problem)
    {
        travel.Cancel();
        // A refused talk's own step nearer to the NPC.
        Interact.StopApproach();
        stopAfterAction = null;
        bagsBy = default;
        phase = Phase.Idle;
        picks.Clear();
        pickedHere.Clear();
        Status = text;
        Log(text, problem);
        Note((problem ? "[!] " : "") + "end: " + text);
        if (problem) Services.Chat.PrintError("[Provenance] " + text);
        else if (core.Config.ChatUpdates) Services.Chat.Print("[Provenance] " + text);
    }

    public void Unload() => Stop(L("Provenance was unloaded."), true, now: true);
    public void Note(string text) => DebugLog.Write(Name, text);

    /// <summary>A debug-log line with the probe's full reading (D12).</summary>
    private void Step(string text)
    {
        Note(text);
        LeveProbe.Step(text);
    }
}
