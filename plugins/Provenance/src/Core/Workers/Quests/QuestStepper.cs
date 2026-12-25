using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using Provenance.Core;
using Provenance.Core.Game;
using Provenance.Core.Game.Nav;
using Provenance.Core.Game.Quests;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Nav.Move;
using Provenance.Core.Logic.Quests;
using Provenance.Core.Logic.Run;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Workers.Quests;

/// <summary>Where the stepper is with its quest.</summary>
internal enum StepperState
{
    /// <summary>Not started, or stopped.</summary>
    Idle,
    Working,
    /// <summary>The run crafts what <see cref="QuestStepper.Craft"/> says, then calls <see cref="QuestStepper.Supplied"/>.</summary>
    NeedsCraft,
    /// <summary>The run gathers what <see cref="QuestStepper.Gather"/> says, then calls <see cref="QuestStepper.Supplied"/>.</summary>
    NeedsGather,
    /// <summary>The player has to do something (<see cref="QuestStepper.Problem"/> says what); Resume carries on.</summary>
    WaitingForUser,
    /// <summary>Only the report is left, and <see cref="StepOptions.StopAtReport"/> said to stop there: the run turns it in later.</summary>
    AtReport,
    Done,
    Failed,
}

/// <param name="PauseForCutscenes">Pause the quest at a cutscene (otherwise skip it).</param>
/// <param name="LeaveOutSay">Don't /say: hand such a step to the player.</param>
/// <param name="CombatJob">
/// The job a quest accepted as a crafter or gatherer is fought on (the Ixal's fights): the one under Settings, Monster
/// drops; 0 when none is picked (the player is asked then). A battle society's quest is fought on the job it was
/// accepted as.
/// </param>
/// <param name="TomestonesLost">
/// The Tribes setting "Hand in even when tomestones would be lost": the reward warning is answered Yes when it lists
/// only Allagan Tomestones and Reputation (Reputation alone always is).
/// </param>
/// <param name="StopAtReport">
/// Stop where only the report is left (<see cref="StepperState.AtReport"/>): the run does every accepted daily's
/// objectives first and turns them in together afterwards (Begin again without it for the report).
/// </param>
/// <param name="Carryover">The batch's hand-in evidence when this daily was accepted before the reset.</param>
/// <param name="SealsLost">Whether to hand in a daily at full reputation even when Company Seals would be lost.</param>
/// <param name="PreferredMateriaStat">The stat whose materia a reward choice prefers (0: none).</param>
/// <param name="EmoteAtPlace">An emote line naming only a place is done there (Sightseeing); off, the place is gone to and the emote is the player's.</param>
/// <param name="Plays">
/// Which kinds of step the run plays itself (null: all). Any other is handed to the player at once, before the stepper
/// moves or acts on it (<see cref="StepperState.WaitingForUser"/>, <see cref="QuestStepper.Problem"/> says what).
/// </param>
internal sealed record StepOptions(bool PauseForCutscenes, bool LeaveOutSay, uint CombatJob = 0, bool TomestonesLost = false, bool StopAtReport = false,
    CarryoverHandIn? Carryover = null, bool SealsLost = false, uint PreferredMateriaStat = 0,
    bool EmoteAtPlace = false, Func<StepKind, bool>? Plays = null);

/// <summary>What the quest wants crafted.</summary>
/// <param name="Product">The item to craft (its recipe for <paramref name="ClassJob"/>, the class the quest was accepted as).</param>
/// <param name="Materials">The quest's materials item it's made from (0 when unknown).</param>
/// <param name="Remaining">How many are still wanted.</param>
/// <param name="RequiredStatus">A status the recipe needs (the Ixal facility access), 0 for none. Lost mid-run, or
/// about to run out: the stepper leaves NeedsCraft to get it renewed.</param>
/// <param name="RequiredEquip">An item to wear while crafting (the Ixal's Ehcatl wristgloves), 0 for none.</param>
/// <param name="Hq">Only high-quality copies count: craft for full quality.</param>
internal sealed record CraftNeed(uint Product, uint Materials, int Remaining, uint ClassJob, uint RequiredStatus, uint RequiredEquip, bool Hq = false);

/// <summary>What the quest wants gathered, and where.</summary>
/// <param name="PointBase">The gathering point base that holds the item (0 when unknown).</param>
/// <param name="Territory">The zone to gather in; the character is already there when the stepper asks.</param>
/// <param name="Centre">The area's centre (the quest's map marker, else the game's exported gathering area).</param>
/// <param name="Radius">The area's radius in yalms (0 when unknown).</param>
internal sealed record GatherNeed(uint ItemId, int Remaining, uint PointBase, uint Territory, Vector3 Centre, float Radius, uint ClassJob);

/// <summary>
/// Runs one accepted allied-society quest from after it's accepted until it's reported: four times a second it reads
/// what the game shows, lets <see cref="StepRules"/> decide the step (talk, hand over, /say, an emote, a key item, the
/// quest mount, an area, a portal, the report), travels there, does it once and waits to see it count. Crafting and
/// gathering are the run's: the stepper says what's needed (<see cref="Craft"/>, <see cref="Gather"/>), watches the item
/// counts meanwhile, and carries on when the run calls <see cref="Supplied"/>. Fights are its own: an enemy the filter
/// allows (<see cref="EnemyRules"/>: the quest's own, or whatever attacks) is fought by its <see cref="QuestFighter"/>,
/// one at a time, with the quest's item used on those that want it. Ticked on the framework thread.
/// </summary>
/// <remarks>
/// Safety, from the research: the quest's script is asked nothing while the game is busy or just after a zone change
/// (<see cref="QuestSteps.Snapshot"/>); nothing that's an addon callback is sent while the game has scene tasks pending
/// (only clicks on enabled buttons); a /say is sent once per step and an emote once more only after 15 seconds with
/// nothing changing, both per character for the whole day (<see cref="PublicAttemptStore"/>), then the step is the player's;
/// Yes is answered only to questions on the game's own list (the high-quality hand-over, the trade confirmation, the
/// warp the stepper is taking); the character doesn't move while a cast is under way; a menu is answered only when it's
/// the quest's own question or its title; a reward is picked (<see cref="RewardChoice"/>) only in the quest's own reward
/// window, three times at most; every wait for the game is bounded (<see cref="BlockWatch"/>). Fighting: nothing is
/// attacked that the enemy filter doesn't allow; no fight is started from a mount (off it first); in combat the quest's
/// script is asked nothing, so the quest's progress is read from its sequence and variables and the mobs from the object
/// table; what attacks the character or the chocobo is always fought, and never left out for having been given up on;
/// a fight with an enemy that isn't attacking is given up after three minutes (or when it can't be reached or hurt), and
/// after two given up the player is asked; one that attacks is fought for as long as it can be hit (a notification
/// after three minutes), and when it can't be reached or hurt it's left for a while and tried again, with no trip or
/// other fight started meanwhile, for the busy watch's time in all (a class that doesn't fight carries on); the player
/// is asked only once the fight is over (<see cref="AskUser"/>), so a pause never leaves the character standing in a
/// fight without defending itself.
/// </remarks>
internal sealed unsafe class QuestStepper
{
    private enum Phase { Decide, Travel, Settle, SwitchJob, Dismount, GetOff, Fight }

    /// <summary>After an action, how long to wait for it to count before trying again.</summary>
    private static readonly TimeSpan SettleTalk = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan SettlePublic = TimeSpan.FromSeconds(6);
    /// <summary>Beyond the settle after a seat emote, how long the run's own seat is still kept (the game counting it late).</summary>
    private static readonly TimeSpan OwnPoseMargin = TimeSpan.FromSeconds(4);
    /// <summary>The game's "Invalid target." (LogMessage 563), as it refuses a key item on something that isn't for it.</summary>
    private const uint InvalidTarget = 563;
    private static readonly TimeSpan LookAround = TimeSpan.FromSeconds(3);
    /// <summary>How often the quest is looked at (its script asked): four times a second.</summary>
    private static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(0.25);
    /// <summary>The hand-over window open this long without handing over: close it.</summary>
    private static readonly TimeSpan TradePatience = TimeSpan.FromSeconds(15);
    /// <summary>Times a hand-over slot's item picker is asked for before the window is given up on.</summary>
    private const int TradeOpens = 3;
    /// <summary>The hand-over window is left alone this long after it opens (its button isn't to be trusted in its first frames).</summary>
    private static readonly TimeSpan TradeSettle = TimeSpan.FromSeconds(0.6);
    /// <summary>A slot's item picker that didn't come up is asked for again after this long.</summary>
    private static readonly TimeSpan TradeReopen = TimeSpan.FromSeconds(1);
    /// <summary>
    /// Getting off one's own mount: the button again this often (from the air the game lands on the first press and gets
    /// off on the next), and for this long before the player is asked.
    /// </summary>
    private static readonly TimeSpan GetOffEvery = TimeSpan.FromSeconds(1.6);
    private static readonly TimeSpan GetOffPatience = TimeSpan.FromSeconds(14);
    /// <summary>Picks of a reward that leave Complete off before the reward window is the player's, and the wait between them.</summary>
    private const int RewardPickTries = 3;
    private static readonly TimeSpan RewardPickEvery = TimeSpan.FromSeconds(1.5);
    /// <summary>
    /// After a step that may call the quest's enemies (an object used, a key item, a place walked into), this much
    /// longer for them to appear before the next step is decided (once per step).
    /// </summary>
    private static readonly TimeSpan SpawnWait = TimeSpan.FromSeconds(2.5);
    /// <summary>The next enemy further off than this is travelled to (mounted when it's a long way), not walked to in the fight.</summary>
    private const float FightOnWithin = StepRules.EngageWithin + 10f;
    /// <summary>An enemy that attacks but couldn't be reached or hurt is left for this long (nothing else is started), then tried again.</summary>
    private static readonly TimeSpan CantHitFor = TimeSpan.FromSeconds(30);
    /// <summary>Tries at an enemy that attacks but can't be reached or hurt; after them it's left for good (until the player takes over).</summary>
    private const int CantHitTries = 3;
    /// <summary>
    /// A step that's the player's, come up while in combat, waits for the fight to end, this long at most: the time a
    /// fight with one enemy gets before the player is told of it (<see cref="QuestFighter.FightFor"/>). Past that the
    /// run can't be seen to need the player, which is worse than pausing mid-fight with a notification saying so.
    /// </summary>
    private static readonly TimeSpan AskWaitsFor = QuestFighter.FightFor;
    /// <summary>...and no longer than this once nothing attacks that the run can fight (there's nothing left to defend against).</summary>
    private static readonly TimeSpan AskQuietFor = TimeSpan.FromSeconds(10);
    /// <summary>Refusals of the quest mount's action on one target (out of range, not ready for long) before the target is left.</summary>
    private const int MountRefusals = 8;
    private static readonly Random Rng = new();

    private readonly CoreContext core;
    private readonly Action<string, bool> log;
    private readonly QuestTravel travel = new();
    private readonly BlockWatch blocked = new();
    private readonly QuestFighter fighter;

    private QuestScript? script;
    private StepOptions options = new(false, false);
    private StepMemory memory = new();
    private Phase phase;
    private StepPlan? plan;
    private float? siteFloor;
    private string lastPlan = "";
    private DateTime waitUntil;
    private DateTime settleUntil;
    private DateTime nextLook;
    private DateTime nextSnap;
    private DateTime nextBlockCheck;
    private int tries;
    private bool faced;
    private ulong lastTalkedKey;
    private uint lastTalkedBase;
    private bool wasRiding;
    private bool wasCarrying;
    private bool sawEvent;
    /// <summary>Since the last act a menu or a question was answered, or the hand-over window came up (the talk did something).</summary>
    private bool answered;
    /// <summary>What the character rides and carries when the step was done (neither is in the quest's progress): a change is the talk's doing.</summary>
    private string holdsAtAct = "";
    /// <summary>
    /// The lines the step was done on (<see cref="StepMemory.Lines"/>) and where the character stood: a portal's scene ends with it
    /// somewhere else.
    /// </summary>
    private (string Lines, uint Zone, Vector3 At) actedOn = ("", 0, default);
    private int tradeSlot;
    private int tradeOpenSlot;
    private int tradeOpened;
    private DateTime tradeOpenedAt;
    private DateTime tradeSince;
    private DateTime getOffSince;
    private DateTime nextGetOff;
    private int getOffPresses;
    /// <summary>The ticket question of the teleport that drops a quest mount, and the loading screens counted when it was asked for.</summary>
    private TeleportTicket? dropTicket;
    private uint dropLoad;
    private DateTime resultSince;
    private bool resultNoted;
    /// <summary>In the reward window: picks sent, when the next may go, the reward picked, and whether the options were logged.</summary>
    private int rewardPicks;
    private DateTime nextRewardPick;
    private RewardOption? rewardTaken;
    private bool rewardSubmitted;
    private bool rewardListed;
    private bool cutscenePaused;
    /// <summary>The cutscene's state as last noted ("" outside one).</summary>
    private string cutsceneNoted = "";
    private bool cutsceneTalkNoted;
    private SkipMenu skipMenu;
    /// <summary>While crafting or gathering: the item, and how many of it the bags should hold when it's enough.</summary>
    private uint needItem;
    private int needTarget;
    /// <summary>Crafting an item only high-quality copies count of: those are counted, and how many there were before.</summary>
    private bool needHq;
    private int needBefore;
    /// <summary>The quest's product, when only high-quality copies of it count (handed over high quality when there's a choice); else 0.</summary>
    private uint hqProduct;
    /// <summary>The quest's state (sequence and variables) as last seen in the fight: a change is noted.</summary>
    private string fightProgress = "";
    /// <summary>The mobs around and what the filter made of each, as last written to the log (written again when it changes).</summary>
    private string enemiesKey = "";
    private string enemiesSeen = "";
    /// <summary>
    /// Enemies defeated, until it's known whether each counted: its kind, the quest's state when the fight with it
    /// began, and when it fell (the game takes a moment to count a defeat).
    /// </summary>
    private readonly List<(uint Kind, string Before, DateTime At)> defeated = new();
    /// <summary>The quest's state when the fight with the current enemy began.</summary>
    private string engagedAt = "";
    private uint engagedKind;
    private byte lastSequence;
    /// <summary>The wait for the quest's enemies to appear was given for this step.</summary>
    private bool spawnWaited;
    /// <summary>The trip under way started while the character was attacked (on foot: the game mounts nobody in combat).</summary>
    private bool tripInCombat;
    private byte approachSequence;
    private bool knockedOut;
    /// <summary>
    /// What the player is to be asked once the fight is over (null: nothing), since when, and since when nothing has
    /// attacked that the run can fight.
    /// </summary>
    private string? pendingAsk;
    private DateTime pendingSince;
    private DateTime pendingQuietSince;
    /// <summary>Enemies that attack but couldn't be hit: until when each is left, and how often that happened.</summary>
    private readonly Dictionary<ulong, DateTime> cantHitUntil = new();
    private readonly Dictionary<ulong, int> cantHitRounds = new();
    /// <summary>The player was told that the fight under way is over its three minutes.</summary>
    private bool overtimeTold;
    /// <summary>Something for the player's eyes at once (a notification), for the run to pass on.</summary>
    private string? notice;
    /// <summary>The next enemy that isn't attacking, and when the fight with it starts (a breath after the last one).</summary>
    private ulong engageNext;
    private DateTime engageAt;
    /// <summary>Since when the trip under way has ridden on past something that attacks.</summary>
    private DateTime rodeOnSince;
    /// <summary>The quest mount's action last sent on an enemy: which, and its health just before.</summary>
    private ulong firedAt;
    private uint firedHp;
    private bool firedSent;

