using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Game;
using Provenance.Core.Game.Quests;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Quests;
using Provenance.Core.Workers.Quests;
using Provenance.Modules.Tribes.Data;
using Provenance.Modules.Tribes.Game;
using Provenance.Modules.Tribes.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Tribes.Run;

/// <summary>A quest the rank prompt offers to play, with why it can't be played (null when it can).</summary>
/// <param name="Label">The button's text.</param>
internal sealed record RankOffer(uint QuestId, string Name, string Label, string? Problem);

/// <summary>
/// "Play the rank quest": from the run's rank prompt (a daily filled the bar), on the player's click only. The run
/// travels to the giver, puts on the class, accepts the quest (<see cref="QuestAccept"/>), plays it with the step engine to
/// the hand-in, waits for the new rank, then plans the day again. Only quests <see cref="RankQuestPolicy"/> allows; a Qitari
/// stela quest is the player's pick of the two. Every wait is bounded (the trip 5 minutes, the accepts 90 seconds and
/// three talks, the quest 45 minutes of play); any window or question it doesn't know stops it to ask, and it never starts
/// a quest again by itself (the player may, three times a run).
/// </summary>
/// <remarks>
/// The play itself (travel, accept, the step engine, the hand-in) is one machine for every story quest the run plays,
/// with a purpose: a rank quest (here), or a quest of a society's unlock chain (<c>TribeRun.Unlock.cs</c>). Only what
/// comes after the hand-in, the guards against a changed day or character, and the texts differ by purpose.
/// </remarks>
internal sealed unsafe partial class TribeRun
{
    private enum PlayPhase { Travel, Accept, Play, Settle }

    /// <summary>Why a story quest is played: it raises the rank, or it's one of the society's unlock quests.</summary>
    private enum PlayPurpose { Rank, Unlock }

    private sealed class StoryPlay(TribeQuest quest, Tribe tribe, uint job, RankReading before, DateTime now, PlayPurpose purpose = PlayPurpose.Rank)
    {
        public PlayPurpose Purpose { get; } = purpose;
        public TribeQuest Quest { get; } = quest;
        public Tribe Tribe { get; } = tribe;
        /// <summary>The class it's accepted on (the quest locks to it).</summary>
        public uint Job { get; } = job;
        /// <summary>The standing at the click: the hand-in should raise its rank.</summary>
        public RankReading Before { get; } = before;
        public RankPlayClock Clock { get; } = new(now);
        public PlayPhase Phase { get; set; }
        public RankTrip? Trip { get; set; }
        public QuestAccept? Accept { get; set; }
        public RankCheckpoint? Check { get; set; }
        public DateTime DoneAt { get; set; }
        public int GiverTrips { get; set; }
        /// <summary>The accepts stopped to ask the player (a Resume then counts as a start).</summary>
        public bool AskedInAccept { get; set; }
        public bool Stela => Quest.Kind == TribeQuestKind.Side;
        /// <summary>The debug log's name for it (the rank play's lines stay as they were).</summary>
        public string Tag => Purpose == PlayPurpose.Unlock ? "unlock play" : "rank play";
    }

    /// <summary>Trips back to the giver while accepting before the player is asked.</summary>
    private const int MaxPlayGiverTrips = 2;

    private StoryPlay? play;
    private IReadOnlyList<RankOffer> rankOffers = Array.Empty<RankOffer>();
    /// <summary>Starts of each quest this run (Quest sheet row): <see cref="RankPlayClock.MaxPlays"/> at most.</summary>
    private readonly Dictionary<uint, int> playStarts = new();
    private StepperState playLastState;

    /// <summary>The quests the rank prompt offers to play now (empty when none, or while one is played).</summary>
    public IReadOnlyList<RankOffer> RankOffers
        => Active && Paused && rankPrompt != null && play == null && rankTrip == null ? rankOffers : Array.Empty<RankOffer>();

