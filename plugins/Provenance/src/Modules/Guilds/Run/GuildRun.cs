using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core;
using Provenance.Core.Game;
using Provenance.Core.Data.Quests;
using Provenance.Core.Game.Quests;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Quests;
using Provenance.Core.Logic.Run;
using Provenance.Core.Workers.Quests;
using Provenance.Modules.Guilds.Game;
using Provenance.Modules.Guilds.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Guilds.Run;

/// <summary>
/// Unlocks the crafting and gathering classes the player ticked, on their click only: one trip, a city at a time
/// (<see cref="GuildUnlockPlan.Order"/>). Per class: travel to the intro quest's giver and take it on (the class quests'
/// own questions, "join?" and the guildmaster's "are you ready?", are answered Yes, nothing else), accept "Way of the …" (<see cref="QuestAccept"/>: buttons clicked, only the
/// offer with the quest's own title, nothing while the game has scene tasks), then the core's step engine
/// (<see cref="QuestStepper"/>) plays it to the guildmaster and completes it: the class is unlocked with the quest's completion
/// (its reward is the tool; nothing asks for it to be put on), and gear isn't touched. A class that can't be done is skipped with its reason and the trip goes on; every
/// phase is bounded, and anything the run doesn't know stops it to ask. Framework thread.
/// </summary>
internal sealed unsafe class GuildRun : IActivity
{
    private enum Phase { Travel, Accept, Play, Left }

    /// <summary>One class at most, from setting out to the unlock.</summary>
    private static readonly TimeSpan ClassLimit = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan TravelLimit = TimeSpan.FromMinutes(6);
    private const int MaxGiverTrips = 2;
    /// <summary>How far the character may move while accepting before the run takes it as the player's (yalms, flat).</summary>
    private const float MovedAway = 3f;

    private static readonly string[] InTheWayOfAccept =
        { "Request", "TelepotTown", "Shop", "ShopExchangeItem", "ShopExchangeCurrency", "InclusionShop", "RecipeNote", "Trade" };

    private readonly CoreContext core;
    private readonly QuestStepper stepper;
    private readonly QuestTravel travel = new();
    private readonly Queue<uint> todo = new();
    private readonly List<uint> unlocked = new();
    private readonly List<(uint Job, string Why)> skipped = new();
    private GuildQuestPair? current;
    /// <summary>The quest worked on now: the intro, then "Way of the …".</summary>
    private uint quest;
    private QuestAccept? accept;
    private Phase phase;
    private DateTime classDeadline, travelUntil, waitUntil, settleUntil;
    /// <summary>The class under way is the player's (<see cref="Phase.Left"/>): why, and since when its question or window is waited for.</summary>
    private string leftWhy = "";
    private DateTime leftSince;
    private int giverTrips, yesAnswers;
    /// <summary>The Yes/No questions of the current class's two quests, from their text sheets.</summary>
    private IReadOnlyList<string> questions = Array.Empty<string>();
    /// <summary>The guild's own question is answered this many times at most per class, then the class is skipped.</summary>
    private const int MaxYes = 3;
    private Vector3? anchor;
    private ulong character;
    private StepperState lastState;
    /// <summary>What the trip did, for the Run page: each guild set out for, each class unlocked or skipped, and the end.</summary>
    private readonly RunLog log = new();

    public GuildRun(CoreContext core)
    {
        this.core = core;
        stepper = new QuestStepper(core, (text, problem) =>
        {
            Note((problem ? "[!] " : "") + text);
            if (problem) Services.Chat.PrintError("[Provenance] " + text);
        });
    }