    public QuestStepper(CoreContext core, Action<string, bool> log)
    {
        this.core = core;
        this.log = log;
        fighter = new QuestFighter(core);
    }

    public StepperState State { get; private set; } = StepperState.Idle;
    public string Status { get; private set; } = "";
    /// <summary>Why the stepper waits for the player or failed (plain English, for the log and the page).</summary>
    public string? Problem { get; private set; }
    public CraftNeed? Craft { get; private set; }
    public GatherNeed? Gather { get; private set; }
    public bool Paused { get; private set; }
    /// <summary>The quest (Quest sheet row) being run, 0 when none.</summary>
    public uint Quest => script?.Quest ?? 0;
    /// <summary>The current decision, for the page and the log.</summary>
    public StepPlan? Plan => plan;
    /// <summary>
    /// Skip cutscenes now (for ECommons' AutoCutsceneSkipper, which Plugin.cs combines with the other loops'): working
    /// on a quest and not set to pause for them.
    /// </summary>
    public bool SkipCutscenesNow => State == StepperState.Working && !Paused && !options.PauseForCutscenes;
    /// <summary>The character is about to jump through a portal (the Security check expects it).</summary>
    public bool TakingPortal => travel.AtPortal;
    /// <summary>Waiting because a cutscene plays and the options say to pause for them (not a problem: Resume carries on).</summary>
    public bool PausedForCutscene => State == StepperState.WaitingForUser && cutscenePaused;
    /// <summary>In a fight with an enemy that isn't done yet (a pause asked for now lands after it).</summary>
    public bool MidFight => State == StepperState.Working && !Paused && pendingAsk == null && phase == Phase.Fight && fighter.Active;
    /// <summary>
    /// Set by the run when a pause is asked for mid-fight: the enemy being fought is finished, then whatever still
    /// attacks; no other is started on, and <see cref="MidFight"/> turns false (the run pauses then). Cleared by
    /// Pause, Resume and Stop.
    /// </summary>
    public bool HoldAfterFight { get; set; }

    /// <summary>Something to show the player at once (a fight over its three minutes), since the last call; null when there's nothing.</summary>
    public string? TakeNotice()
    {
        var text = notice;
        notice = null;
        return text;
    }

    // ------------------------------------------------------------------ control