    /// <summary>
    /// The rank quest after the bar filled, or the stela quests before it (one of the pair is played, the player picks).
    /// Each with the reason it's the player's: the policy, its class, the starts so far.
    /// </summary>
    private IReadOnlyList<RankOffer> BuildRankOffers(TribeData data, Tribe tribe, int rank)
    {
        if (tribe.RankQuest(rank) is not { } next) return Array.Empty<RankOffer>();
        var list = new List<RankOffer>();
        if (next.OneOfFirst.Count > 0 && !next.OneOfFirst.Any(q => Game.Tribes.QuestDone(q.QuestId)))
        {
            var taken = next.OneOfFirst.Where(q => QuestSteps.Accepted(q.QuestId)).ToList();
            foreach (var (id, name) in taken.Count > 0 ? taken : next.OneOfFirst)
                if (data.Quest(id) is { } stela) list.Add(Offer(stela, name, L($"Play \"{name}\"")));
        }
        else if (!Game.Tribes.QuestDone(next.QuestId) && data.Quest(next.QuestId) is { } quest)
            list.Add(Offer(quest, next.Name, L("Play the rank quest")));
        return list;
    }

    private RankOffer Offer(TribeQuest quest, string name, string label)
    {
        var script = QuestSteps.Script(quest.RowId);
        string? problem = null;
        if (script == null) problem = L("Couldn't read the quest's data");
        else if (RankQuestPolicy.Judge(quest, script.Say.Count > 0, script.Emotes.Count > 0) is { CanPlay: false, Reason: { } why }) problem = why;
        else if (!RankPlayClock.MayStart(playStarts.GetValueOrDefault(quest.RowId)))
            problem = L($"Started {RankPlayClock.MaxPlays} times this run: play the rest yourself");
        else if (!QuestSteps.Accepted(quest.RowId) && TribeClasses.ClassNeed(quest, module.Planning.Who()) is { } need) problem = need.Text;
        DebugLog.Write("tribes", $"rank prompt offers {quest.Number} \"{quest.Kind}\": {problem ?? "playable"}");
        return new RankOffer(quest.RowId, name, label, problem);
    }

    /// <summary>The prompt's reasons for the offers the player has to play themselves (empty when one can be played).</summary>
    private string RankOfferNote()
    {
        if (rankOffers.Count == 0 || rankOffers.Any(o => o.Problem == null)) return "";
        return string.Concat(rankOffers.Select(o => " " + L($"\"{o.Name}\": {o.Problem}.")));
    }

    public void PlayRank(uint questRow) => _ = RunRankAction(() =>
    {
        // Every refused click says why: the button never just does nothing.
        void Refuse(string why, string note)
        {
            DebugLog.Write("tribes", $"[!] play {questRow - 0x10000} refused: {note}");
            Log(why, true);
        }
        if (RankOffers.FirstOrDefault(o => o.QuestId == questRow) is not { } offer) { Refuse(L("That quest isn't offered any more."), "not offered"); return; }
        if (offer.Problem != null) { Refuse(offer.Problem, "offer has a problem"); return; }
        if (!RankPlayClock.MayStart(playStarts.GetValueOrDefault(questRow)))
        {
            Refuse(L($"Started {RankPlayClock.MaxPlays} times this run: play the rest yourself"), "start cap");
            return;
        }
        // Logs its own reason (the game busy, or the day changed).
        if (!CanResumeReports()) return;
        if (Catalog?.Tribes() is not { } data || data.Quest(questRow) is not { } quest || data.Tribe(quest.TribeId) is not { } tribe)
        {
            Refuse(L("The society data changed. Start again to check the journal."), "quest or society missing from the catalogue");
            return;
        }
        var accepted = QuestSteps.Accepted(questRow);
        var who = module.Planning.Who();
        // Already in the journal: its accept class, else (not recorded) the class the run would pick, else the one on now.
        var job = accepted ? QuestSteps.AcceptJob(questRow) : 0;
        if (job == 0) job = TribeClasses.Choose(quest, who);
        if (job == 0 && accepted) job = GameState.CurrentJob;
        if (job == 0)
        {
            var why = TribeClasses.ClassNeed(quest, who)?.Text ?? L($"Needs {TribeClasses.Who(quest.Classes)} at level {Math.Max(1, quest.Level)}");
            rankOffers = BuildRankOffers(data, tribe, Game.Tribes.Reputation(tribe.Id).Rank);
            Refuse(L($"\"{offer.Name}\": {why}."), "no class qualifies now");
            return;
        }
        var now = DateTime.UtcNow;
        playStarts[questRow] = playStarts.GetValueOrDefault(questRow) + 1;
        play = new StoryPlay(quest, tribe, job, Standing(data, tribe), now);
        Paused = Pausing = false;
        Waiting = null;
        WaitingForCutscene = false;
        Log(L($"Playing \"{offer.Name}\" as {ClassJobs.Abbreviation(job)}."), false);
        DebugLog.Write("tribes", $"rank play {quest.Number} ({quest.Kind}, society {tribe.Id} rank {play.Before.Rank}), start {playStarts[questRow]} of {RankPlayClock.MaxPlays}, "
                                 + $"class {job}, {(accepted ? $"already in the journal at step {QuestSteps.Sequence(questRow)}" : "to accept")}");
        if (accepted) BeginPlayStepper(play);
        else ToPlayTravel(play, now);
    });