    public string Name => "guilds";
    public string BusyMessage => L("Stop the class unlocking first.");
    public bool Active => current != null;
    public bool Working => Active;
    public bool Paused => false;
    public string Status { get; private set; } = "";
    public string? StatusLine => Active ? Status : null;
    public bool SkipCutscenesNow => Active && phase == Phase.Play && stepper.SkipCutscenesNow;
    /// <summary>The last trip ended on a problem.</summary>
    public bool Failed { get; private set; }
    /// <summary>When the last trip ended (its summary shows on the Character page for a while).</summary>
    public DateTime EndedAt { get; private set; }
    /// <summary>The class being unlocked now, or 0.</summary>
    public uint CurrentJob => current?.Job ?? 0;
    /// <summary>The ticked classes still to come after the one under way, in the trip's order.</summary>
    public IReadOnlyCollection<uint> Waiting => todo;
    /// <summary>Classes this trip has finished with so far, unlocked or skipped.</summary>
    public int Finished => unlocked.Count + skipped.Count;
    /// <summary>What the trip did, oldest first (<see cref="RunLog"/>).</summary>
    public IReadOnlyList<CompactLine> Lines => log.Lines;

    /// <summary>Starts a trip for the ticked classes; the reason it can't start, or null.</summary>
    public string? Start(IReadOnlyList<uint> jobs)
    {
        if (core.Activities.Blocker(this) is { } busy) return busy;
        if (OtherPlugins.StartBlocker(RunWork.None, lookFirst: true) is { } conflict) return conflict;
        if (!Services.ClientState.IsLoggedIn || !Services.PlayerState.IsLoaded || Services.Objects.LocalPlayer == null) return L("Log in first.");
        if (GameState.InDuty || QuestSteps.InCombat || Navigator.Busy || GameState.ItemUseBlocker() != ItemBusy.None) return L("Wait until you can travel freely.");
        var offer = GuildUnlockPlan.Offer(GuildState.Read());
        var go = jobs.Where(j => offer.Any(e => e.Job == j && e.Why == null)).ToList();
        if (go.Count == 0) return L("None of the ticked classes can be unlocked now.");
        todo.Clear();
        unlocked.Clear();
        skipped.Clear();
        foreach (var job in GuildUnlockPlan.Order(go, GuildUnlockPlan.CityOf(Services.ClientState.TerritoryType))) todo.Enqueue(job);
        character = Services.PlayerState.ContentId;
        Failed = false;
        var security = core.Config.Security;
        Travel.AdvancedUnstuck = security.AdvancedUnstuck;
        Travel.StuckAfter = TimeSpan.FromSeconds(Math.Clamp(security.StuckSeconds, 3, 30));
        log.Clear();
        Note($"start: {string.Join(", ", todo)}");
        NextClass(DateTime.UtcNow);
        return null;
    }

    public void Tick()
    {
        if (current is not { } guild) return;
        var now = DateTime.UtcNow;
        if (!Services.ClientState.IsLoggedIn || Services.PlayerState.IsLoaded && Services.PlayerState.ContentId != character)
        {
            Stop(L("The character changed or logged out."), true);
            return;
        }
        if (!Services.PlayerState.IsLoaded || Services.Objects.LocalPlayer == null) return;
        if (Completed(guild.WayQuest))
        {
            Note($"class {guild.Job} unlocked (level {GameState.JobLevel(guild.Job)})");
            // Seen here before the steps see it. A class left to the player was finished by them, cutscene included.
            if (phase != Phase.Left) core.HandInSkipper.Begin(guild.WayQuest);
            unlocked.Add(guild.Job);
            log.Add(L($"Unlocked: {ClassJobs.Abbreviation(guild.Job)}."));
            NextClass(now);
            return;
        }
        // A class already left to the player has its own limit.
        if (now >= classDeadline && phase != Phase.Left) { Skip(L("it took more than 10 minutes"), now); return; }
        if (GameState.InDuty) { Stop(L("You entered a duty, so the class unlocking stopped."), true); return; }
        if (Services.Objects.LocalPlayer is { IsDead: true }) { Stop(L("You were knocked out, so the class unlocking stopped."), true); return; }
        if (phase is Phase.Travel or Phase.Accept && QuestSteps.InCombat) { Stop(L("You were attacked, so the class unlocking stopped."), true); return; }
        if (phase == Phase.Accept)
        {
            // The talk's own step to another side of the giver (a refused talk) moves the character too: measured again after it.
            if (QuestSteps.Occupied || QuestSteps.InCutscene || QuestSteps.Loading || Navigator.Busy) anchor = null;
            else if (anchor == null) anchor = Services.Objects.LocalPlayer?.Position;
            else if (Moved()) { Stop(L("You moved, so the class unlocking stopped."), true); return; }
        }
        switch (phase)
        {
            case Phase.Travel: TickTravel(now); break;
            case Phase.Accept: TickAccept(now); break;
            case Phase.Play: TickPlay(now); break;
            case Phase.Left: TickLeft(now); break;
        }
    }