    /// <summary>Starts on an accepted quest (Quest sheet row: 65536 + the quest number).</summary>
    public void Begin(uint questRowId, StepOptions stepOptions)
    {
        if (questRowId is > 0 and < 65536) questRowId += 65536;
        Reset(stepOptions.Carryover, PublicBook());
        options = stepOptions;
        // Also for what an earlier hand-in still plays: the player wants to see them now.
        if (options.PauseForCutscenes) core.HandInSkipper.End();
        Travel.AdvancedUnstuck = core.Config.Security.AdvancedUnstuck;
        Travel.StuckAfter = TimeSpan.FromSeconds(Math.Clamp(core.Config.Security.StuckSeconds, 3, 30));
        script = QuestSteps.Script(questRowId);
        if (script == null) { Finish(StepperState.Failed, L($"Couldn't read quest {questRowId - 65536}'s data.")); return; }
        State = StepperState.Working;
        Status = L($"Starting {script.Name}");
        Note($"begin {script.Quest - 65536} \"{script.Name}\": giver {script.Giver}, product {script.Product}/{script.Materials}"
             + $"{(script.CraftStatus != 0 ? $" status {script.CraftStatus}" : "")}{(script.CraftEquip != 0 ? $" wear {script.CraftEquip}" : "")}, "
             + $"gather [{string.Join(",", script.GatherItems.Select(kv => $"{kv.Key}:{kv.Value}"))}], "
             + $"key items [{string.Join(",", script.KeyItems.Select(k => $"{k.Id}{(k.Usable ? $" act {k.Action} {(k.Ground ? "ground" : k.Self ? "self" : "target")} r{k.Range}" : "")}"))}], "
             + $"mount {(script.Mount is { } m ? $"{m.Mount} action {m.Action} r{m.Range} e{m.EffectRange}{(m.Line ? " line" : "")}{(m.CanFly ? " flies" : "")}" : "none")}, "
             + $"say [{string.Join(",", script.Say.Select(kv => $"{kv.Key}:\"{kv.Value}\""))}], emotes [{string.Join(",", script.Emotes.Select(kv => $"{kv.Key}:{kv.Value.Command}"))}], "
             + $"carry {script.CarryStatus}, rewards [{string.Join(",", script.OptionalRewards)}], options cutscenes {(options.PauseForCutscenes ? "pause" : "skip")}, say {(options.LeaveOutSay ? "off" : "on")}{(options.StopAtReport ? ", stops before the report" : "")}");
        if (script.Enemies.Count > 0)
            Note($"enemies [{QuestSteps.EnemyData(script)}], key item on objects [{string.Join(",", script.ItemObjects.Select(o => $"{o.Object}@{o.Sequence}"))}], "
                 + $"combat job for a quest accepted as a crafter or gatherer {options.CombatJob}, now on {GameState.CurrentJob} (fights: {QuestFighter.CanFight})");
    }

    public void Pause()
    {
        if (State is StepperState.Idle or StepperState.AtReport or StepperState.Done or StepperState.Failed || Paused) return;
        Paused = true;
        HoldAfterFight = false;
        pendingAsk = null;
        travel.Cancel();
        Interact.StopApproach();
        if (fighter.Active) Note($"the fight with {fighter.Name} stops for the pause");
        fighter.Stop();
        if (phase == Phase.Fight) phase = Phase.Decide;
        Status = L("Paused");
        Note("paused");
    }

    /// <summary>
    /// Carries on after a pause or after the player did a step (a waiting step is decided afresh; the hand-over and
    /// reward windows and the busy watch start their clocks again).
    /// </summary>
    public void Resume()
    {
        if (State is StepperState.Idle or StepperState.AtReport or StepperState.Done or StepperState.Failed) return;
        Paused = false;
        HoldAfterFight = false;
        cutscenePaused = false;
        if (State == StepperState.WaitingForUser)
        {
            if (memory.ResumeSite?.Territory == Services.ClientState.TerritoryType)
                SahaginSearch.RefreshResumeFloor(memory, core.Maps);
            State = StepperState.Working;
            Problem = null;
            // The player took over for a moment: the counts that asked for it start over, and the enemies given up on
            // are tried afresh (the player may have dealt with what was in the way).
            memory.GiveUps = 0;
            memory.Kills = 0;
            memory.GivenUp.Clear();
            ForgetCantHit();
        }
        pendingAsk = null;
        memory.RestSince = default;
        memory.ResetSiteRetries();
        memory.Touch(DateTime.UtcNow);
        phase = Phase.Decide;
        lastPlan = "";
        tradeSince = default;
        resultSince = default;
        blocked.Reset();
        nextSnap = default;
        Note("resumed");
    }

    public void Stop()
    {
        if (State == StepperState.Idle) return;
        travel.Cancel();
        Interact.StopApproach();
        // A pause leaves this question alone: resumed, the step goes on from its answer.
        if (phase == Phase.Dismount && dropTicket != null) Teleporter.CancelHeld();
        // A fight ends at once.
        fighter.Stop();
        Note($"stopped while {State}");
        Reset();
    }

    /// <summary>The run crafted or gathered what was asked: carry on (the hand-over and the rest).</summary>
    public void Supplied()
    {
        if (State is not (StepperState.NeedsCraft or StepperState.NeedsGather)) return;
        Note($"supplied ({State})");
        // Only high-quality copies count, and the round brought none: noted (the rules ask the player after a few).
        if (State == StepperState.NeedsCraft && needHq && QuestSteps.ItemCountHq(needItem) <= needBefore)
        {
            memory.HqMisses++;
            var name = QuestSteps.ItemName(needItem);
            Note($"[!] no high-quality {name} came of this round (miss {memory.HqMisses} of {StepRules.MaxHqMisses}); a normal-quality one doesn't count");
            Log(L($"The {name} came out normal quality, and the quest only counts high quality."), true);
        }
        BackToWork();
    }

    /// <summary>The run won't craft now (the facility access runs out soon): decide again (renew it first).</summary>
    public void Recheck(string why)
    {
        if (State is not (StepperState.NeedsCraft or StepperState.NeedsGather)) return;
        Note($"deciding again ({State}): {why}");
        BackToWork();
    }

    private void BackToWork()
    {
        Craft = null;
        Gather = null;
        State = StepperState.Working;
        memory.Touch(DateTime.UtcNow);
        phase = Phase.Decide;
        lastPlan = "";
        nextSnap = default;
    }

    /// <summary>The logged-in character's book of the day's /say and emotes, kept in the plugin's config folder.</summary>
    private static PublicAttemptStore PublicBook()
        => PublicAttemptStore.For(NavigationExperience.Character,
            Path.Combine(Services.PluginInterface.ConfigDirectory.FullName, "public_attempts"), text => DebugLog.Write("steps", text));

    /// <param name="sent">The book of /say and emotes the next quest counts in; one of its own when nothing is started.</param>
    private void Reset(CarryoverHandIn? carryover = null, PublicAttemptStore? sent = null)
    {
        State = StepperState.Idle;
        Status = "";
        Problem = null;
        Craft = null;
        Gather = null;
        Paused = false;
        script = null;
        memory = new StepMemory { Public = sent ?? new(), Carryover = carryover };
        phase = Phase.Decide;
        plan = null;
        lastPlan = "";
        waitUntil = default;
        nextSnap = default;
        nextBlockCheck = default;
        blocked.Reset();
        tries = 0;
        lastTalkedKey = 0;
        lastTalkedBase = 0;
        wasRiding = false;
        wasCarrying = false;
        sawEvent = false;
        answered = false;
        tradeSince = default;
        resultSince = default;
        resultNoted = false;
        rewardPicks = 0;
        nextRewardPick = default;
        rewardTaken = null;
        rewardListed = false;
        cutscenePaused = false;
        cutsceneNoted = "";
        needItem = 0;
        needTarget = 0;
        needHq = false;
        needBefore = 0;
        hqProduct = 0;
        fighter.Reset();
        HoldAfterFight = false;
        fightProgress = "";
        enemiesKey = "";
        enemiesSeen = "";
        spawnWaited = false;
        tripInCombat = false;
        knockedOut = false;
        pendingAsk = null;
        ForgetCantHit();
        overtimeTold = false;
        notice = null;
        engageNext = 0;
        firedAt = 0;
        firedSent = false;
        rodeOnSince = default;
        defeated.Clear();
        engagedAt = "";
        engagedKind = 0;
        lastSequence = 0;
    }

    // ------------------------------------------------------------------ the tick

    public void Tick()
    {
        if (script == null || Paused || State is StepperState.Idle or StepperState.AtReport or StepperState.Done or StepperState.Failed or StepperState.WaitingForUser) return;
        if (!Services.ClientState.IsLoggedIn || Services.Objects.LocalPlayer is not { } me) return;
        // Knocked out: nothing is done and no window is answered here. The run gets the character back up and plans again.
        if (me.IsDead)
        {
            if (!knockedOut)
            {
                knockedOut = true;
                Note($"[!] knocked out while {phase}{(fighter.Active ? $", fighting {fighter.Name}" : "")}");
                fighter.Stop();
                travel.Cancel();
                pendingAsk = null;
            }
            return;
        }
        knockedOut = false;
        var now = DateTime.UtcNow;

        // A step that's the player's came up mid-fight: until the fight is over only the defence goes on.
        if (pendingAsk != null)
        {
            TickPending(now);
            return;
        }

        // While the run crafts or gathers, only the item counts (and the facility access) are looked at.
        if (State is StepperState.NeedsCraft or StepperState.NeedsGather)
        {
            if (now < nextSnap) return;
            nextSnap = now + LookEvery;
            TickNeeds(now);
            return;
        }

        // The fight goes on every frame (its own waits are short); it's looked at four times a second below.
        if (phase == Phase.Fight) fighter.Tick();

        // The game busy (an event, a cutscene, a cast, scene tasks, combat) for long with nothing about the quest
        // changing. A fight under way has its own limits.
        var transport = phase == Phase.Travel ? travel.TransportEvent : LinkEventState.None;
        if (now >= nextBlockCheck)
        {
            nextBlockCheck = now + LookEvery;
            if (blocked.Feed(phase != Phase.Fight && QuestSteps.Busy, QuestSteps.Progress(script.Quest), now, transport != LinkEventState.None))
            {
                AskUser(QuestSteps.InCombat && !QuestSteps.Occupied
                    ? L($"You've been in combat for over {BlockWatch.Limit.TotalSeconds:0} seconds with nothing changing, and the run couldn't end it; deal with it yourself, then resume.")
                    : L($"The game has been busy (an event, a cutscene or a cast) for over {BlockWatch.Limit.TotalSeconds:0} seconds with nothing changing; finish it yourself, then resume."));
                return;
            }
        }

        // The teleport that drops a quest mount: the game may ask first whether an Aetheryte Ticket pays for it.
        if (phase == Phase.Dismount && !GameState.AreaLoads.FinishedSince(dropLoad) && Teleporter.WaitForTicket(dropTicket) is { } ticket)
        {
            if (ticket.Failed) AskUser(ticket.Status);
            else Status = ticket.Status;
            return;
        }

        if (now < waitUntil) return;
        // A transport holder starts a quest event before its window opens. Navigation ticks independently and owns
        // that event until the ride finishes. Cutscenes still honour the player's choices and pause setting.
        var inCutscene = QuestSteps.InCutscene;
        switch (StepRules.DuringTransport(transport, inCutscene))
        {
            case StepKind.Wait: return;
            case StepKind.AskUser:
                AskUser(L("Finish the open dialogue, then resume."));
                return;
        }
        if (HandleWindows(now, inCutscene)) return;

        // The trip goes on every frame (it watches the loading too); the quest is looked at four times a second.
        if (phase == Phase.Travel && !Services.Condition[ConditionFlag.Casting] && !Services.Condition[ConditionFlag.Casting87]) travel.Tick();
        if (QuestSteps.Loading || now < nextSnap) return;
        nextSnap = now + LookEvery;
        if (QuestSteps.Snapshot(script) is not { } snap) return;
        memory.ReadLines(script, snap);
        if ((phase is Phase.Decide or Phase.Settle) && script.Workshop?.CompleteEntry(plan, snap, memory) == true)
            phase = Phase.Decide;
        if (snap.ScriptRead && memory.Observe(snap.Signature(), now))
        {
            Note($"progress: {memory.Signature}");
            if (phase == Phase.Settle && !StepRules.AwaitSpawn(script, snap.Sequence, plan)) phase = Phase.Decide;
        }
        // A new sequence has its own enemies: what was learnt about the last one's kinds goes.
        if (snap.Sequence != lastSequence)
        {
            lastSequence = snap.Sequence;
            memory.IdleDefeats.Clear();
            defeated.Clear();
        }
        SettleDefeats(now);
        TryAgain(now);
        if (phase == Phase.Settle && InEvent) sawEvent = true;
        NoteHolds(snap);

        switch (phase)
        {
            case Phase.Travel: TickTravel(snap, now); return;
            case Phase.Settle: TickSettle(snap, now); return;
            case Phase.SwitchJob: TickSwitchJob(snap); return;
            case Phase.Dismount: TickDismount(snap); return;
            case Phase.GetOff: TickGetOff(snap, now); return;
            case Phase.Fight: TickFight(snap, now); return;
            default: Decide(snap, now); return;
        }
    }

    /// <summary>What the character rides and carries, as a key.</summary>
    private string Holds(StepSnapshot snap)
        => $"{snap.Mounted}|{snap.Mount}|{(script!.CarryStatus != 0 && snap.Statuses.Contains(script.CarryStatus))}";

    /// <summary>Getting on the quest mount, or picking something up to carry: counted (the rules cap getting them back), with who gave it.</summary>
    private void NoteHolds(StepSnapshot snap)
    {
        var riding = StepRules.RidingQuestMount(script!, snap);
        if (riding && !wasRiding)
        {
            memory.Mounts++;
            if (lastTalkedBase != 0) memory.MountGiver = lastTalkedBase;
            Note($"on the quest mount {snap.Mount} (from {lastTalkedBase}, time {memory.Mounts}); flying allowed {script!.Mount!.CanFly}");
        }
        else if (!riding && wasRiding) Note($"off the quest mount at sequence {snap.Sequence}");
        wasRiding = riding;

        var carrying = script!.CarryStatus != 0 && snap.Statuses.Contains(script.CarryStatus);
        if (carrying && !wasCarrying)
        {
            memory.Pickups++;
            if (lastTalkedBase != 0) memory.CarryGiver = lastTalkedBase;
            Note($"carrying (status {script.CarryStatus}, from {lastTalkedBase}, time {memory.Pickups})");
        }
        else if (!carrying && wasCarrying) Note($"no longer carrying at sequence {snap.Sequence}");
        wasCarrying = carrying;
    }

    private void Decide(StepSnapshot snap, DateTime now)
    {
        if (memory.ResumeFloor == null && memory.ResumeSite?.Territory == snap.Territory)
            SahaginSearch.RefreshResumeFloor(memory, core.Maps, retry: true);
        var next = StepRules.Decide(script!, snap, memory, now, options.LeaveOutSay, options.CombatJob, options.StopAtReport, options.EmoteAtPlace);
        hqProduct = StepRules.WantsHq(script!, snap) ? script!.Product : 0;
        NoteEnemies(snap);
        var text = next.ToString();
        if (text != lastPlan)
        {
            lastPlan = text;
            Note($"seq {snap.Sequence} -> {text}");
        }
        plan = next;
        memory.ResetSiteRetries(next);
        tries = 0;
        faced = false;
        pendingFire = false;
        if (HandsOver(next)) return;
        switch (next.Kind)
        {
            case StepKind.Wait:
                Status = next.What == "busy" ? Status : Capital(next.What);
                Wait(0.3);
                return;
            case StepKind.Done:
                Finish(StepperState.Done, null);
                if (!options.PauseForCutscenes) core.HandInSkipper.Begin(script!.Quest);
                Log(L($"Finished {script!.Name}."), false);
                return;
            case StepKind.Failed:
                Finish(StepperState.Failed, next.What);
                return;
            case StepKind.ReportLater:
                Finish(StepperState.AtReport, null);
                return;
            case StepKind.AskUser:
                AskUser(next.What);
                return;
            case StepKind.Craft:
                Craft = new CraftNeed(next.Id, next.Other, next.Count, snap.AcceptJob, script!.CraftStatus, script.CraftEquip, next.Hq);
                needItem = next.Id;
                needHq = next.Hq;
                needBefore = next.Hq ? snap.CountHq(next.Id) : snap.Count(next.Id);
                needTarget = needBefore + next.Count;
                State = StepperState.NeedsCraft;
                Status = next.Hq ? L($"Crafting {next.Count}x {QuestSteps.ItemName(next.Id)} (high quality)") : L($"Crafting {next.Count}x {QuestSteps.ItemName(next.Id)}");
                Note($"needs craft: {Craft}");
                return;
            case StepKind.Gather:
            {
                var place = QuestSteps.GatherPlace(next.Id);
                if (next.Territory != 0 && next.Territory != snap.Territory)
                {
                    // The gathering area is in another zone (Elysion): get there first.
                    var spot = next.Spot ?? (place is { } at ? new Vector3(at.Centre.X, 0, at.Centre.Y) : null);
                    if (spot == null) { AskUser(L($"Couldn't tell where to gather {QuestSteps.ItemName(next.Id)}; gather it yourself, then resume.")); return; }
                    Approach(next with { Kind = StepKind.Go, What = "the gathering area", Spot = spot, Within = Math.Max(10f, next.Within), Height = next.Spot != null }, snap);
                    return;
                }
                var centre = next.Spot ?? (place is { } pl ? new Vector3(pl.Centre.X, snap.Player.Y, pl.Centre.Y) : snap.Player);
                Gather = new GatherNeed(next.Id, next.Count, place?.Base ?? 0, snap.Territory, centre, next.Spot != null ? next.Within : place?.Radius ?? 0, snap.AcceptJob);
                needItem = next.Id;
                needHq = false;
                needTarget = snap.Count(next.Id) + next.Count;
                State = StepperState.NeedsGather;
                Status = L($"Gathering {next.Count}x {QuestSteps.ItemName(next.Id)}");
                Note($"needs gather: {Gather}");
                return;
            }
            case StepKind.SwitchJob:
                phase = Phase.SwitchJob;
                return;
            case StepKind.Dismount:
                phase = Phase.Dismount;
                dropTicket = null;
                return;
            default:
                Approach(next, snap);
                return;
        }
    }

    /// <summary>Travels to the plan's target or spot, or acts right away when it's already in reach.</summary>
    /// <param name="redirect">
    /// A trip is under way to another goal of the same quest (its marker): the new goal is handed to it while the character keeps moving
    /// where it can (<see cref="QuestTravel.Redirect"/>); otherwise that trip is stopped first, as before.
    /// </param>
    private void Approach(StepPlan p, StepSnapshot snap, bool redirect = false)
    {
        if (HandsOver(p)) return;
        if (p.Ashore)
            p = p with { Spot = SahaginSearch.ShoreGoal(snap.Player, p.Spot!.Value,
                (point, across, rise) => core.Maps.Nearest(point, across, rise, walkOnly: true), Note) };
        plan = p;
        siteFloor = p.ExactSite && p.Level == memory.ResumeSite?.Level ? memory.ResumeFloor : null;
        approachSequence = snap.Sequence;
        var zone = p.Territory != 0 ? p.Territory : snap.Territory;
        var ridingOwn = StepRules.RidingQuestMount(script!, snap);
        var giver = ridingOwn ? 0u : GiverApproach.ForStep(script!, p, zone);
        if (!p.Ashore && zone == snap.Territory && InReach(p, snap.Player, ridingOwn) && !WouldDropBeside(p, snap)
            && (giver == 0 || QuestTravel.ActionAtGiver(QuestTravel.GiverNpc(zone, giver)) == GiverAction.Talk))
        {
            if (redirect) travel.Cancel();
            Act(p, snap);
            return;
        }
        var to = p.Target?.Position ?? p.Spot ?? snap.Player;
        var onFoot = p.OnFoot || p.Ashore;
        var target = p.Target;
        var enemy = p.Enemy;
        var noFly = p.NoFly || StepRules.RidingGroundQuestMount(script!, snap);
        var modeChanged = travel.OnFoot != onFoot || travel.NoFly != noFly || travel.KeepMount != ridingOwn;
        // For a step done at someone (talk, emote, item), the trip ends a little inside the reach: ending right on its
        // edge, a target that shifts a hair (a hovering moogle) is out of reach again, and the trip starts over. An
        // enemy moves more: a little further inside.
        var within = target != null && p.Kind is StepKind.Talk or StepKind.Emote or StepKind.UseItem ? Math.Max(1.5f, p.Within - 0.5f)
            : enemy != null ? Math.Max(2f, p.Within - 2f)
            : p.Within;
        Func<Vector3?>? seen = target != null ? () => Live(target)?.Position
            : enemy != null ? () => QuestSteps.FindEnemy(enemy.Id)?.Position
            : p.ExactSite ? () => SiteGoal(p)
            : p.Ashore || script!.Workshop?.IsGolemRange(p) == true ? () => p.Spot
            : null;
        tripInCombat = snap.InCombat;
        rodeOnSince = default;
        var knownHeight = p.Target != null || p.Enemy != null || (p.Spot != null && p.Height);
        if (!redirect || !travel.Redirect(Describe(p), zone, to, within, seen, knownHeight, giver, p, modeChanged))
        {
            if (redirect) travel.Cancel();
            travel.OnFoot = onFoot;
            travel.NoFly = noFly;
            travel.KeepMount = ridingOwn;
            travel.FailFast = enemy != null;
            travel.StayHere = script!.Ferry is { } ferry && ferry.Across(snap.Territory, snap.Player) && ferry.Across(zone, to);
            travel.LeaveByLink = script.Ferry?.LeavesByLink(snap, zone, to) == true;
            travel.GoTo(Describe(p), zone, to, within, seen, knownHeight: knownHeight, giver: giver, step: p);
        }
        else travel.FailFast = enemy != null;
        Status = Capital(Describe(p));
        phase = Phase.Travel;
        nextLook = DateTime.UtcNow.AddSeconds(2);
    }

    /// <summary>On the way (the trip itself is ticked every frame in <see cref="Tick"/>).</summary>
    private void TickTravel(StepSnapshot snap, DateTime now)
    {
        Status = travel.Status;
        var p = plan!;
        if (travel.SteeringConflict)
        {
            AskUser(L($"{travel.Failure} Stop the other movement, then resume."));
            return;
        }
        if (!travel.AtPortal && !(travel.Current == QuestTravel.State.Failed && Navigator.Failure?.ByPlayer == true)
            && (snap.AdvancedFrom(approachSequence) || p.ReachedShore(snap)))
        {
            travel.Cancel();
            if (p.Ashore) memory.ResetShoreRetries();
            phase = Phase.Decide;
            lastPlan = "";
            return;
        }
        // Attacked on the way, on a combat job: the fight comes first (not from the air: nothing follows there). On one's
        // own mount the trip rides on past what isn't of the quest's kinds (it's soon left behind); that is fought once
        // it keeps up for long (StepRules.RidesOn). Otherwise a trip goes on under attack only when it's to the enemy
        // that attacks: the game mounts and teleports nobody in combat, and walking on with something attached only
        // drags it along.
        if (!snap.InCombat) rodeOnSince = default;
        if (snap.InCombat && snap.Fighter && !snap.Flying && !travel.AtPortal && StepRules.RidesOn(script!, snap, rodeOnSince, now))
        {
            if (rodeOnSince == default)
            {
                rodeOnSince = now;
                Note("attacked on the way by something that isn't one of the quest's kinds: riding on");
                NoteEnemies(snap);
            }
        }
        else if (snap.InCombat && snap.Fighter && !snap.Flying && !travel.AtPortal)
        {
            var back = StepRules.Decide(script!, snap, memory, now, options.LeaveOutSay, options.CombatJob, emoteAtPlace: options.EmoteAtPlace);
            if (back.Enemy != null && back.Kind is (StepKind.Fight or StepKind.MountAction)
                && (back.Enemy.Id != p.Enemy?.Id || back.OnFoot && !p.OnFoot))
            {
                Note($"attacked on the way{(rodeOnSince != default ? $" for over {StepRules.RideOnFor.TotalSeconds:0} seconds" : "")}: {back}");
                NoteEnemies(snap);
                travel.Cancel();
                lastPlan = back.ToString();
                Approach(back, snap);
                return;
            }
            var ridingQuest = StepRules.RidingQuestMount(script!, snap);
            var toAttacker = p.Enemy != null && snap.Hostiles.Any(e => e.Id == p.Enemy.Id && e.AttacksMe);
            if (!toAttacker && StepRules.AttackedOnCombatJob(snap, ridingQuest))
            {
                Note($"attacked on the way to {Describe(p)}: the trip stops ({back})");
                NoteEnemies(snap);
                travel.Cancel();
                phase = Phase.Decide;
                lastPlan = "";
                return;
            }
        }
        if (p.Kind is (StepKind.Fight or StepKind.MountAction) && p.Enemy is { } planned && !snap.Busy && !travel.AtPortal && !travel.VisitingGiver)
        {
            var target = EnemyRules.PlannedTarget(script!, snap, memory, planned, p.Territory, mountAction: p.Kind == StepKind.MountAction);
            if (target == null)
            {
                Note($"on the way, {planned.Name} was no longer ours to fight");
                travel.Cancel();
                phase = Phase.Decide;
                lastPlan = "";
                return;
            }
            if (travel.Current == QuestTravel.State.Failed && Navigator.Failure?.ByPlayer != true && StepRules.RetryFightOnFoot(p, snap))
            {
                Note($"couldn't ride to {target.Name}; trying the approach on foot");
                travel.Cancel();
                Approach(p with { Enemy = target, Spot = target.Position, OnFoot = true }, snap);
                return;
            }
        }
        if (p.Kind != StepKind.Go && (p.Target != null || p.Enemy != null) && !travel.AtPortal && !travel.VisitingGiver && snap.Territory == (p.Territory != 0 ? p.Territory : snap.Territory)
            && InReach(p, snap.Player) && !WouldDropBeside(p, snap))
        {
            travel.Cancel();
            Act(p, snap);
            return;
        }
        // A trip that started under attack went off on foot, by a reading that may be the last calm look's. The attack
        // over: decide afresh (the quest's script can be asked again, and a long way is ridden).
        if (tripInCombat && !snap.InCombat && p.Enemy == null)
        {
            tripInCombat = false;
            if (!travel.AtPortal && !snap.Busy && travel.Current is not (QuestTravel.State.Arrived or QuestTravel.State.Failed))
            {
                Note("no longer attacked: deciding the step afresh (the trip had started on foot, in combat)");
                travel.Cancel();
                phase = Phase.Decide;
                lastPlan = "";
                return;
            }
        }
        if (travel.Current == QuestTravel.State.Failed)
        {
            // An enemy that can't be got to is given up on (the next one, or the player after two); one that attacks
            // is left for now (the rules wait while it attacks).
            if (p.Enemy != null)
            {
                if (snap.Hostiles.Any(e => e.Id == p.Enemy.Id && e.AttacksMe)) CantHit(p.Enemy.Id, p.Enemy.Name, L($"couldn't get to it ({travel.Failure})"), now);
                else GiveUp(p.Enemy.Id, p.Enemy.Name, L($"couldn't get to it ({travel.Failure})"));
                phase = Phase.Decide;
                lastPlan = "";
                return;
            }
            // The workshop has six possible golem sites. A ledge at one should not end the search.
            if (Navigator.Failure?.ByPlayer != true && NextGolemRange(p, snap, travel.Failure)) return;
            if (script?.Sahagin?.TryAnotherSite(script, p, snap, memory, travel.RouteRefusal, siteFloor) == true)
            {
                Note($"couldn't reach Sahagin search target {p.Target?.BaseId ?? p.Level} ({travel.Failure}), trying another");
                phase = Phase.Decide;
                lastPlan = "";
                return;
            }
            AskUser(L($"Couldn't get to {Describe(p)}: {travel.Failure} Go there yourself, then resume."));
            return;
        }
        // Going for an enemy that is no more (someone else got to it first): decide again.
        if (p.Kind != StepKind.Fight && p.Enemy != null && now >= nextLook)
        {
            nextLook = now.AddSeconds(1);
            if (QuestSteps.FindEnemy(p.Enemy.Id) is not { IsDead: false })
            {
                Note($"on the way, {p.Enemy.Name} ({p.Enemy.BaseId}) was gone");
                travel.Cancel();
                phase = Phase.Decide;
                lastPlan = "";
                return;
            }
        }
        if (travel.Current == QuestTravel.State.Arrived)
        {
            Act(p, snap);
            return;
        }
        // On the way to a marker or spot: a target coming into view takes over.
        if (p.Kind == StepKind.Go && now >= nextLook && !travel.AtPortal && !travel.VisitingGiver)
        {
            nextLook = now.AddSeconds(2);
            var again = StepRules.Decide(script!, snap, memory, now, options.LeaveOutSay, options.CombatJob, options.StopAtReport, options.EmoteAtPlace);
            if ((again.Target != null || again.Enemy != null) && again.Kind != StepKind.Go)
            {
                Note($"on the way, {again.Target?.Name ?? again.Enemy!.Name} came into view: {again}");
                if (again.Enemy != null) NoteEnemies(snap);
                lastPlan = again.ToString();
                // The trip takes the new goal while moving where it can (a mount stopping in the air each time reads as a bot).
                Approach(again, snap, redirect: true);
            }
        }
    }

    private bool NextGolemRange(StepPlan p, StepSnapshot snap, string? reason)
    {
        if (script?.Workshop?.TryAnotherRange(p, snap, memory) != true) return false;
        Note($"couldn't reach golem site {p.Level} ({reason}); trying another");
        phase = Phase.Decide;
        lastPlan = "";
        return true;
    }

    /// <summary>Does the plan's step once, then waits for it to count.</summary>
    private void Act(StepPlan p, StepSnapshot snap)
    {
        if (HandsOver(p)) return;
        var now = DateTime.UtcNow;
        plan = p;
        phase = Phase.Settle;
        settleUntil = now + SettleTalk;
        sawEvent = false;
        answered = false;
        holdsAtAct = Holds(snap);
        actedOn = (memory.Lines, snap.Territory, snap.Player);
        spawnWaited = false;
        if (p.Kind == StepKind.Go)
        {
            if (p.Ashore)
            {
                phase = Phase.Decide;
                if (memory.CheckSite(p, snap) == SiteArrival.Ask)
                    AskUser(L("Couldn't get ashore after three attempts. Swim to the island, then resume."));
                else Wait(0.5);
                return;
            }
            if (p.ExactSite)
            {
                switch (memory.CheckSite(p, snap, SiteGoal(p).Y))
                {
                    case SiteArrival.Retry:
                        phase = Phase.Decide;
                        return;
                    case SiteArrival.Ask:
                        AskUser(L("Couldn't reach the search spot after three attempts. Walk closer to it, then resume."));
                        return;
                }
            }
            if (script?.Workshop?.IsGolemRange(p) == true && !KoboldWorkshop.AtGolemRange(p, snap.Player))
            {
                if (!NextGolemRange(p, snap, "outside the trigger after arrival"))
                    AskUser(L("Couldn't reach the last golem site. Walk to it near the swaystone, then resume."));
                return;
            }
            Status = L($"Looking around {Describe(p)}");
            settleUntil = now + LookAround;
            return;
        }
        // An event, a cast or loading holds a step back. Combat alone doesn't: the fight is fought, and a class that
        // doesn't fight tries its step anyway (the game says whether it lets it happen).
        if (QuestSteps.Occupied) { phase = Phase.Decide; Wait(0.3); return; }
        // Arrived as another class than the step is done as (an Ixal hand-over is travelled to on the combat job):
        // decided afresh, which puts the class on first.
        if (p.Job != 0 && snap.Job != p.Job)
        {
            Note($"arrived as {Abbreviation(snap.Job)}; the step is done as {Abbreviation(p.Job)}: deciding afresh");
            phase = Phase.Decide;
            lastPlan = "";
            Wait(0.3);
            return;
        }
        // A phrase or an emote is sent once only: not while in combat, where the game may not count it (talks and key
        // items are tried all the same).
        if (p.Public && QuestSteps.InCombat)
        {
            phase = Phase.Decide;
            Wait(0.5);
            return;
        }

        // Talking, emotes and key items don't work from one's own mount (the quest mount's action does), and no fight is
        // started from it.
        var onOwnMount = snap.Mounted && !StepRules.RidingQuestMount(script!, snap);
        if (onOwnMount && p.Kind is StepKind.Talk or StepKind.Emote or StepKind.UseItem or StepKind.Fight)
        {
            phase = Phase.GetOff;
            getOffSince = now;
            nextGetOff = default;
            getOffPresses = 0;
            Status = L("Getting off the mount");
            return;
        }

        if (p.Kind == StepKind.Fight)
        {
            StartFight(p, snap);
            return;
        }

        var target = LiveTarget(p);
        if (p.Target != null && target == null)
        {
            Note($"{p.Target.Name} ({p.Target.BaseId}) isn't there any more");
            memory.Tried.Add(p.Target.Key);
            phase = Phase.Decide;
            return;
        }
        if (p.Enemy != null && target == null)
        {
            Note($"{p.Enemy.Name} ({p.Enemy.BaseId}) isn't there any more");
            phase = Phase.Decide;
            return;
        }

        switch (p.Kind)
        {
            case StepKind.Talk:
                Status = L($"Talking to {target!.Name.TextValue}");
                lastTalkedKey = p.Target!.Key;
                lastTalkedBase = target.BaseId;
                var talked = QuestSteps.Talk(target, travels: script!.Territories.Count > 0,
                    mayRide: !p.OnFoot && !StepRules.RidingQuestMount(script!, snap), mayStep: p.MayStepCloser);
                if (talked != true) Note($"talking to {target.Name.TextValue} didn't start");
                // Only a click that went out is a try: while the talk guard waits or steps nearer, the click from there is still to come.
                if (!talked.HasValue) return;
                memory.Note(p.Key, now);
                Note($"talk {target.Name.TextValue} ({target.BaseId}) {Interact.Distance(target):0.0} yalms away, try {memory.Count(p.Key)}");
                return;

            case StepKind.Say:
            {
                // Counted before it's sent: whatever happens next, it isn't sent twice.
                var said = memory.Public.Note(p.Key, now).Count;
                if (!QuestSteps.Say(p.Text!)) { AskUser(L($"Couldn't say “{p.Text}”; say it yourself, then resume.")); return; }
                settleUntil = now + SettlePublic;
                Status = L($"Said “{p.Text}”");
                Note($"say \"{p.Text}\" near {p.Target?.Name ?? "the spot"} ({(target != null ? Interact.Distance(target).ToString("0.0") : "?")} yalms), attempt {said} of {StepRules.PublicTries(StepKind.Say)}, key {p.Key}");
                Log(target != null ? L($"Said “{p.Text}” to {target.Name.TextValue}.") : L($"Said “{p.Text}”."), false);
                return;
            }

            case StepKind.Emote when p.Target == null && p.Spot != null:
            {
                // An emote at a place (no one to do it at): once, then the step is left to count. A try counts once it's sent.
                if (Seat.IsSeatEmote(p.Id)) Seat.KeepOwnPose(SettlePublic + OwnPoseMargin);
                if (!QuestSteps.EmoteHere(p.Text!)) { AskUser(L($"Couldn't do {p.Text}; do it yourself at the marked place, then resume.")); return; }
                var emoted = memory.Public.Note(p.Key, now).Count;
                settleUntil = now + SettlePublic;
                Status = L($"{p.Text} at the marked place");
                Note($"emote {p.Text} ({p.Id}) at the spot of level {p.Level}, {Vector3.Distance(snap.Player, p.Spot.Value):0.0} yalms from it, attempt {emoted} of {StepRules.PublicTries(StepKind.Emote)}, key {p.Key}");
                Log(emoted > 1 ? L($"Did {p.Text} at the marked place again.") : L($"Did {p.Text} at the marked place."), false);
                return;
            }

            case StepKind.Emote:
            {
                if (target == null) { AskUser(L($"Couldn't do {p.Text}; do it yourself at {p.Target?.Name}, then resume.")); return; }
                var emoted = memory.Public.Note(p.Key, now).Count;
                // A quest that asks for /sit or /groundsit: the stand-up before the run's next action leaves this seat alone
                // while the step waits for the game to count it.
                if (Seat.IsSeatEmote(p.Id)) Seat.KeepOwnPose(SettlePublic + OwnPoseMargin);
                if (!QuestSteps.Emote(target, p.Text!)) { AskUser(L($"Couldn't do {p.Text}; do it yourself at {p.Target?.Name}, then resume.")); return; }
                settleUntil = now + SettlePublic;
                Status = L($"{p.Text} at {target.Name.TextValue}");
                Note($"emote {p.Text} ({p.Id}) at {target.Name.TextValue} ({target.BaseId}) {Interact.Distance(target):0.0} yalms away, attempt {emoted} of {StepRules.PublicTries(StepKind.Emote)}, key {p.Key}");
                Log(emoted > 1 ? L($"Did {p.Text} at {target.Name.TextValue} again.") : L($"Did {p.Text} at {target.Name.TextValue}."), false);
                return;
            }

            case StepKind.UseItem:
            {
                var used = QuestSteps.UseKeyItem(p.Id, p.Use, target, p.Spot, out var why);
                if (!used && why == InvalidTarget && p.Target != null)
                {
                    // The game says the item isn't for this one ("Invalid target"): it's to be talked to instead. Not a
                    // try at it, and it isn't left out: the step is decided again with the item kept off it.
                    memory.RefusedItem(snap, p.Id, p.Target.Key);
                    memory.Attempts.Remove(p.Key);
                    Note($"use item {p.Id} on {target?.Name.TextValue ?? p.Target.Name} ({p.Target.BaseId}): the game says it isn't a target for the item (status {why}); talking to it instead");
                    phase = Phase.Decide;
                    lastPlan = "";
                    Wait(0.3);
                    return;
                }
                memory.Note(p.Key, now);
                Status = L($"Using the {QuestSteps.ItemName(p.Id)}");
                settleUntil = now + SettleTalk + TimeSpan.FromSeconds(script!.KeyItems.FirstOrDefault(k => k.Id == p.Id)?.CastSeconds ?? 0);
                Note($"use item {p.Id} ({p.Use}) on {target?.Name.TextValue ?? "the spot"} {(target != null ? Interact.Distance(target).ToString("0.0") + " yalms" : "")}: {(used ? "sent" : "refused")}, status {why}, try {memory.Count(p.Key)}");
                return;
            }

            case StepKind.MountAction:
            {
                // An action that goes out in a line: turn to the target first, and let the turn settle.
                if (p.Face && target != null && !faced)
                {
                    QuestSteps.Face(target.Position);
                    faced = true;
                    pendingFire = true;
                    settleUntil = DateTime.MinValue;
                    Wait(0.4);
                    return;
                }
                Fire(p, target, snap, now);
                return;
            }
        }
    }

    /// <summary>The quest mount's action, after turning when it needed that.</summary>
    private bool pendingFire;

    private void Fire(StepPlan p, IGameObject? target, StepSnapshot snap, DateTime now)
    {
        pendingFire = false;
        if (target is not { IsTargetable: true } || !StepRules.MountTargetStillValid(script!, snap, memory, p, approachSequence))
        {
            Note("mount action held: the quest target changed or is out of reach");
            phase = Phase.Decide;
            lastPlan = "";
            faced = false;
            return;
        }
        var self = script!.Mount is { } m && m.Range <= 0;
        if (p.Face && target != null && !QuestSteps.Facing(target.Position)) QuestSteps.Face(target.Position);
        // Thrown at the target's place on the ground (the hippo cart's gulal), around the rider, or on the target.
        uint why;
        var used = p.Use == ItemUse.Ground && target != null
            ? QuestSteps.UseMountAction(p.Id, null, out why, target.Position)
            : QuestSteps.UseMountAction(p.Id, self ? null : target, out why);
        // Only a use the game took is a try: a refusal (the recast, out of range) is counted on its own, and waited out
        // for a moment only. An enemy's health just before tells afterwards whether the action did anything to it.
        memory.Note(used ? p.Key : p.Key + ":refused", now);
        firedSent = used;
        firedAt = p.Enemy?.Id ?? 0;
        firedHp = used && target is IBattleNpc hit ? hit.CurrentHp : 0;
        phase = Phase.Settle;
        settleUntil = now + (used ? SettleTalk : TimeSpan.FromSeconds(1.5));
        var spotName = target?.Name.TextValue ?? L("the spot");
        Status = L($"Using the mount's action on {spotName}");
        Note($"mount action {p.Id} on {target?.Name.TextValue ?? "self"} ({target?.BaseId ?? 0}) {(target != null ? Interact.Distance(target).ToString("0.0") + " yalms" : "")}"
             + $"{(p.Face ? $", facing {(target != null && QuestSteps.Facing(target.Position) ? "yes" : "no")}" : "")}{(p.Use == ItemUse.Ground ? ", at its place on the ground" : "")}: {(used ? "sent" : "refused")}, status {why}, try {memory.Count(p.Key)}");
    }

    private void TickSettle(StepSnapshot snap, DateTime now)
    {
        var p = plan!;
        if (pendingFire)
        {
            Fire(p, LiveTarget(p), snap, now);
            return;
        }
        // One of the quest's enemies turned up, or something attacks: the fight comes first (unless the step itself is
        // about an enemy: the quest mount's action is given its time).
        if (p.Enemy == null && snap.Fighter && !snap.Busy && EnemyRules.Next(script!, snap, memory) != null)
        {
            var fight = StepRules.Decide(script!, snap, memory, now, options.LeaveOutSay, options.CombatJob, emoteAtPlace: options.EmoteAtPlace);
            if (fight.Enemy != null && fight.Kind is StepKind.Fight or StepKind.MountAction)
            {
                NoteEnemies(snap);
                lastPlan = fight.ToString();
                Note($"seq {snap.Sequence} -> {lastPlan}");
                tries = 0;
                faced = false;
                Approach(fight, snap);
                return;
            }
        }
        // A cast, an event or its talk is still playing out: the wait starts after it (the busy watch bounds it).
        // Combat alone doesn't hold it up.
        if (QuestSteps.Occupied)
        {
            if (InEvent) sawEvent = true;
            var after = now.AddSeconds(1.5);
            if (settleUntil < after) settleUntil = after;
            return;
        }
        if (now < settleUntil) return;
        // What was just done may call the quest's enemies (an object used, a key item, a place walked into): a moment
        // more for them to appear, once.
        if (!spawnWaited && StepRules.StartSpawnWait(script!, snap, p))
        {
            spawnWaited = true;
            settleUntil = now + SpawnWait;
            return;
        }
        if (p.Kind == StepKind.Go)
        {
            // Only a look the quest's script could be asked at counts: one in the middle of a fight saw nothing.
            var seen = snap.ScriptRead && !snap.Remembered;
            memory.FinishLook(p, seen, spawnWaited);
            Note($"looked around {Describe(p)}: {(seen ? "nothing to do there yet" : "in combat, so nothing could be read there")}");
        }
        else if (p.Kind == StepKind.Talk && p.Target is { Kind: StepObjectKind.Object } decoy && sawEvent)
        {
            // An object whose scene played without moving the quest: "not this one". Not tried again on these lines, a portal
            // only from where it led.
            var portal = StepRules.PortalAt(decoy, actedOn.Zone, actedOn.At, snap, memory, actedOn.Lines);
            memory.Decoy(actedOn.Lines, decoy.Key, portal);
            Note($"{decoy.Name} ({decoy.BaseId}) played its scene without anything changing: "
                 + (portal != null ? "it moved the character, so it's left alone away from it" : "a decoy on these lines"));
        }
        else if (p.Kind == StepKind.MountAction && !firedSent)
        {
            // The game keeps refusing the action on it (never in range, never ready): on to something else.
            if (memory.Count(p.Key + ":refused") >= MountRefusals)
            {
                memory.Attempts.Remove(p.Key + ":refused");
                if (p.Enemy != null) Leave(p.Enemy.Id, p.Enemy.Name, L($"the game refused the quest mount's action on it {MountRefusals} times"));
                else if (p.Target != null)
                {
                    memory.Tried.Add(p.Target.Key);
                    Note($"the game refused the quest mount's action on {p.Target.Name} ({p.Target.BaseId}) {MountRefusals} times; trying something else");
                }
            }
        }
        else if (p.Kind == StepKind.MountAction && p.Enemy != null)
        {
            // Whether the action did anything to that enemy is its health before and after (or it being gone). A use
            // that did isn't a try that came to nothing; after a few that did nothing the enemy is left (not counted
            // among the fights given up: the mount rides on to the next).
            var mob = QuestSteps.FindEnemy(p.Enemy.Id);
            if (mob == null || mob.IsDead || (firedAt == p.Enemy.Id && mob.CurrentHp < firedHp)) memory.Attempts.Remove(p.Key);
            else if (memory.Count(p.Key) >= StepRules.InteractTries)
            {
                memory.Attempts.Remove(p.Key);
                Leave(p.Enemy.Id, p.Enemy.Name, L($"the quest mount's action did nothing to it in {StepRules.InteractTries} uses (its health stayed at {mob.CurrentHp * 100 / Math.Max(1, mob.MaxHp)}%)"));
            }
        }
        else if (p.Kind == StepKind.Talk && p.Marked && p.Target is { Kind: StepObjectKind.Npc } npc && sawEvent && !answered && !snap.InCombat
                 && npc.BaseId != memory.CarryGiver && npc.BaseId != memory.MountGiver && Holds(snap) == holdsAtAct
                 && StepRules.PointsElsewhere(script!, snap, npc.BaseId))
        {
            // Their scene played and nothing changed, and the open to-do lines point elsewhere too (carrying the limpet
            // bomb, Ba Go only says to hurry to the furnace): on to the other place, not the same talk again.
            memory.Tried.Add(npc.Key);
            Note($"talked to {npc.Name} ({npc.BaseId}): the scene played without anything changing, and the open to-do lines point elsewhere; on to those");
        }
        else if (p is { Kind: StepKind.UseItem, Target: null, Level: not 0 } && memory.Count(p.Key) >= StepRules.InteractTries)
        {
            // Used on the character in the marked area that often without the quest moving: under attack the tries don't
            // count; otherwise that area is done with, so the next marker is looked at, or the player is asked.
            if (snap.InCombat) memory.Attempts.Remove(p.Key);
            else
            {
                memory.Looked.Add(p.Level);
                Note($"used item {p.Id} in the marked area (level {p.Level}) {StepRules.InteractTries} times without anything changing; trying something else");
            }
        }
        else if (!p.Public && p.Target != null
                 && StepRules.TriedOut(p.Kind, memory.Count(p.Key), LiveTarget(p) is { } asked && Interact.Refusal(asked) != null))
        {
            var count = memory.Count(p.Key);
            if (snap.InCombat)
            {
                // Under attack the game may refuse a talk or an item: those tries don't count against the target (the
                // busy watch bounds how long this goes on).
                memory.Attempts.Remove(p.Key);
                Note($"{p.Kind} on {p.Target.Name} ({p.Target.BaseId}) {count} times while in combat without anything changing; trying again");
            }
            else
            {
                memory.Tried.Add(p.Target.Key);
                // The game wouldn't let the character do it from anywhere it got to: kept, so that is the reason if nothing else works.
                if (LiveTarget(p) is { } live && Interact.Refusal(live) is { } why)
                {
                    memory.Unreached[p.Target.Key] = why.TrimEnd('.') + ".";
                    Note($"{p.Kind} on {p.Target.Name} ({p.Target.BaseId}): out of reach ({why})");
                }
                Note($"{p.Kind} on {p.Target.Name} ({p.Target.BaseId}) {count} times without anything changing; trying something else");
            }
        }
        phase = Phase.Decide;
    }

    private void TickSwitchJob(StepSnapshot snap)
    {
        var job = plan!.Id;
        if (snap.Job == job) { phase = Phase.Decide; return; }
        // The game changes no class in combat: decide again (fight back, or wait it out).
        if (snap.InCombat) { phase = Phase.Decide; Wait(0.5); return; }
        // Back to the class the quest was accepted as, or (a quest accepted as a crafter or gatherer) onto the combat job for its fight.
        var own = job == snap.AcceptJob;
        var which = own ? L("the class this quest was accepted as") : L("the combat job for this quest's fight (Settings, Monster drops)");
        if (++tries > 3) { AskUser(own ? L($"Couldn't change back to {Abbreviation(job)}, {which}; change yourself, then resume.") : L($"Couldn't change to {Abbreviation(job)}, {which}; change yourself, then resume.")); return; }
        var set = GameState.BestGearset(job);
        if (set < 0) { AskUser(L($"No gearset for {Abbreviation(job)}, {which}; change to it yourself, then resume.")); return; }
        Note($"changing to gearset {set + 1} ({Abbreviation(job)}), {(own ? "the class the quest was accepted as" : "the combat job for the fight")}");
        GameState.EquipGearset(set);
        Status = L($"Changing to {Abbreviation(job)}");
        Wait(2);
    }

    /// <summary>
    /// Off one's own mount for a step done on foot (talking, an emote, a key item). From the air the game lands on the
    /// first press of Dismount and gets off on the next, a second or two apart; nothing else is started meanwhile (a new
    /// trip would take off again, and the landing would start over). Then the step is decided afresh.
    /// </summary>
    private void TickGetOff(StepSnapshot snap, DateTime now)
    {
        if (!snap.Mounted)
        {
            Note($"off the mount ({getOffPresses} {(getOffPresses == 1 ? "press" : "presses")}, {(now - getOffSince).TotalSeconds:0.0} s)");
            phase = Phase.Decide;
            Wait(0.5);
            return;
        }
        if (now - getOffSince > GetOffPatience)
        {
            Note($"[!] still mounted after {getOffPresses} presses of Dismount ({(snap.Flying ? "in the air" : "on the ground")})");
            AskUser(L("Couldn't get off the mount here; get off it yourself, then resume."));
            return;
        }
        if (now < nextGetOff) return;
        nextGetOff = now + GetOffEvery;
        var sent = QuestSteps.GetOff();
        getOffPresses++;
        if (getOffPresses == 1 || !sent)
            Note($"getting off the mount ({(snap.Flying ? "in the air: the game lands first" : "on the ground")}), press {getOffPresses}{(sent ? "" : ": refused for now")}");
    }

    /// <summary>Off the quest mount at the report (the rules ask the player before then); a teleport drops it when getting off doesn't, once per quest.</summary>
    private void TickDismount(StepSnapshot snap)
    {
        if (!snap.Mounted) { phase = Phase.Decide; Wait(0.5); return; }
        tries++;
        if (tries <= 3)
        {
            Note($"getting off the quest mount (try {tries})");
            QuestSteps.GetOff();
            Status = L("Getting off the quest mount");
            Wait(2);
            return;
        }
        // The game didn't let go of the quest mount: a teleport drops it (as other tools do), once per quest.
        if (tries == 4 && memory.DropTeleports < StepRules.MaxDropTeleports
            && Teleporter.NearestTo(snap.Territory, snap.Player) is { } dest && Teleporter.Teleport(dest, out dropTicket) == null)
        {
            dropLoad = GameState.AreaLoads.Sequence;
            memory.DropTeleports++;
            Note($"the quest mount stays; teleporting to {dest.Name} to drop it");
            MoveIntent.Expect(40, "dropping the quest mount");
            Status = L("Teleporting to drop the quest mount");
            Wait(8);
            return;
        }
        if (QuestSteps.Busy) { Wait(1); return; }
        AskUser(L("Couldn't get off the quest mount; get off (or teleport), then resume."));
    }

    // ------------------------------------------------------------------ the fight

    /// <summary>Starts on the plan's enemy (on foot, close enough for the fight to close the rest).</summary>
    private void StartFight(StepPlan p, StepSnapshot snap)
    {
        // A trip can outlast the objective or another player can engage the mob on the way.
        var target = p.Enemy!;
        var enemy = EnemyRules.PlannedTarget(script!, snap, memory, target, p.Territory);
        if (enemy == null)
        {
            Note($"{target.Name} is no longer a target for this fight");
            phase = Phase.Decide;
            Wait(0.3);
            return;
        }
        phase = Phase.Fight;
        fightProgress = QuestSteps.Progress(script!.Quest);
        engageNext = 0;
        Engage(enemy, snap);
    }

    /// <summary>
    /// Hands an enemy to the fighter, with everything the filter went by in the log. It isn't one the run fought yet:
    /// that's once it turns on the character or loses health to the run's attack (<see cref="NoteStrikes"/>).
    /// </summary>
    private void Engage(StepEnemy enemy, StepSnapshot snap)
    {
        var onlyItem = EnemyRules.ItemOnly(script!, snap, enemy);
        var territory = snap.Territory;
        fighter.Engage(enemy, onlyItem, memory.Fought.Contains(enemy.Id), () => CanStrike(enemy, territory));
        memory.Striking = 0;
        memory.RestSince = default;
        overtimeTold = false;
        engagedAt = QuestSteps.Progress(script!.Quest);
        engagedKind = enemy.BaseId;
        Status = L($"Fighting {enemy.Name}");
        Note($"fight {QuestSteps.EnemyLine(script!, snap, enemy, memory)}{(onlyItem ? "; the quest wants only its item used on this kind: no attack unless it attacks" : "")}");
        Log(onlyItem ? L($"Going for {enemy.Name} with the quest's item.") : L($"Fighting {enemy.Name}."), false);
    }

    // The party can finish this objective while the fighter closes the last few yalms between quest updates.
    private bool CanStrike(StepEnemy planned, uint territory)
    {
        if (script == null || QuestSteps.Snapshot(script) is not { } snap) return false;
        var enemy = EnemyRules.PlannedTarget(script, snap, memory, planned, territory);
        return enemy is { Weakened: false } && (enemy.Attacking || !EnemyRules.ItemOnly(script, snap, enemy));
    }

    /// <summary>
    /// The fight, looked at four times a second: how the enemy being fought fared, which one is next (the filter and
    /// its order: <see cref="EnemyRules.Next"/>), and whether the quest's item goes on it now. With none left the next
    /// step is decided. The quest's script is asked nothing here: its progress is its sequence and variables.
    /// </summary>
    private void TickFight(StepSnapshot snap, DateTime now)
    {
        // Fighting is the quest's own work: it isn't "nothing has changed".
        memory.Touch(now);
        if (fighter.TakeNote() is { } said) Note(said);
        var progress = QuestSteps.Progress(script!.Quest);
        if (progress != fightProgress)
        {
            Note($"the quest moved on during the fight: {fightProgress} -> {progress}");
            fightProgress = progress;
            memory.Kills = 0;
        }
        if (fighter.Active)
        {
            Status = fighter.Status;
            NoteStrikes(snap);
            TellOvertime();
        }
        // The enemy that was being fought is done.
        else FighterDone(now);

        NoteEnemies(snap);
        var next = EnemyRules.Next(script, snap, memory, fighter.Active ? fighter.Target : 0);
        var attacks = next != null && EnemyRules.Judge(script, snap, next, memory).Verdict == EnemyVerdict.Attacker;
        // Its own enemies in view across the water: the ferry comes first (StepRules.Decide).
        if (!attacks && !fighter.Active && script.Ferry?.Needed(script, snap) == true) next = null;
        // A pause was asked for: the enemy being fought is finished, then whatever still attacks; no other is started on.
        if (HoldAfterFight && !fighter.Active && !attacks)
        {
            EndFight("a pause was asked for, and nothing attacks any more");
            return;
        }
        if (next == null)
        {
            if (fighter.Active)
            {
                var was = snap.Hostiles.FirstOrDefault(e => e.Id == fighter.Target);
                Note($"{fighter.Name} isn't the run's to fight any more ({(was != null ? EnemyRules.Judge(script, snap, was, memory).Why : "not in view")})");
                fighter.Stop();
                memory.Striking = 0;
            }
            EndFight(EnemyRules.AttackedBeyondReach(snap, memory)
                ? "what still attacks can't be reached or hurt for now; waiting for its next try"
                : "none of the quest's enemies is left in view, and nothing attacks");
            return;
        }
        if (!fighter.Active || next.Id != fighter.Target)
        {
            if (fighter.Active)
            {
                Note($"{fighter.Name} is left for now: {next.Name} comes first");
                // What attacks is taken on at once (below); for one that doesn't, the fight under way ends first.
                if (!attacks)
                {
                    fighter.Stop();
                    memory.Striking = 0;
                }
            }
            // A way off: the trip gets there (mounted when it's far), then the fight.
            if (Vector3.Distance(next.Position, snap.Player) > FightOnWithin)
            {
                fighter.Stop();
                EndFight($"the next one, {next.Name}, is {Vector3.Distance(next.Position, snap.Player):0} yalms off");
                return;
            }
            if (!attacks)
            {
                // Fights given up, or defeats that didn't count, up to where the player is asked: that's the rules'
                // to say (they ask once nothing attacks), so no further enemy is picked here.
                if (memory.GiveUps >= StepRules.MaxGiveUps || memory.Kills >= StepRules.MaxIdleKills)
                {
                    EndFight($"{memory.GiveUps} fights given up and {memory.Kills} defeats since the quest last moved on: no further enemy is picked");
                    return;
                }
                // One that isn't attacking is the run's choice: once the health is back, and a breath after the last
                // one (not the same every time). Whatever attacks meanwhile is fought at once.
                if (StepRules.Rest(snap, memory, now) is { } rest)
                {
                    Status = Capital(rest.What);
                    return;
                }
                if (engageNext != next.Id)
                {
                    engageNext = next.Id;
                    engageAt = now.AddSeconds(0.5 + Rng.NextDouble());
                }
                if (now < engageAt) return;
            }
            engageNext = 0;
            Engage(next, snap);
            if (!fighter.Active) return;
        }

        // The quest's item: on one that was subdued, before the fight when it's thrown from afar, or when nothing hurts it.
        if (!fighter.UsingItem && EnemyRules.ItemNow(script, snap, next, memory, fighter.Stalled) is { } item)
        {
            var use = memory.ItemUses.GetValueOrDefault(next.Id) + 1;
            memory.ItemUses[next.Id] = use;
            Note($"the quest's item {item.Id} ({item.Name}, reach {item.Range}) on {next.Name} ({next.BaseId}): "
                 + $"{(next.Weakened ? "it's subdued" : fighter.Stalled ? "nothing has hurt it for a while" : "before the fight")}, use {use} of {EnemyRules.ItemTries}");
            Log(L($"Using the {item.Name} on {next.Name}."), false);
            fighter.UseItem(item);
        }
    }

    /// <summary>How the fight with the last enemy ended, noted and counted; once (the fighter is cleared after).</summary>
    private void FighterDone(DateTime now)
    {
        switch (fighter.Outcome)
        {
            case QuestFighter.End.None:
                return;
            case QuestFighter.End.Defeated:
                memory.Kills++;
                defeated.Add((engagedKind, engagedAt, now));
                Note($"defeated {fighter.Name} ({fighter.Defeated} this quest, {memory.Kills} since the quest last moved on)");
                break;
            case QuestFighter.End.Gone:
                Note($"{fighter.Name} is gone from view");
                break;
            case QuestFighter.End.GaveUp:
                GiveUp(fighter.Target, fighter.Name, fighter.Why);
                break;
            case QuestFighter.End.CantHit:
                CantHit(fighter.Target, fighter.Name, fighter.Why, now);
                break;
            case QuestFighter.End.NotOurs:
                Leave(fighter.Target, fighter.Name, fighter.Why);
                break;
        }
        fighter.Stop();
        memory.Striking = 0;
        overtimeTold = false;
    }

    /// <summary>
    /// The enemy being fought becomes one the run fought once it turns on the character or the chocobo, or loses
    /// health to the run's attack: not on being walked up to (another player can get to it first). An attack that
    /// has just gone out is told to the filter too: the game takes a moment to show whom the mob turned on.
    /// </summary>
    private void NoteStrikes(StepSnapshot snap)
    {
        memory.Striking = fighter.Striking ? fighter.Target : 0;
        if (memory.Fought.Contains(fighter.Target)) return;
        var mob = snap.Hostiles.FirstOrDefault(e => e.Id == fighter.Target);
        if (mob == null || !(mob.AttacksMe || fighter.HurtIt)) return;
        memory.Fought.Add(mob.Id);
        Note($"{mob.Name} ({mob.BaseId}) is the run's fight now: {(mob.AttacksMe ? "it turned on you or your chocobo" : "it lost health to the run's attack")}");
    }

    /// <summary>A fight over its three minutes that goes on (the enemy attacks, and can be hit): the player is told, once.</summary>
    private void TellOvertime()
    {
        if (overtimeTold || !fighter.Overtime) return;
        overtimeTold = true;
        var text = L($"The fight with {fighter.Name} has gone on for over {QuestFighter.FightFor.TotalMinutes:0} minutes. It still attacks, so the run fights on.");
        Note("[!] " + text);
        Log(text, true);
        notice = text;
    }

    /// <summary>The game is given this long to count a defeat before it's taken as one that didn't count.</summary>
    private static readonly TimeSpan CountsWithin = TimeSpan.FromSeconds(4.5);

    /// <summary>
    /// Whether each defeat counted, once the game has had a moment to count it: the quest's state moved since that
    /// fight began, or it didn't. Defeats of a kind that don't count, twice in a row, tell the filter that kind's line
    /// is done (<see cref="StepMemory.IdleDefeats"/>). The state is the quest's sequence and variables: no script is asked.
    /// </summary>
    private void SettleDefeats(DateTime now)
    {
        if (defeated.Count == 0) return;
        var progress = QuestSteps.Progress(script!.Quest);
        for (var i = defeated.Count - 1; i >= 0; i--)
        {
            var d = defeated[i];
            var counted = progress != d.Before;
            if (!counted && now - d.At < CountsWithin) continue;
            defeated.RemoveAt(i);
            if (counted)
            {
                memory.DefeatsCount = true;
                if (memory.IdleDefeats.Remove(d.Kind)) Note($"a defeat of kind {d.Kind} counted again");
                continue;
            }
            var idle = memory.IdleDefeats.GetValueOrDefault(d.Kind) + 1;
            memory.IdleDefeats[d.Kind] = idle;
            Note($"a defeat of kind {d.Kind} didn't move the quest on (still {d.Before}); {idle} in a row"
                 + (idle >= EnemyRules.IdleDefeats && memory.DefeatsCount ? ": that kind is left alone while the quest wants its other kinds" : ""));
        }
    }

    private void EndFight(string why)
    {
        Note($"fight over: {why}; {fighter.Defeated} defeated this quest, given up on {memory.GivenUp.Count}");
        phase = Phase.Decide;
        lastPlan = "";
        nextSnap = default;
        engageNext = 0;
        Wait(1);
    }

    /// <summary>
    /// An enemy that wasn't attacking and is left alone from now on, with why; the rules ask the player after
    /// <see cref="StepRules.MaxGiveUps"/>. Should it attack later, it's fought all the same.
    /// </summary>
    private void GiveUp(ulong id, string name, string why)
    {
        memory.GivenUp.Add(id);
        memory.GiveUps++;
        Note($"[!] gave up on {name}: {why} (given up on {memory.GiveUps} of {StepRules.MaxGiveUps} before the player is asked)");
        Log(L($"Left {name} alone: {why}."), true);
    }

    /// <summary>
    /// An enemy that isn't the run's after all (the game doesn't let the character attack it; the quest mount's action
    /// does nothing to it): left alone without counting as a fight given up.
    /// </summary>
    private void Leave(ulong id, string name, string why)
    {
        memory.GivenUp.Add(id);
        Note($"left {name} alone: {why} (not counted among the fights given up)");
        Log(L($"Left {name} alone: {why}."), false);
    }

    /// <summary>
    /// An enemy that attacks but couldn't be reached or hurt: left for a while, during which the rules start no trip and
    /// no other fight (<see cref="StepRules.Decide"/>: a bounded wait), then tried again; after
    /// <see cref="CantHitTries"/> tries it's left for good. Not a fight given up: nothing here asks the player (a run that asks stops, and it's attacked).
    /// </summary>
    private void CantHit(ulong id, string name, string why, DateTime now)
    {
        var round = cantHitRounds.GetValueOrDefault(id) + 1;
        cantHitRounds[id] = round;
        memory.CantHit.Add(id);
        cantHitUntil[id] = round >= CantHitTries ? DateTime.MaxValue : now + CantHitFor;
        Note($"[!] {name} attacks but couldn't be fought: {why} (try {round} of {CantHitTries}); nothing else is started while it attacks, "
             + (round >= CantHitTries ? "and it's left for good" : $"and it's tried again in {CantHitFor.TotalSeconds:0} seconds"));
        Log(L($"Couldn't fight back against {name} ({why}); trying again shortly."), true);
    }

    /// <summary>Enemies that attacked but couldn't be fought come up for another try once their time is over.</summary>
    private void TryAgain(DateTime now)
    {
        if (cantHitUntil.Count == 0) return;
        foreach (var id in cantHitUntil.Where(kv => now >= kv.Value).Select(kv => kv.Key).ToList())
        {
            cantHitUntil.Remove(id);
            memory.CantHit.Remove(id);
        }
    }

    private void ForgetCantHit()
    {
        cantHitUntil.Clear();
        cantHitRounds.Clear();
        memory.CantHit.Clear();
    }

    /// <summary>
    /// A step that's the player's came up while in combat (<see cref="AskUser"/>). Pausing there would stop the
    /// character defending itself, so the ask is held back, and until it lands nothing is done but fighting what
    /// attacks: no trip, no window (an unknown question or menu stays open), no step. Out of combat the step is decided
    /// afresh, and whatever still needs the player asks again and pauses at once. Still in combat, the pause lands once
    /// nothing has attacked for <see cref="AskQuietFor"/> that the run can fight (there's nothing left to defend
    /// against), or after <see cref="AskWaitsFor"/> at the latest.
    /// </summary>
    private void TickPending(DateTime now)
    {
        if (fighter.Active) fighter.Tick();
        if (now < nextSnap) return;
        nextSnap = now + LookEvery;
        if (!QuestSteps.InCombat)
        {
            Note("no longer in combat: deciding the step afresh (the player is asked now if it's still theirs)");
            pendingAsk = null;
            fighter.Stop();
            memory.Striking = 0;
            phase = Phase.Decide;
            lastPlan = "";
            blocked.Reset();
            nextSnap = default;
            return;
        }
        if (fighter.TakeNote() is { } said) Note(said);
        if (!fighter.Active) FighterDone(now);
        if (!QuestSteps.Loading && QuestSteps.Snapshot(script!) is { } snap)
        {
            TryAgain(now);
            if (fighter.Active)
            {
                NoteStrikes(snap);
                TellOvertime();
            }
            // On the quest mount nothing is fought on foot (getting off would lose it).
            var riding = StepRules.RidingQuestMount(script!, snap);
            var next = snap.Fighter && !riding ? EnemyRules.Next(script!, snap, memory, fighter.Active ? fighter.Target : 0) : null;
            if (next != null && EnemyRules.Judge(script!, snap, next, memory).Verdict == EnemyVerdict.Attacker)
            {
                pendingQuietSince = now;
                if (!fighter.Active || fighter.Target != next.Id) Engage(next, snap);
                if (fighter.Active) Status = fighter.Status;
            }
            else if (fighter.Active)
            {
                Note($"{fighter.Name} no longer attacks");
                fighter.Stop();
                memory.Striking = 0;
            }
        }
        var quiet = now - pendingQuietSince > AskQuietFor;
        if (!quiet && now - pendingSince <= AskWaitsFor) return;
        var why = pendingAsk!;
        pendingAsk = null;
        Note(quiet
            ? "still in combat, but nothing attacks that the run can fight: the player is asked now"
            : $"still fighting after {AskWaitsFor.TotalMinutes:0} minutes: the player is asked now");
        AskUser(L($"{why} (You're still in combat.)"), now: true);
    }

    /// <summary>The mobs around and what the filter makes of each, to the debug log when it changed (so a bug report shows what was fought and why).</summary>
    private void NoteEnemies(StepSnapshot snap)
    {
        if (snap.Hostiles.Count == 0 && enemiesKey.Length == 0) return;
        if (script!.Enemies.Count == 0 && !snap.Hostiles.Any(e => e.AttacksMe)) return;
        var text = QuestSteps.EnemiesSeen(script, snap, 60f, 8, out var key, memory);
        enemiesSeen = text;
        if (key == enemiesKey) return;
        enemiesKey = key;
        Note($"enemies{(snap.InCombat ? " (in combat: the quest's marks are the last calm look's)" : "")}: {text}");
    }

    /// <summary>What the fight is doing, for a bug report.</summary>
    public IEnumerable<string> DescribeFight()
    {
        if (script == null) yield break;
        if (script.Enemies.Count == 0 && fighter.Target == 0) yield break;
        yield return $"quest enemies [{QuestSteps.EnemyData(script)}]; phase {phase}, given up on [{string.Join(",", memory.GivenUp)}] ({memory.GiveUps} since the player last took over), "
                     + $"defeats since the quest last moved on {memory.Kills}, defeats seen to count {memory.DefeatsCount}, kinds whose defeats didn't count [{string.Join(",", memory.IdleDefeats.Select(kv => $"{kv.Key}x{kv.Value}"))}], "
                     + $"item uses [{string.Join(",", memory.ItemUses.Select(kv => $"{kv.Key}x{kv.Value}"))}], hold after this fight {HoldAfterFight}, "
                     + $"attacking but not to be hit [{string.Join(",", cantHitRounds.Select(kv => $"{kv.Key}x{kv.Value}{(memory.CantHit.Contains(kv.Key) ? " (left for now)" : "")}"))}], "
                     + $"fought [{string.Join(",", memory.Fought)}]"
                     + (pendingAsk != null ? $"; the player is to be asked once the fight is over (for {(DateTime.UtcNow - pendingSince).TotalSeconds:0} s): {pendingAsk}" : "");
        foreach (var l in fighter.Describe()) yield return "fighter: " + l;
        if (enemiesSeen.Length > 0) yield return "mobs at the last look: " + enemiesSeen;
    }

    /// <summary>
    /// While the run crafts or gathers: back to work once enough are in the bags, or when the facility access is gone
    /// or about to run out (the run then stops after the item under way). Only item counts and statuses are read: the
    /// quest's script isn't asked anything while crafting or gathering.
    /// </summary>
    private void TickNeeds(DateTime now)
    {
        memory.Touch(now);
        var remaining = Math.Max(0, needTarget - (needHq ? QuestSteps.ItemCountHq(needItem) : QuestSteps.ItemCount(needItem)));
        if (remaining <= 0)
        {
            Note(State == StepperState.NeedsCraft ? "enough crafted" : "enough gathered");
            Supplied();
            return;
        }
        if (State == StepperState.NeedsCraft)
        {
            if (Craft != null && Craft.Remaining != remaining) Craft = Craft with { Remaining = remaining };
            if (script!.CraftStatus != 0 && !QuestSteps.StatusLasts(script.CraftStatus, StepRules.StatusRenewBelow))
            {
                Note($"the crafting status {script.CraftStatus} is gone or runs out within {StepRules.StatusRenewBelow.TotalSeconds:0} seconds; renewing it");
                BackToWork();
            }
            return;
        }
        if (Gather != null && Gather.Remaining != remaining) Gather = Gather with { Remaining = remaining };
    }

    // ------------------------------------------------------------------ windows

    /// <summary>The windows a step brings up, each answered by the rules above. True when it took the tick.</summary>
    private bool HandleWindows(DateTime now, bool inCutscene)
    {
        if (inCutscene)
        {
            if (CutscenePrompt.Describe() is var scene && scene != cutsceneNoted)
            {
                cutsceneNoted = scene;
                Note($"cutscene: {(options.PauseForCutscenes ? "pausing" : "skipping")}, cutscene skipper hooked {Scene.CutsceneSkipperHooked?.ToString() ?? "unknown"}, {scene}");
            }
            if (options.PauseForCutscenes)
            {
                if (!cutscenePaused)
                {
                    cutscenePaused = true;
                    travel.Cancel();
                    AskUser(L("Paused for the cutscene; resume carries on."), now: true);
                }
                return true;
            }
            // Before the talk: the cutscene's talk is on screen behind the menu, and clicking it would never get here.
            if (CutscenePrompt.Answer(ref skipMenu) is var step && step != SkipMenuStep.None)
            {
                if (step == SkipMenuStep.Click) Note("cutscene: clicked Yes in its skip menu");
                Wait(step == SkipMenuStep.Click ? 1 : 0.3);
                return true;
            }
            // A choice inside the cutscene: the player's (its entries aren't read).
            if (Interact.IsOpen("CutSceneSelectString"))
            {
                AskUser(L("The quest's cutscene asks you to choose; choose yourself, then resume."));
                return true;
            }
            // An event scene the game counts as a cutscene (the quest mount's action plays one) can't be skipped: its
            // talk is clicked through, as outside one. (A real cutscene is skipped before its talk matters.)
            if (Interact.SkipTalk())
            {
                if (!cutsceneTalkNoted)
                {
                    cutsceneTalkNoted = true;
                    Note("cutscene: clicking its talk through");
                }
                Wait(0.2);
                return true;
            }
            Wait(0.3);
            return true;
        }
        cutsceneNoted = "";
        cutsceneTalkNoted = false;
        skipMenu = default;

        if (phase == Phase.Travel)
        {
            // On the way the windows are the trip's (an aetheryte's menu, the aethernet, a portal's question), except a
            // quest event that starts on the way (an event range walked into): stop and let its talk play out, then
            // plan again.
            if (travel.AtPortal || !(Services.Condition[ConditionFlag.OccupiedInQuestEvent] || Interact.IsOpen("Talk"))) return false;
            Note("a quest event started on the way; stopping to let it play out");
            travel.Cancel();
            Navigator.Stop();
            phase = Phase.Decide;
            lastPlan = "";
        }

        if (Interact.SkipTalk()) { Wait(0.2); return true; }

        if (QuestSteps.Question() is { } question)
        {
            // The quest's own question from whoever the step talks to (a transport ride, "Ride the elbst to Moonshade Isle?").
            // Under a gate (StepOptions.Plays) the quest's own questions are the player's: a trial's "Undertake …?" never gets a Yes.
            var own = StepGate.AnswersOwnQuestions(options.Plays) && phase == Phase.Settle
                && QuestSteps.Sequence(script!.Quest) is { } sequence && StepRules.OwnQuestion(script, sequence, plan, question);
            var losses = StepRules.RewardLosses(question, QuestSteps.RewardWarning);
            var sealsAllowed = options.SealsLost && QuestSteps.Sequence(script!.Quest) == 255;
            if (own || StepRules.KnownQuestion(question, QuestSteps.KnownQuestions)
                || StepRules.RewardLossAccepted(losses, options.TomestonesLost, sealsAllowed))
            {
                if (QuestSteps.Yes())
                {
                    answered = true;
                    // The entrance moves the player within the same territory, sometimes after the dialogue has closed.
                    if (own && script!.Workshop is { } workshop && plan?.Target?.BaseId == workshop.Keeper.Object)
                        settleUntil = now + SettleTalk;
                    Note(own ? "answered Yes to the current quest NPC's question" : "answered Yes to a recognised question");
                }
                Wait(0.8);
                return true;
            }
            Note(losses == StepRules.RewardLoss.None ? $"held Yes/No question: {QuestWindowLog.HeldQuestion(question, script!.MenuPrompts)}" : $"held reward warning: {losses}");
            var reason = losses switch
            {
                StepRules.RewardLoss.None => L($"Paused because {Questions.NotOursReason}. Resume afterwards."),
                _ when (losses & StepRules.RewardLoss.Unrecognised) != 0
                    => L("Paused at the reward warning because it lists an unrecognised reward. Answer it, then resume."),
                _ when (losses & StepRules.RewardLoss.Seals) != 0 && (!sealsAllowed || (losses & StepRules.RewardLoss.Reputation) == 0)
                    => L("Paused at the reward warning because Company Seals would be lost. Answer it, then resume."),
                _ => L("Paused at the reward warning because Allagan Tomestones would be lost. Answer it, then resume."),
            };
            AskUser(reason);
            return true;
        }

        if (Interact.Ready("JournalAccept") != null)
        {
            // Another quest's offer (talking to a giver can bring one up): not the run's to take.
            Note("a quest offer opened; declining it");
            if (!QuestSteps.Decline()) { AskUser(L("A quest offer came up that can't be declined now; decline it yourself, then resume.")); return true; }
            Wait(1);
            return true;
        }

        if (Interact.Ready("JournalResult") != null)
        {
            if (resultSince == default)
            {
                resultSince = now;
                rewardPicks = 0;
                nextRewardPick = default;
                rewardTaken = null;
                rewardSubmitted = false;
                rewardListed = false;
            }
            Status = L($"Completing {script!.Name}");
            var owner = QuestSteps.ResultFor(script, out var shown);
            if (owner == QuestSteps.ResultOwner.Other)
            {
                resultSince = default;
                AskUser(L($"The reward window is for another quest (“{shown}”); complete it yourself, then resume."));
                return true;
            }
            if (owner == QuestSteps.ResultOwner.Unknown && QuestSteps.Sequence(script.Quest) == 255)
            {
                // The title isn't among the window's texts, but the quest is at its report and the window came up after
                // talking to whoever it's reported to: it's this quest's.
                if (!resultNoted)
                {
                    resultNoted = true;
                    Note($"reward window: \"{script.Name}\" isn't among its texts; the quest is at its report (sequence 255), so the window is taken as its own");
                }
                owner = QuestSteps.ResultOwner.This;
            }
            else if (owner == QuestSteps.ResultOwner.Unknown && !resultNoted)
            {
                resultNoted = true;
                Note($"reward window: \"{script.Name}\" isn't among its texts and the quest isn't at its report; waiting for the quest to be recognised before choosing a reward");
            }
            if (now - resultSince > TimeSpan.FromSeconds(20))
            {
                resultSince = default;
                AskUser(L("The quest's reward window didn't complete; complete it yourself, then resume."));
                return true;
            }
            var offered = QuestSteps.RewardOptions();
            var recognised = owner == QuestSteps.ResultOwner.This;
            var preferredStat = options.PreferredMateriaStat;
            var pick = recognised ? RewardChoice.Pick(offered, preferredStat) : null;
            var expectsChoice = script.OptionalRewards.Count > 0 || offered.Count > 0 || rewardTaken != null;
            var action = RewardChoice.Next(expectsChoice, pick, recognised ? rewardTaken : null, QuestSteps.CanComplete(), rewardSubmitted);
            if (action == RewardAction.Complete && QuestSteps.PressComplete())
            {
                rewardSubmitted = true;
                Note($"pressed Complete in the reward window{(rewardTaken != null ? $", reward {rewardTaken}" : "")}");
                Log(rewardTaken != null ? L($"Handing in {script.Name} with {Took(rewardTaken)} selected.") : L($"Handing in {script.Name}."), false);
                Wait(1.5);
                return true;
            }
            if (action == RewardAction.Select && pick != null)
            {
                if (!rewardListed)
                {
                    rewardListed = true;
                    Note($"reward window offers [{string.Join("; ", offered)}] (the quest's own list [{string.Join(",", script.OptionalRewards)}]); picking {pick.Slot + 1}: {RewardChoice.Why(pick, offered, preferredStat)}");
                }
                if (now < nextRewardPick) { Wait(0.3); return true; }
                if (rewardPicks >= RewardPickTries)
                {
                    resultSince = default;
                    AskUser(L($"Couldn't pick the quest's reward ({Took(pick)}) after {RewardPickTries} tries; pick one yourself and complete the quest, then resume."));
                    return true;
                }
                // A click on a reward is the window's own event: never while the game has scene tasks pending.
                if (QuestSteps.PickReward(pick))
                {
                    rewardPicks++;
                    rewardTaken = pick;
                    rewardSubmitted = false;
                    nextRewardPick = now + RewardPickEvery;
                    Note($"reward: picked {pick} (try {rewardPicks} of {RewardPickTries})");
                }
            }
            Wait(0.3);
            return true;
        }
        resultSince = default;

        if (QuestSteps.TradeOpen)
        {
            if (tradeSince == default)
            {
                tradeSince = now;
                tradeSlot = 0;
                tradeOpenSlot = -1;
                tradeOpened = 0;
            }
            Status = L("Handing over");
            answered = true;
            // However the window behaves, it gets this long.
            if (now - tradeSince > TradePatience)
            {
                CloseTrade("[!] hand-over window didn't take the items in time; closing it");
                return true;
            }
            // Nothing is pressed in the window's first moments; a picker that didn't come up (or a selection left behind
            // by one closed without a pick) is asked for again.
            var settled = now - tradeSince >= TradeSettle;
            var reopen = tradeOpened == 0 || now - tradeOpenedAt >= TradeReopen;
            var step = QuestSteps.Trade(ref tradeSlot, settled, reopen, hqProduct, out var detail,
                (id, hq) => Reservations.For(core.Config).Held(id, hq));
            switch (step)
            {
                case QuestSteps.TradeStep.HandedOver:
                    Note("handed over");
                    Log(L("Handed over the quest's items."), false);
                    tradeSince = default;
                    Wait(1);
                    return true;
                case QuestSteps.TradeStep.Opened:
                    tradeOpenedAt = now;
                    if (tradeSlot == tradeOpenSlot) tradeOpened++;
                    else
                    {
                        tradeOpenSlot = tradeSlot;
                        tradeOpened = 1;
                    }
                    if (tradeOpened > TradeOpens)
                    {
                        CloseTrade($"[!] hand-over: slot {tradeSlot + 1}'s item picker didn't open after {TradeOpens} tries; closing the window");
                        return true;
                    }
                    Note("hand-over: " + detail);
                    Wait(0.5);
                    return true;
                case QuestSteps.TradeStep.Picked:
                    Note("hand-over: " + detail);
                    Wait(0.5);
                    return true;
                case QuestSteps.TradeStep.Missing:
                    CloseTrade("[!] hand-over: " + detail);
                    return true;
                default:
                    Wait(0.3);
                    return true;
            }
        }
        tradeSince = default;

        if (QuestSteps.Menu() is { } menu)
        {
            // Scene tasks pending: wait (the busy watch bounds it).
            if (Scene.Busy) { Wait(0.2); return true; }
            var pick = StepRules.ChooseEntry(menu.Prompt, menu.Entries, script!, memory, QuestSteps.SkipQuestions);
            if (pick < 0)
            {
                AskUser(L("Choose from the open menu yourself, then resume."));
                return true;
            }
            StepRules.Answered(menu.Prompt, menu.Entries, pick, memory);
            answered = true;
            Note($"{QuestWindowLog.Menu(menu.Prompt, menu.Entries, [script!])} -> entry {pick + 1} of {menu.Entries.Count}");
            menu.Select(pick);
            Wait(0.8);
            return true;
        }
        return false;
    }

    /// <summary>Gives up on the hand-over: its Cancel button; whoever opened it counts as tried. The player's when it won't close.</summary>
    private void CloseTrade(string why)
    {
        Note(why);
        tradeSince = default;
        if (lastTalkedKey != 0) memory.Tried.Add(lastTalkedKey);
        if (Interact.IsOpen("ContextIconMenu")) Interact.Close("ContextIconMenu");
        if (!QuestSteps.CancelTrade())
        {
            AskUser(L("The hand-over window didn't take the quest's items and can't be closed now; close it yourself, then resume."));
            return;
        }
        Wait(1);
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>An event (an object's or an NPC's scene) or its cast is playing.</summary>
    private static bool InEvent
        => Services.Condition[ConditionFlag.OccupiedInEvent] || Services.Condition[ConditionFlag.OccupiedInQuestEvent]
           || Services.Condition[ConditionFlag.Casting] || Services.Condition[ConditionFlag.Casting87];

    // Keep the trigger's X/Z and pin even the fallback height for this approach.
    private Vector3 SiteGoal(StepPlan site)
    {
        var row = site.Spot!.Value;
        if (siteFloor is { } pinned) return row with { Y = pinned };
        if (site.Territory != Services.ClientState.TerritoryType) return row;
        var y = SahaginSearch.TripFloor(row, ref siteFloor, core.Maps);
        return row with { Y = y };
    }

    /// <summary>The target is close enough to act on.</summary>
    /// <param name="onQuestMount">Riding the quest mount: a spot is reached by the distance on the ground alone.</param>
    private bool InReach(StepPlan p, Vector3 me, bool onQuestMount = false)
    {
        // An enemy moves: where it is now.
        var at = p.Target?.Position ?? (p.Enemy != null ? QuestSteps.FindEnemy(p.Enemy.Id)?.Position : null) ?? p.Spot;
        if (at is not { } a) return true;
        if (p.Kind == StepKind.MountAction) return StepPlan.InHorizontalRange(me, a, p.Within);
        var flat = Vector2.Distance(new Vector2(me.X, me.Z), new Vector2(a.X, a.Z));
        return p.Kind switch
        {
            StepKind.Talk => flat <= p.Within && Math.Abs(me.Y - a.Y) <= 3f,
            StepKind.Go when script?.Workshop?.IsGolemRange(p) == true => KoboldWorkshop.AtGolemRange(p, me),
            StepKind.Go when p.ExactSite => p.AtSite(me, SiteGoal(p).Y),
            // A spot whose height is known: at the foot of its cliff isn't there.
            StepKind.Go => flat <= p.Within && (!p.Height || onQuestMount || Math.Abs(me.Y - Travel.FloorNear(a).Y) <= Math.Max(Travel.SpotRise, p.Within)),
            StepKind.Say when p.Target == null => flat <= p.Within,
            // An emote at a place: inside its trigger across (the area's Level height is often not its floor's).
            StepKind.Emote when p.Target == null => flat <= p.Within,
            StepKind.UseItem when p.Use == ItemUse.Self => flat <= p.Within,
            _ => Vector3.Distance(me, a) <= p.Within,
        };
    }

    /// <summary>
    /// Flying on one's own mount beside the target (not right above it), for a step done on foot: getting off for it
    /// would drop the character straight down beside the target (off a platform, into the water below). The trip comes
    /// down first then (it knows whether the floor right below is the target's), so it isn't in reach yet. Nor while
    /// Provenance's own navigation is still bringing the character down, or working out the way on from where it came
    /// down (<see cref="Travel.OwnTripLanding"/>): cut short, the mount drifts down wherever it is (onto a roof beside the
    /// target), and the game refuses the talk from there.
    /// </summary>
    private bool WouldDropBeside(StepPlan p, StepSnapshot snap)
    {
        if (p.Kind is not (StepKind.Talk or StepKind.Emote or StepKind.UseItem or StepKind.Fight)) return false;
        if (script!.Mount is { } qm && snap.Mount == qm.Mount) return false;
        if (Travel.OwnTripLanding) return true;
        if (!snap.Flying) return false;
        return (p.Target?.Position ?? p.Spot) is { } at && !Landing.RightAboveIt(snap.Player, at);
    }

    /// <summary>
    /// The quest's object as loaded now: by its id; when it was loaded again (a new id), the same placement in the
    /// zone's layout, or (one without a placement) the same NPC or object close to where it was. Never another one of
    /// the same kind elsewhere.
    /// </summary>
    /// <summary>What the plan acts on, as loaded now: the quest's object, or the enemy.</summary>
    private static IGameObject? LiveTarget(StepPlan p)
        => p.Target != null ? Live(p.Target) : p.Enemy != null ? QuestSteps.FindEnemy(p.Enemy.Id) : null;

    private static IGameObject? Live(StepObject t)
    {
        if (QuestSteps.Find(t.Id) is { } o && o.BaseId == t.BaseId && (t.Instance == 0 || QuestSteps.Instance(o) == t.Instance)) return o;
        return Services.Objects
            .Where(x => x.BaseId == t.BaseId && x.IsTargetable
                        && (t.Instance != 0 ? QuestSteps.Instance(x) == t.Instance : Vector3.Distance(x.Position, t.Position) <= 10f))
            .OrderBy(x => Vector3.DistanceSquared(x.Position, t.Position))
            .FirstOrDefault();
    }

    private static string Describe(StepPlan p)
    {
        var spot = p.Target?.Name ?? L("the spot");
        return p.Kind switch
        {
            StepKind.Talk => L($"talk to {p.Target?.Name}"),
            StepKind.Say => L($"say “{p.Text}” near {spot}"),
            StepKind.Emote => p.Target == null ? L($"{p.Text} at the marked place") : L($"{p.Text} at {p.Target.Name}"),
            StepKind.UseItem => p.Target != null ? L($"use the {QuestSteps.ItemName(p.Id)} on {p.Target.Name}") : L($"use the {QuestSteps.ItemName(p.Id)}"),
            StepKind.MountAction => L($"the mount's action on {p.Target?.Name ?? p.Enemy?.Name}"),
            StepKind.Fight => L($"fight {p.Enemy?.Name}"),
            StepKind.Go => p.What,
            _ => p.What,
        };
    }

    /// <summary>A reward as the run's log names it ("1,500 gil", "Craftsman's Competence Materia IV").</summary>
    private static string Took(RewardOption r)
        => r.IsGil ? L($"{r.Amount:N0} gil") : r.Amount > 1 ? $"{r.Amount} {r.Name}" : r.Name;

    private static string Abbreviation(uint job)
        => Services.Data.GetExcelSheet<Lumina.Excel.Sheets.ClassJob>().GetRowOrDefault(job)?.Abbreviation.ExtractText() is { Length: > 0 } a ? a : L($"class {job}");

    private static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>
    /// A step of a kind the run doesn't play (<see cref="StepOptions.Plays"/>): handed to the player at once, before
    /// anything moves or acts, even in combat (no defence either). Every path that starts a step comes through here.
    /// </summary>
    private bool HandsOver(StepPlan step)
    {
        if (!StepGate.HandsOver(options.Plays, step)) return false;
        plan = step;
        travel.Cancel();
        Navigator.Stop();
        Note($"step {step.Kind} handed to the player");
        AskUser(Capital(step.What), now: true);
        return true;
    }

    /// <summary>
    /// The step is the player's: the stepper waits for Resume. Not in the middle of a fight, though: a run that waits
    /// doesn't defend the character. In combat on a class that fights, the ask is held back until the fight is over
    /// (<see cref="TickPending"/>, which also says how long at most), and only the defence goes on meanwhile.
    /// </summary>
    /// <param name="now">Ask at once, in combat or not (a cutscene to pause for; the ask that was held back).</param>
    private void AskUser(string why, bool now = false)
    {
        // Under a gate (StepOptions.Plays) the run never fights, not even in defence: the ask lands at once.
        if (!now && options.Plays == null && QuestSteps.InCombat && QuestFighter.CanFight)
        {
            if (pendingAsk != null) return;
            pendingAsk = why;
            pendingSince = pendingQuietSince = DateTime.UtcNow;
            travel.Cancel();
            Status = L("In combat; then waiting for you");
            Note("[!] in combat: the player is asked once the fight is over: " + why);
            return;
        }
        pendingAsk = null;
        travel.Cancel();
        fighter.Stop();
        State = StepperState.WaitingForUser;
        Problem = why;
        Status = L($"Waiting for you: {why}");
        phase = Phase.Decide;
        blocked.Reset();
        Note("[!] waiting for the player: " + why);
        Log(why, true);
    }

    private void Finish(StepperState state, string? problem)
    {
        travel.Cancel();
        fighter.Stop();
        State = state;
        Problem = problem;
        Status = state switch { StepperState.Done => L("Done"), StepperState.AtReport => L("Only the report is left"), _ => problem ?? L("Failed") };
        Note($"{state}{(problem != null ? ": " + problem : "")}");
        if (problem != null) Log(problem, true);
    }

    private void Wait(double seconds) => waitUntil = DateTime.UtcNow.AddSeconds(seconds);

    private void Log(string text, bool problem)
    {
        try { log(text, problem); }
        catch (Exception e) { Services.Log.Warning(e, "Quest stepper log"); }
    }

    private void Note(string text) => DebugLog.Write("steps", $"{(script != null ? script.Quest - 65536 : 0)}: {text}");
}