    private void ToPlayTravel(StoryPlay p, DateTime now)
    {
        p.Phase = PlayPhase.Travel;
        p.Trip = new RankTrip(now);
        travel.Cancel();
    }

    /// <summary>
    /// On to the accepts. One <see cref="QuestAccept"/> covers the trips back to the giver too (its 90 seconds and three
    /// talks are in all); a fresh one only when the player resumes after a stop.
    /// </summary>
    private void ToPlayAccept(StoryPlay p, DateTime now, bool fresh = false)
    {
        p.Phase = PlayPhase.Accept;
        if (fresh || p.Accept == null) p.Accept = new QuestAccept(p.Quest.Name, now);
        equipTries = 0;
    }

    /// <summary>The windows that stand in the way of an accept and that the table doesn't handle, by addon name.</summary>
    private static readonly string[] InTheWayOfAccept =
        { "JournalResult", "Request", "TelepotTown", "Shop", "ShopExchangeItem", "ShopExchangeCurrency", "InclusionShop", "RecipeNote", "Trade" };

    private static string? OtherWindow()
    {
        foreach (var name in InTheWayOfAccept)
            if (Interact.IsOpen(name)) return name;
        return null;
    }

    /// <summary>The play, every frame (the stepper, the crafter and the gatherer need it).</summary>
    private void TickPlay()
    {
        var p = play!;
        var now = DateTime.UtcNow;
        if (p.Purpose == PlayPurpose.Unlock)
        {
            // The daily reset doesn't matter to an unlock; another character does.
            if (Services.PlayerState.IsLoaded && Services.PlayerState.ContentId != unlock!.Character)
            {
                Finish(L("The character changed. Start the unlock again."), true);
                return;
            }
        }
        // Past the daily reset the item being made or gathered is finished first; another character ends it at once.
        else if (Services.PlayerState.IsLoaded && rankCheck?.Before.MayGoOn(Services.PlayerState.ContentId, Game.Tribes.DayNumber, crafting || gathering) != true)
        {
            RestartDay();
            return;
        }
        // Not mid-craft or mid-node: that item would be lost.
        if (!crafting && !gathering && p.Clock.Expired(now))
        {
            EndPlay(L($"\"{p.Quest.Name}\" took more than {RankPlayClock.Limit.TotalMinutes:0} minutes. Finish it yourself, then resume."));
            return;
        }
        switch (p.Phase)
        {
            case PlayPhase.Travel: TickPlayTravel(p, now); return;
            case PlayPhase.Accept: TickPlayAccept(p, now); return;
            case PlayPhase.Play: TickPlayStepper(p, now); return;
            case PlayPhase.Settle: TickPlaySettle(p, now); return;
        }
    }