    /// <summary>On to the next ticked class, or the end of the trip with what was unlocked and what was skipped.</summary>
    private void NextClass(DateTime now)
    {
        stepper.Stop();
        travel.Cancel();
        Interact.StopApproach();
        accept = null;
        anchor = null;
        while (todo.Count > 0)
        {
            var job = todo.Dequeue();
            if (GuildUnlockPlan.For(job) is not { } guild || Completed(guild.WayQuest)) continue;
            current = guild;
            questions = QuestionsOf(guild);
            classDeadline = now + ClassLimit;
            giverTrips = 0;
            lastState = StepperState.Idle;
            Note($"class {job}: intro {guild.IntroQuest} {(Completed(guild.IntroQuest) ? "done" : "to do")}, way {guild.WayQuest} {(QuestSteps.Accepted(guild.WayQuest) ? "accepted" : "to do")}");
            yesAnswers = 0;
            if (QuestSteps.Accepted(guild.WayQuest) && QuestSteps.AcceptJob(guild.WayQuest) is var acceptedAs and not 0 && acceptedAs != GameState.CurrentJob)
            {
                // Played on, the step engine would change to the class it was taken on as: gear stays the player's.
                current = guild;
                Skip(L($"its quest was taken on as {ClassJobs.Abbreviation(acceptedAs)}: change to that class, then press the button again"), now);
                return;
            }
            if (QuestSteps.Accepted(guild.WayQuest)) BeginPlay();
            else ToTravel(Completed(guild.IntroQuest) ? guild.WayQuest : guild.IntroQuest, now);
            // A skip inside ToTravel has already gone on to the next class, or finished the trip.
            return;
        }
        current = null;
        Finish();
    }

    /// <summary>What this trip unlocked and what it skipped, with why.</summary>
    private string Summary()
    {
        var done = unlocked.Count == 0 ? "" : L($"Unlocked: {string.Join(", ", unlocked.Select(ClassJobs.Abbreviation))}.");
        var left = skipped.Count == 0 ? "" : L($"Not unlocked: {string.Join("; ", skipped.Select(s => $"{ClassJobs.Abbreviation(s.Job)} ({s.Why})"))}.");
        return string.Join(" ", new[] { done, left }.Where(t => t.Length > 0));
    }

    private void Finish()
    {
        Status = Summary();
        if (Status.Length == 0) Status = L("Nothing was unlocked.");
        Failed = skipped.Count > 0;
        EndedAt = DateTime.UtcNow;
        log.Add(Status, Failed);
        Note($"end: {Status}");
        if (Failed) Services.Chat.PrintError("[Provenance] " + Status);
        else Echo.Print(Status);
    }

    /// <summary>Gives up on the class under way and goes on with the next.</summary>
    private void Skip(string why, DateTime now)
    {
        CountSkipped(why);
        NextClass(now);
    }

    private void CountSkipped(string why)
    {
        if (current is not { } guild) return;
        Note($"[!] class {guild.Job} skipped: {why}");
        skipped.Add((guild.Job, why));
        log.Add(NotUnlocked(guild.Job, why), true);
    }

    private static string NotUnlocked(uint job, string why)
    {
        var which = $"{ClassJobs.Abbreviation(job)} ({why})";
        return L($"Not unlocked: {which}.");
    }

    /// <summary>A question, a conversation or a window that holds the character is still open.</summary>
    private static bool SomethingOpen => Interact.IsOpen("SelectYesno") || QuestSteps.Occupied || OtherWindow() != null;