    private void TickPlayTravel(StoryPlay p, DateTime now)
    {
        if (QuestSteps.InCutscene) return;
        var ready = Services.PlayerState.IsLoaded && Game.Tribes.Ready && !QuestSteps.Loading && !Scene.Busy;
        var action = p.Trip!.Next(now, travel.Current == QuestTravel.State.Idle, ready);
        switch (action)
        {
            case RankTravel.Wait: return;
            case RankTravel.Start:
                if (!StartPlayTrip(p)) EndPlay(L($"Couldn't tell where \"{p.Quest.Name}\" starts. Travel there yourself or resume."));
                return;
            case RankTravel.Tick:
                travel.Tick();
                Status = travel.Status;
                if (!travel.Done) return;
                break;
        }
        var unlocking = p.Purpose == PlayPurpose.Unlock;
        if (action == RankTravel.Expired)
            EndPlay(unlocking ? L($"The trip to \"{p.Quest.Name}\" timed out. Travel there yourself or resume.") : L("The trip to the rank quest timed out. Travel there yourself or resume."));
        else if (travel.Current != QuestTravel.State.Arrived)
            EndPlay(unlocking ? L($"Could not reach where \"{p.Quest.Name}\" starts. Travel there yourself or resume.") : L("Could not reach the rank quest. Travel there yourself or resume."));
        else
        {
            DebugLog.Write("tribes", $"{p.Tag} {p.Quest.Number}: at the giver");
            ToPlayAccept(p, now);
        }
    }

    /// <summary>Where the quest starts, from its own row (<c>IssuerStart</c>, <c>IssuerLocation</c>): the rank quest's giver or a stela.</summary>
    private bool StartPlayTrip(StoryPlay p)
    {
        var row = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Quest>().GetRowOrDefault(p.Quest.RowId);
        if (row?.IssuerLocation.ValueNullable is not { } at || at.Territory.RowId == 0 || at.X == 0 && at.Y == 0 && at.Z == 0) return false;
        var npc = row.Value.IssuerStart.RowId;
        travel.OnFoot = travel.NoFly = travel.KeepMount = false;
        travel.GoTo(TribeData.NpcName(npc), at.Territory.RowId, new Vector3(at.X, at.Y, at.Z), StepRules.TalkWithin, null, knownHeight: true, giver: npc);
        DebugLog.Write("tribes", $"{p.Tag} {p.Quest.Number}: to giver {npc} in {at.Territory.RowId} at {at.X:0},{at.Y:0},{at.Z:0}");
        return true;
    }

    private static string Clean(string text) => StepRules.Normal(TribeData.CleanName(text));