    /// <summary>
    /// Gives the class under way to the player: skipped as any other when nothing is open, otherwise the trip waits for the player to
    /// answer first, bounded (<see cref="GuildUnlockPlan.AfterLeaving"/>). It counts as skipped once the wait is over, so an answer
    /// that unlocks it still counts.
    /// </summary>
    private void LeaveToPlayer(string why, DateTime now)
    {
        if (!SomethingOpen) { Skip(why, now); return; }
        stepper.Stop();
        travel.Cancel();
        phase = Phase.Left;
        leftWhy = why;
        leftSince = now;
        settleUntil = default;
        Status = NotUnlocked(current!.Job, why) + " " + L("Answer the open question or close the window yourself, then the trip goes on.");
        Note($"[!] class {current.Job} left to the player with something open: waiting ({why})");
        Services.Chat.PrintError("[Provenance] " + Status);
    }

    private void TickLeft(DateTime now)
    {
        switch (GuildUnlockPlan.AfterLeaving(SomethingOpen, now - leftSince))
        {
            case LeftClass.Wait:
                settleUntil = default;
                return;
            case LeftClass.GoOn:
                // The player's answer may go on to another window, or complete the quest a moment later.
                if (settleUntil == default) { settleUntil = now.AddSeconds(2); return; }
                if (now >= settleUntil) Skip(leftWhy, now);
                return;
            case LeftClass.Stop:
                Stop(L($"A question or window stayed open for {GuildUnlockPlan.AnswerLimit.TotalMinutes:0} minutes, so the class unlocking stopped."), true);
                return;
        }
    }

    private void ToTravel(uint questId, DateTime now)
    {
        if (questId != quest) giverTrips = 0;
        quest = questId;
        phase = Phase.Travel;
        travelUntil = now + TravelLimit;
        travel.Cancel();
        if (Giver(questId) is not { } giver) { Skip(L("couldn't tell where its quest starts"), now); return; }
        travel.OnFoot = travel.NoFly = travel.KeepMount = false;
        travel.GoTo(NpcName(giver.Npc), giver.Territory, giver.At, StepRules.TalkWithin, null, knownHeight: true, giver: giver.Npc);
        Status = L($"On the way to the {ClassJobs.Abbreviation(current!.Job)} guild");
        log.Add(Status);
        Note($"quest {questId}: to giver {giver.Npc} in {giver.Territory}");
    }

    private static (uint Npc, uint Territory, Vector3 At)? Giver(uint questId)
    {
        var row = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Quest>().GetRowOrDefault(questId);
        if (row?.IssuerLocation.ValueNullable is not { } at || at.Territory.RowId == 0 || at.X == 0 && at.Y == 0 && at.Z == 0) return null;
        return (row.Value.IssuerStart.RowId, at.Territory.RowId, new Vector3(at.X, at.Y, at.Z));
    }

    private void TickTravel(DateTime now)
    {
        if (QuestSteps.InCutscene || QuestSteps.Loading) return;
        if (now >= travelUntil) { Skip(L("the trip to its guild took too long"), now); return; }
        travel.Tick();
        Status = travel.Status;
        if (!travel.Done) return;
        if (travel.Current != QuestTravel.State.Arrived)
        {
            Skip(L($"couldn't reach its guild ({travel.Failure ?? L("the trip failed")})"), now);
            return;
        }
        Note($"quest {quest}: at the giver");
        phase = Phase.Accept;
        anchor = Services.Objects.LocalPlayer?.Position;
        if (accept == null) accept = new QuestAccept(QuestName(quest), now);
        else accept.Arrived(now);
    }

    private bool Moved()
    {
        if (anchor is not { } from || Services.Objects.LocalPlayer?.Position is not { } at) return false;
        return new Vector2(at.X - from.X, at.Z - from.Z).Length() > MovedAway;
    }

    private static string? OtherWindow()
    {
        foreach (var name in InTheWayOfAccept)
            if (Interact.IsOpen(name)) return name;
        return null;
    }

    private static string Clean(string text) => StepRules.Normal(new string(text.Where(c => c is < '' or > '').ToArray()).Trim());