    private void TickPlayAccept(StoryPlay p, DateTime now)
    {
        if (now < waitUntil) return;
        var row = p.Quest.RowId;
        var offerOpen = Interact.Ready("JournalAccept") != null;
        var view = new AcceptView(QuestSteps.Accepted(row), Scene.Busy, QuestSteps.Busy,
            offerOpen ? Clean(QuestSteps.OfferTitle() ?? "") : null,
            QuestSteps.Question() != null, QuestSteps.Menu()?.Entries, Interact.IsOpen("Talk"),
            AcceptEnabled: !offerOpen || QuestSteps.AcceptEnabled(), OtherWindow: OtherWindow(), OwnPick: QuestSteps.OwnMenuPick(row, p.Accept!));
        var d = p.Accept!.Next(view, now);
        Status = L($"Accepting \"{p.Quest.Name}\"");
        switch (d.Step)
        {
            case AcceptStep.Done:
                Log(L($"Accepted \"{p.Quest.Name}\" as {ClassJobs.Abbreviation(GameState.CurrentJob)}."), false);
                BeginPlayStepper(p);
                return;
            case AcceptStep.Wait: Wait(0.3); return;
            case AcceptStep.SkipTalk: Interact.SkipTalk(); Wait(0.3); return;
            case AcceptStep.Pick:
                if (QuestSteps.Menu() is { } menu && d.Entry < menu.Entries.Count)
                {
                    DebugLog.Write("tribes", $"{p.Purpose.ToString().ToLowerInvariant()} accept: menu [{string.Join(" / ", menu.Entries.Select(StepRules.Normal))}] -> {d.Entry}");
                    QuestSteps.PickInAccept(p.Accept!, d.Entry);
                }
                Wait(1);
                return;
            case AcceptStep.Accept:
                // The quest locks to the class it's accepted on: on another one, declined and the class put on first.
                if (GameState.CurrentJob != p.Job)
                {
                    if (QuestSteps.Decline()) DebugLog.Write("tribes", $"{p.Purpose.ToString().ToLowerInvariant()} accept: offer declined, on {GameState.CurrentJob} not {p.Job}");
                    Wait(1);
                    return;
                }
                if (QuestSteps.Accept())
                {
                    p.Accept.Pressed(now);
                    DebugLog.Write("tribes", $"{p.Purpose.ToString().ToLowerInvariant()} accept: accept \"{view.Offer}\"");
                }
                Wait(1);
                return;
            case AcceptStep.Decline:
                if (QuestSteps.Decline()) DebugLog.Write("tribes", $"{p.Purpose.ToString().ToLowerInvariant()} accept: offer \"{view.Offer}\" declined (another quest)");
                Wait(1);
                return;
            case AcceptStep.Ask:
                // The reasons carry no question text (it can name another player): only the quest and a window name.
                DebugLog.Write("tribes", $"[!] {p.Purpose.ToString().ToLowerInvariant()} accept {p.Quest.Number}: {d.Reason}");
                AskInAccept(p, d.Reason!);
                return;
        }

        // Talk: on the quest's class first.
        if (GameState.CurrentJob != p.Job)
        {
            if (!OnCraftClass(p.Job, out var cant) && cant != null) AskInAccept(p, L($"Couldn't put on the class for \"{p.Quest.Name}\" ({cant}). Change class yourself, then resume."));
            return;
        }
        var start = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Quest>().GetRowOrDefault(row);
        var npcId = start?.IssuerStart.RowId ?? 0;
        var territory = start?.IssuerLocation.ValueNullable?.Territory.RowId ?? 0;
        var npc = QuestTravel.GiverNpc(territory, npcId);
        var action = QuestTravel.ActionAtGiver(npc);
        if (npc == null || action == GiverAction.Approach)
        {
            if (++p.GiverTrips > MaxPlayGiverTrips)
            {
                AskInAccept(p, L($"Couldn't get to {GiverOf(npcId)} to accept \"{p.Quest.Name}\". Accept it yourself, then resume."));
                return;
            }
            ToPlayTravel(p, now);
            return;
        }
        if (action == GiverAction.Dismount) { QuestSteps.GetOff(); Wait(1.5); return; }
        if (Interact.Refusal(npc) is { } refused)
        {
            AskInAccept(p, L($"Couldn't talk to {GiverOf(npcId)} ({refused}). Accept \"{p.Quest.Name}\" yourself, then resume."));
            return;
        }
        if (!Interact.TryStart(npc).HasValue) { Wait(0.5); return; }
        p.Accept.Talked();
        DebugLog.Write("tribes", $"{p.Purpose.ToString().ToLowerInvariant()} accept: talk to {npcId}, try {p.Accept.Talks} of {QuestAccept.MaxTalks}");
        Wait(1.5);
    }

    /// <summary>The accepts stop to ask; a Resume afterwards starts them afresh and counts as a start (a plain Pause doesn't).</summary>
    private void AskInAccept(StoryPlay p, string why)
    {
        p.AskedInAccept = true;
        AwaitUser(why);
    }

    /// <summary>The giver's name, or "the giver" when the sheet has none. The stelae's givers (1032659, 1032660) are ENpcs too.</summary>
    private static string GiverOf(uint npc) => TribeData.NpcName(npc) is { Length: > 0 } name ? name : L("the giver");

    private void BeginPlayStepper(StoryPlay p)
    {
        var row = p.Quest.RowId;
        p.Phase = PlayPhase.Play;
        quest = new PlannedQuest(p.Quest, QuestSteps.AcceptJob(row), true, false, null, null);
        playLastState = StepperState.Idle;
        equipTries = 0;
        // To the hand-in: no stop at the report.
        stepper.Begin(row, new StepOptions(Settings.PauseForCutscenes, Settings.LeaveOutSay, core.Config.Combat.ClassJob, Settings.HandInLosingTomestones,
            StopAtReport: false, SealsLost: Settings.HandInLosingSeals, PreferredMateriaStat: Settings.PreferredMateriaStat));
    }