    private void TickAccept(DateTime now)
    {
        if (now < waitUntil) return;
        var guild = current!;
        var script = QuestSteps.Script(quest);
        if (OwnQuestion(now)) return;
        var offerOpen = Interact.Ready("JournalAccept") != null;
        var ownResult = script != null && QuestSteps.ResultFor(script, out _) == QuestSteps.ResultOwner.This;
        var other = OtherWindow() ?? (Interact.IsOpen("JournalResult") && !ownResult ? "JournalResult" : null);
        var view = new AcceptView(QuestSteps.Accepted(quest), Scene.Busy, QuestSteps.Busy,
            offerOpen ? Clean(QuestSteps.OfferTitle() ?? "") : null, QuestSteps.Question() != null, QuestSteps.Menu()?.Entries,
            Interact.IsOpen("Talk"), AcceptEnabled: !offerOpen || QuestSteps.AcceptEnabled(), OtherWindow: other,
            Completed: Completed(quest), OwnResult: ownResult, CanComplete: ownResult && QuestSteps.CanComplete(),
            Rewards: ownResult ? QuestSteps.RewardOptions() : null, ExpectsChoice: script is { OptionalRewards.Count: > 0 },
            OwnPick: QuestSteps.OwnMenuPick(quest, accept!));
        var d = accept!.Next(view, now);
        Status = L($"Taking on the {ClassJobs.Abbreviation(guild.Job)} guild's quest");
        switch (d.Step)
        {
            case AcceptStep.Done:
                Note($"quest {quest}: accepted (completed {view.Completed})");
                if (quest == guild.IntroQuest)
                {
                    accept = null;
                    if (view.Completed) core.HandInSkipper.Begin(guild.IntroQuest);
                    if (Completed(guild.IntroQuest) || QuestSteps.Accepted(guild.IntroQuest)) ToTravel(guild.WayQuest, now);
                    else Skip(L("its first quest couldn't be taken on"), now);
                }
                else BeginPlay();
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
            case AcceptStep.Complete:
                if (QuestSteps.PressComplete()) { accept.Completing(now); Note($"quest {quest}: Complete pressed"); }
                waitUntil = now.AddSeconds(1);
                return;
            case AcceptStep.PickReward:
                if (d.Reward is { } reward && QuestSteps.PickReward(reward)) { accept.Picked(reward, now); Note($"quest {quest}: reward slot {reward.Slot}"); }
                waitUntil = now.AddSeconds(1);
                return;
            case AcceptStep.Decline:
                if (QuestSteps.Decline()) Note($"quest {quest}: another quest offered, declined");
                waitUntil = now.AddSeconds(1);
                return;
            case AcceptStep.Ask:
                // A window or question the run doesn't answer, or the giver's refusal (the level 10 class quest not done:
                // the talks run out): this class is the player's, the trip goes on.
                Note($"[!] quest {quest}: {d.Reason}");
                LeaveToPlayer(L("its quest couldn't be taken on (a requirement not met, or a window Provenance doesn't answer)"), now);
                return;
        }

        var start = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Quest>().GetRowOrDefault(quest);
        var npcId = start?.IssuerStart.RowId ?? 0;
        var territory = start?.IssuerLocation.ValueNullable?.Territory.RowId ?? 0;
        var npc = QuestTravel.GiverNpc(territory, npcId);
        var action = QuestTravel.ActionAtGiver(npc);
        if (npc == null || action == GiverAction.Approach)
        {
            if (++giverTrips > MaxGiverTrips) { Skip(L("couldn't get to its quest giver"), now); return; }
            ToTravel(quest, now);
            return;
        }
        if (action == GiverAction.Dismount) { QuestSteps.GetOff(); waitUntil = now.AddSeconds(1.5); return; }
        if (Interact.Refusal(npc) is { } refused) { Skip(L($"its quest giver couldn't be talked to ({refused})"), now); return; }
        if (!Interact.TryStart(npc).HasValue) { waitUntil = now.AddSeconds(0.5); return; }
        accept.Talked();
        Note($"quest {quest}: talk to {npcId}, try {accept.Talks} of {QuestAccept.MaxTalks}");
        waitUntil = now.AddSeconds(1.5);
    }