    private void TickPlayStepper(StoryPlay p, DateTime now)
    {
        if (crafting) { TickCrafting(); return; }
        if (gathering) { TickGathering(); return; }
        if (now < waitUntil) return;
        TickStepper();
        var state = stepper.State;
        if (state != playLastState)
        {
            DebugLog.Write("tribes", $"{p.Tag} {p.Quest.Number}: {playLastState} -> {state}{(stepper.Problem != null ? $" ({stepper.Problem})" : "")}, {stepper.Status}");
            playLastState = state;
        }
        switch (state)
        {
            case StepperState.Working:
                Status = stepper.Status;
                return;
            case StepperState.NeedsCraft:
                StartCrafting();
                return;
            case StepperState.NeedsGather:
                StartGathering();
                return;
            case StepperState.WaitingForUser:
                AwaitUser(stepper.Problem ?? L("The quest needs you for a step; do it, then resume."), stepper.PausedForCutscene, logged: stepper.Problem != null);
                return;
            case StepperState.Done:
                p.Phase = PlayPhase.Settle;
                p.DoneAt = now;
                p.Check = new RankCheckpoint(p.Before, now);
                quest = null;
                Wait(0.5);
                return;
            default:
                // Failed, or let go without saying why: the stepper wrote why to the log. Never started again by itself.
                if (stepper.Problem == null) Log(L($"\"{p.Quest.Name}\" couldn't go on."), true);
                EndPlay(L($"\"{p.Quest.Name}\" stopped. Finish it yourself, then resume."));
                return;
        }
    }

    /// <summary>After the hand-in: up to 8 seconds for the new rank, then the day is planned again (the new rank brings new dailies).</summary>
    private void TickPlaySettle(StoryPlay p, DateTime now)
    {
        if (now < waitUntil) return;
        if (p.Purpose == PlayPurpose.Unlock)
        {
            SettleUnlock(p, now);
            return;
        }
        if (Catalog?.Tribes() is not { } data)
        {
            Finish(L("The society data changed. Start again to check the journal."), true);
            return;
        }
        if (p.Stela)
        {
            // The journal can take a moment: otherwise the stela pair would be offered again.
            if (!Game.Tribes.QuestDone(p.Quest.RowId) && now - p.DoneAt < TimeSpan.FromSeconds(8)) { Wait(0.25); return; }
            Log(L($"Finished \"{p.Quest.Name}\"."), false);
            DebugLog.Write("tribes", $"rank play {p.Quest.Number}: stela done; offering the rank quest");
            play = null;
            var live = Standing(data, p.Tribe);
            OfferRank(data, p.Tribe, live);
            AwaitUser(rankPrompt!);
            return;
        }
        var standing = Standing(data, p.Tribe);
        switch (p.Check!.Read(standing, QuestSteps.Accepted(p.Quest.RowId), now))
        {
            case RankAction.Wait: Wait(0.25); return;
            case RankAction.Restart: RestartDay(); return;
            case RankAction.Review:
                Log(L($"Finished \"{p.Quest.Name}\", but the game hasn't shown the new rank yet. Planning the day again."), true);
                break;
            default:
                var rankName = data.RankName(p.Tribe, standing.Rank, false);
                Log(L($"Finished \"{p.Quest.Name}\": {p.Tribe.Name} is now {rankName}. Planning the day again."), false);
                break;
        }
        DebugLog.Write("tribes", $"rank play {p.Quest.Number} done: rank {p.Before.Rank} -> {standing.Rank}, value {standing.Value}/{standing.Needed}, "
                                 + $"{p.Clock.Spent(now).TotalMinutes:0.0} minutes of play");
        play = null;
        AfterVisit();
    }

    /// <summary>
    /// The play stops (the player is asked, with why). Resume then carries on with the dailies, and the buttons stay for
    /// another start; in an unlock, Resume tries the quest again (a start).
    /// </summary>
    private void EndPlay(string why)
    {
        DebugLog.Write("tribes", $"[!] {play?.Tag ?? "rank play"} {play?.Quest.Number} ends in {play?.Phase}: {why}");
        stepper.Stop();
        travel.Cancel();
        if (crafting)
        {
            crafter.Release("the rank quest stopped");
            crafting = false;
        }
        if (gathering)
        {
            StopGatherer();
            gathering = false;
        }
        quest = null;
        // The buttons come back with the starts counted (a quest started three times is greyed out).
        if (play is { Purpose: PlayPurpose.Rank } p && Catalog?.Tribes() is { } data) rankOffers = BuildRankOffers(data, p.Tribe, p.Before.Rank);
        play = null;
        AwaitUser(why);
    }

    /// <summary>
    /// Resume while a play is under way: the trip and the settle go on; the accepts start again (a fresh 90 seconds,
    /// counted as a start); the quest's step goes on where it waited.
    /// </summary>
    private void ResumePlay(bool wasPaused)
    {
        var p = play!;
        var now = DateTime.UtcNow;
        p.Clock.Resume(now);
        if (!wasPaused)
        {
            if (crafting) crafter.Resume();
            stepper.HoldAfterFight = false;
            return;
        }
        switch (p.Phase)
        {
            case PlayPhase.Accept when QuestSteps.Accepted(p.Quest.RowId):
                BeginPlayStepper(p);
                break;
            case PlayPhase.Accept:
                // After the accepts stopped to ask: a fresh try, counted as a start. After a plain Pause (the player's,
                // or a fight): a fresh 90 seconds, not counted.
                if (p.AskedInAccept)
                {
                    var plays = playStarts.GetValueOrDefault(p.Quest.RowId);
                    if (!RankPlayClock.MayStart(plays))
                    {
                        EndPlay(L($"\"{p.Quest.Name}\" wasn't accepted after {RankPlayClock.MaxPlays} tries. Accept it yourself, then resume."));
                        return;
                    }
                    playStarts[p.Quest.RowId] = plays + 1;
                }
                p.AskedInAccept = false;
                p.GiverTrips = 0;
                ToPlayAccept(p, now, fresh: true);
                break;
            case PlayPhase.Play:
                if (stepper.State == StepperState.WaitingForUser || stepper.Paused) stepper.Resume();
                if (crafting && crafter.IsPaused) crafter.Resume();
                if (gathering) gatherer.Resume();
                break;
        }
        equipTries = 0;
        Wait(0.3);
    }

    /// <summary>The prompt when a society's bar is full: the rank quest and where it starts, what can be played, and why not.</summary>
    private void OfferRank(TribeData data, Tribe tribe, RankReading live)
    {
        rankPrompt = L($"{tribe.Name} reputation is full. Complete the rank quest first, or resume now for the other rewards.");
        rankDestination = null;
        if (tribe.RankQuest(live.Rank) is { } next)
        {
            if (next.OneOfFirst.Count > 0 && !next.OneOfFirst.Any(q => Game.Tribes.QuestDone(q.QuestId)))
            {
                var names = string.Join(", ", next.OneOfFirst.Select(q => q.Name));
                rankPrompt += " " + L($"Complete one of these quests first: {names}.");
            }
            else
            {
                rankPrompt += " " + L($"{next.Name} starts with {next.NpcName} in {next.Place}.");
                if (next.Npc != 0 && next.Territory != 0 && !QuestSteps.Accepted(next.QuestId)
                    && !Game.Tribes.QuestDone(next.QuestId)) rankDestination = next;
            }
        }
        rankOffers = BuildRankOffers(data, tribe, live.Rank);
        rankPrompt += RankOfferNote();
    }

    private IEnumerable<string> DescribePlay()
    {
        if (play is { } p)
            yield return $"{p.Tag} {p.Quest.Number} ({p.Quest.Kind}): {p.Phase}, class {p.Job}, rank before {p.Before.Rank}, "
                         + $"{p.Clock.Spent(DateTime.UtcNow).TotalMinutes:0.0} minutes of play, talks {p.Accept?.Talks ?? 0}, giver trips {p.GiverTrips}";
        foreach (var o in rankOffers) yield return $"rank offer {o.QuestId - 0x10000}: {o.Problem ?? "playable"}";
        foreach (var (row, n) in playStarts) yield return $"{(unlock != null ? "unlock" : "rank")} quest {row - 0x10000} started {n} times this run";
    }
}