    private void BeginPlay()
    {
        phase = Phase.Play;
        quest = current!.WayQuest;
        lastState = StepperState.Idle;
        settleUntil = default;
        // Cutscenes are skipped; the run ends at the unlock, before the quest asks for the tool to be put on.
        stepper.Begin(quest, new StepOptions(PauseForCutscenes: false, LeaveOutSay: false, core.Config.Combat.ClassJob));
    }

    private void TickPlay(DateTime now)
    {
        if (now < waitUntil) return;
        // Before the step engine sees it: the guildmaster's own question isn't one the engine knows.
        if (OwnQuestion(now)) return;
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
                settleUntil = default;
                return;
            case StepperState.Done or StepperState.WaitingForUser:
                // The quest reads complete at the top of the next frame; played this far without that, it's the player's.
                if (settleUntil == default) { settleUntil = now.AddSeconds(2); return; }
                if (now < settleUntil) return;
                Note($"[!] steps ended {state} without the unlock: {stepper.Problem}");
                LeaveToPlayer(L($"“{QuestName(quest)}” went as far as Provenance can take it without being completed: finish it yourself"), now);
                return;
            default:
                Note($"[!] steps ended {state}: {stepper.Problem}");
                Skip(L("its quest couldn't go on"), now);
                return;
        }
    }

    /// <summary>
    /// Answers Yes to a question from the class's two quests (<see cref="GuildUnlockPlan.Questions"/>: the guild's "join?",
    /// the guildmaster's "are you ready?"); true while one is up, so nothing else acts on it. Any other question is left.
    /// </summary>
    private bool OwnQuestion(DateTime now)
    {
        if (QuestSteps.Question() is not { } question || !GuildUnlockPlan.OwnPrompt(questions, question)) return false;
        if (Scene.Busy) { waitUntil = now.AddSeconds(0.3); return true; }
        if (yesAnswers >= MaxYes) { LeaveToPlayer(L("the guild kept asking its question"), now); return true; }
        // Only a click that went through counts: the button can be not ready yet while the window fades in.
        if (QuestSteps.Yes()) Note($"quest {quest}: answered Yes to the guild's own question ({++yesAnswers} of {MaxYes})");
        waitUntil = now.AddSeconds(1);
        return true;
    }

    private static IReadOnlyList<string> QuestionsOf(GuildQuestPair guild)
        => new[] { guild.IntroQuest, guild.WayQuest }
            .SelectMany(row => QuestFacts.Of(row) is { } facts ? GuildUnlockPlan.Questions(facts.Text) : Array.Empty<string>()).ToList();

    private static bool Completed(uint row)
        => Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Quest>().GetRowOrDefault(row) is { } q && Services.Unlocks.IsQuestCompleted(q);

    private static string QuestName(uint row)
        => Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Quest>().GetRowOrDefault(row)?.Name.ExtractText() ?? "";

    private static string NpcName(uint npc)
    {
        var name = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.ENpcResident>().GetRowOrDefault(npc)?.Singular.ExtractText() ?? "";
        return name.Length == 0 ? L("the quest giver") : char.ToUpperInvariant(name[0]) + name[1..];
    }

    public void Stop(string? reason = null, bool problem = false, bool now = false)
    {
        core.HandInSkipper.End();
        if (!Active) return;
        stepper.Stop();
        travel.Cancel();
        Interact.StopApproach();
        if (phase == Phase.Left) CountSkipped(leftWhy);
        current = null;
        todo.Clear();
        anchor = null;
        accept = null;
        Status = string.Join(" ", new[] { reason ?? L("Stopped."), Summary() }.Where(t => t.Length > 0));
        Failed = problem;
        EndedAt = DateTime.UtcNow;
        log.Add(Status, problem);
        Note($"stopped: {Status}");
        if (problem) Services.Chat.PrintError("[Provenance] " + Status);
    }

    public void Unload() => Stop();

    public void Note(string text) => DebugLog.Write(Name, text);
}
