using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Game;
using Provenance.Core.Game.Quests;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Quests;
using Provenance.Core.Workers;
using Provenance.Modules.Tribes.Data;
using Provenance.Modules.Tribes.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Tribes.Run;

/// <summary>
/// "Unlock &lt;society&gt;": from a locked society's card, on the player's click only. The run plays the society's unlock
/// chain (<see cref="Tribe.Unlock"/>) quest by quest with the story-quest play (travel to the giver, the class, the accepts,
/// the step engine, the hand-in), then waits for the rank. It never plans dailies: no path from here reaches the
/// planning, a visit or <c>AfterVisit</c>.
/// </summary>
/// <remarks>
/// Spec (tribe unlock, 2026-12-20, B and D): before each quest the chain is judged again (<see cref="UnlockChain.Verdict"/>),
/// so a prerequisite, a class or the policy found on the way ends the unlock with the same reason the card gives. A problem
/// inside a quest pauses with the reason (<see cref="AwaitUser"/>); Resume tries that quest again, at most
/// <see cref="RankPlayClock.MaxPlays"/> starts per quest a run. A knock-out pauses too: the fight isn't fought again by
/// itself, Resume does it (counted as a start). The daily reset doesn't matter to an unlock; a changed character ends it.
/// Bounds are the rank play's (trip 5 minutes, accepts 90 seconds and three talks, 45 minutes of play), and after each
/// hand-in 8 seconds for the journal, after the last 8 seconds for the rank.
/// </remarks>
internal sealed partial class TribeRun
{
    private sealed class UnlockState(Tribe tribe, ulong character)
    {
        public Tribe Tribe { get; } = tribe;
        /// <summary>The character it was started on (a change ends it).</summary>
        public ulong Character { get; } = character;
        /// <summary>The chain is done: since when the rank is waited for (default: not yet).</summary>
        public DateTime RankSince { get; set; }
        /// <summary>Since when the game's quest data wasn't readable before the next quest (default: it was).</summary>
        public DateTime NotReadySince { get; set; }
        /// <summary>Since when a scene kept the next quest from starting (default: none did).</summary>
        public DateTime SceneSince { get; set; }
        /// <summary>The class the quest under way (or the last) was played on.</summary>
        public uint Job { get; set; }
        /// <summary>The quest a knock-out ended, for the question once back up.</summary>
        public string? DownOn { get; set; }
    }

    /// <summary>Survives <see cref="SetBatch"/> and <see cref="EndPlay"/>: it's what Resume goes back to.</summary>
    private UnlockState? unlock;

    private static readonly TimeSpan UnlockSettle = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan UnlockNotReadyAtMost = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan UnlockSceneAtMost = TimeSpan.FromMinutes(5);

    /// <summary>The society whose unlock the run plays, while it does.</summary>
    public Tribe? Unlocking => Active && unlock != null ? unlock.Tribe : null;
    /// <summary>The society the last run unlocked (or tried to); null when the last run did the dailies.</summary>
    public Tribe? LastUnlock { get; private set; }
    /// <summary>The class the unlock's quest is played on (0: none yet).</summary>
    public uint UnlockJob => unlock?.Job ?? 0;
    /// <summary>The unlock quest under way (in the travel and the accepts too), when there is one.</summary>
    public TribeQuest? UnlockQuest => play is { Purpose: PlayPurpose.Unlock } p ? p.Quest : null;

    /// <summary>The Unlock button's verdict for a locked society, on the classes the page read.</summary>
    public UnlockStart UnlockCheck(TribeData data, Tribe t, PlayerClasses who)
    {
        return UnlockChain.Verdict(t.Unlock, data.Quest, Game.Tribes.QuestDone, QuestSteps.Accepted, who, Settings.LeaveOutSay, Says);
    }

    /// <summary>A later quest of the chain the run will stop at (said under the button), null when it can play them all.</summary>
    public UnlockStart? UnlockLater(TribeData data, Tribe t, PlayerClasses who)
        => UnlockChain.LaterRefusal(t.Unlock, data.Quest, Game.Tribes.QuestDone, QuestSteps.Accepted, who, Settings.LeaveOutSay, Says);

    /// <summary>
    /// Why the card's Unlock button is greyed now (null: it starts): the run or another activity going, not logged in, the
    /// data not read, then the chain's own verdict. The other plugins' check is left to the click (the reason shows then).
    /// </summary>
    public string? UnlockBlocker(TribeData data, Tribe t, PlayerClasses who)
    {
        if (Active) return L("The allied society run is going; stop it first.");
        if (core.Activities.Blocker(this) is { } busy) return busy;
        if (!Services.ClientState.IsLoggedIn || !Services.PlayerState.IsLoaded) return L("Log in first.");
        if (!Game.Tribes.Ready) return L("Your character's quest data isn't readable yet; try again in a moment.");
        return UnlockCheck(data, t, who) is { CanStart: false, Reason: var why } ? why : null;
    }

    /// <summary>The chain quest by quest (done, under way, planned, the player's), for the Run tab and the card.</summary>
    public IReadOnlyList<UnlockQuestLine> UnlockLines(TribeData data, Tribe t)
        => UnlockChain.Lines(t.Unlock, data.Quest, Game.Tribes.QuestDone, QuestSteps.Accepted, Settings.LeaveOutSay, Says);

    /// <summary>The quest's script has a /say line (spec A: the data reads the /say text of dailies only, so it's read here).</summary>
    private static bool Says(uint row) => QuestSteps.Script(row) is { Say.Count: > 0 };

    /// <summary>Starts unlocking a society; a reason when it can't.</summary>
    public string? StartUnlock(uint tribeId)
    {
        if (Active) return L("The allied society run is going; stop it first.");
        if (core.Activities.Blocker(this) is { } busy) return busy;
        if (OtherPlugins.StartBlocker(lookFirst: true) is { } inTheWay) return inTheWay;
        if (!Services.ClientState.IsLoggedIn || Services.Objects.LocalPlayer == null || !Services.PlayerState.IsLoaded) return L("Log in first.");
        if (Navigator.CantMove is { } cantMove) return cantMove;
        if (Catalog?.Tribes() is not { Tribes.Count: > 0 } data || data.Tribe(tribeId) is not { } tribe) return L("Still reading the game data.");
        if (!Game.Tribes.Ready) return L("Your character's quest data isn't readable yet; try again in a moment.");
        if (Game.Tribes.Reputation(tribe.Id).Rank > 0) return L($"{tribe.Name} is unlocked already.");
        var verdict = UnlockCheck(data, tribe, module.Planning.Who());
        if (!verdict.CanStart) return verdict.Reason;
        if (tribe.Unlock.Any(s => !Game.Tribes.QuestDone(s.QuestId) && data.Quest(s.QuestId)?.Has(StepKinds.Craft) == true)
            && Raphael.ExecutablePath() == null)
            return L("Provenance's crafting solver (raphael-cli.exe) is missing next to it, so the unlock quests that craft can't be done. Reinstalling Provenance brings it back.");

        core.Config.LastLoop = "tribes";
        Settings.Seen = true;
        core.Config.Save();
        ResetRun();
        unlock = new UnlockState(tribe, Services.PlayerState.ContentId);
        DebugLog.BeginSession("tribes");
        DebugLog.Write("tribes", $"unlock: society {tribe.Id}, chain [{string.Join(",", tribe.Unlock.Select(s => $"{s.QuestId - 0x10000}{(Game.Tribes.QuestDone(s.QuestId) ? " done" : QuestSteps.Accepted(s.QuestId) ? " accepted" : "")}"))}], "
                                 + $"pause for cutscenes {Settings.PauseForCutscenes}, leave out /say {Settings.LeaveOutSay}, job {GameState.CurrentJob}, "
                                 + $"cutscene skipper hooked {Scene.CutsceneSkipperHooked?.ToString() ?? "unknown"}, knock-outs before the run stops {core.Config.Security.MaxKnockOuts}");
        Log(L($"Started unlocking {tribe.Name}."), false);
        LastUnlock = tribe;
        Status = L($"Unlocking {tribe.Name}");
        // The first quest starts on the next frame's tick (this click comes from the page's draw).
        Go(Step.Unlock);
        Wait(0.1);
        return null;
    }

    /// <summary>Between the chain's quests (and after the last), every frame the run isn't paused.</summary>
    private void TickUnlock()
    {
        var u = unlock!;
        if (u.RankSince == default) { NextUnlock(); return; }
        if (Game.Tribes.Reputation(u.Tribe.Id).Rank > 0)
        {
            DebugLog.Write("tribes", $"unlock: society {u.Tribe.Id} rank {Game.Tribes.Reputation(u.Tribe.Id).Rank}");
            Finish(L($"{u.Tribe.Name} is unlocked."), false);
            return;
        }
        if (DateTime.UtcNow - u.RankSince < UnlockSettle) { Wait(0.25); return; }
        DebugLog.Write("tribes", $"[!] unlock: society {u.Tribe.Id} chain done, rank still 0 after {UnlockSettle.TotalSeconds:0} seconds");
        Finish(L($"The unlock quests of {u.Tribe.Name} are done, but the game hasn't shown its rank yet. Look at its card again in a moment."), false);
    }

    /// <summary>
    /// The chain's next quest: judged again, then played (from the journal where it is, else from its giver), or the rank
    /// waited for once all are done. A refusal ends the unlock with its reason.
    /// </summary>
    private void NextUnlock()
    {
        var u = unlock!;
        var now = DateTime.UtcNow;
        if (Catalog?.Tribes() is not { } data || data.Tribe(u.Tribe.Id) is not { } tribe)
        {
            Finish(L("The society data changed. Start again to check the journal."), true);
            return;
        }
        // A scene (a cutscene watched after the hand-in) has a longer limit than the quest data, and its own words.
        if (Scene.Busy || QuestSteps.InCutscene)
        {
            if (u.SceneSince == default) u.SceneSince = now;
            else if (now - u.SceneSince > UnlockSceneAtMost)
            {
                u.SceneSince = default;
                AwaitUser(L($"A scene has gone on for {UnlockSceneAtMost.TotalMinutes:0} minutes. Resume once it has ended."));
                return;
            }
            Wait(0.5);
            return;
        }
        u.SceneSince = default;
        if (!Game.Tribes.Ready || QuestSteps.Loading || !Services.PlayerState.IsLoaded)
        {
            if (u.NotReadySince == default) u.NotReadySince = now;
            else if (now - u.NotReadySince > UnlockNotReadyAtMost)
            {
                u.NotReadySince = default;
                AwaitUser(L("The game's quest data didn't become readable. Resume once the game has finished loading."));
                return;
            }
            Wait(0.5);
            return;
        }
        u.NotReadySince = default;
        if (Services.PlayerState.ContentId != u.Character)
        {
            Finish(L("The character changed. Start the unlock again."), true);
            return;
        }
        var verdict = UnlockCheck(data, tribe, module.Planning.Who());
        if (verdict.Block == UnlockBlock.AllDone)
        {
            u.RankSince = now;
            Status = L("Waiting for the unlock");
            DebugLog.Write("tribes", $"unlock: society {tribe.Id} chain done; waiting for the rank");
            Wait(0.25);
            return;
        }
        if (!verdict.CanStart)
        {
            // A refusal the data shows (a prerequisite, a class, the policy) is a plain stop; data that couldn't be read is a problem.
            DebugLog.Write("tribes", $"[!] unlock: society {tribe.Id} stops at chain step {verdict.Next}: {verdict.Block}");
            var reason = verdict.Reason ?? L("The next unlock quest can't be played.");
            // The player has to take over: told in the chat and a notification too, not only in the log.
            if (verdict.Block != UnlockBlock.Missing) Notify(reason, false);
            Finish(reason, verdict.Block == UnlockBlock.Missing);
            return;
        }
        var step = tribe.Unlock[verdict.Next];
        var quest = data.Quest(step.QuestId)!;
        var row = quest.RowId;
        var starts = playStarts.GetValueOrDefault(row);
        if (!RankPlayClock.MayStart(starts))
        {
            Finish(L($"\"{quest.Name}\" was started {RankPlayClock.MaxPlays} times this run: play the rest yourself."), true);
            return;
        }
        var accepted = QuestSteps.Accepted(row);
        // In the journal: the class it was accepted on, else (not recorded) the one on now.
        var job = verdict.ClassJob != 0 ? verdict.ClassJob : QuestSteps.AcceptJob(row);
        if (job == 0) job = GameState.CurrentJob;
        playStarts[row] = starts + 1;
        u.Job = job;
        u.DownOn = null;
        Status = L($"Starting \"{quest.Name}\"");
        play = new StoryPlay(quest, tribe, job, Standing(data, tribe), now, PlayPurpose.Unlock);
        Paused = Pausing = false;
        Waiting = null;
        WaitingForCutscene = false;
        Log(L($"Playing \"{quest.Name}\" as {ClassJobs.Abbreviation(job)}."), false);
        DebugLog.Write("tribes", $"unlock play {quest.Number} ({quest.Kind}, society {tribe.Id}), start {playStarts[row]} of {RankPlayClock.MaxPlays}, class {job}, "
                                 + $"steps [{quest.Steps}], script /say {QuestSteps.Script(row)?.Say.Count ?? -1} emotes {QuestSteps.Script(row)?.Emotes.Count ?? -1}, {(accepted ? $"already in the journal at step {QuestSteps.Sequence(row)}" : "to accept")}");
        if (accepted) BeginPlayStepper(play);
        else ToPlayTravel(play, now);
    }

    /// <summary>After an unlock quest's hand-in: up to 8 seconds for the journal to show it done, then the next quest.</summary>
    private void SettleUnlock(StoryPlay p, DateTime now)
    {
        if (!Game.Tribes.QuestDone(p.Quest.RowId))
        {
            if (now - p.DoneAt < UnlockSettle) { Wait(0.25); return; }
            DebugLog.Write("tribes", $"[!] unlock play {p.Quest.Number}: handed in, but not done in the journal after {UnlockSettle.TotalSeconds:0} seconds");
            Finish(L($"Handed in \"{p.Quest.Name}\", but the journal doesn't show it done yet. Check your journal, then press Unlock again."), true);
            return;
        }
        Log(L($"Finished \"{p.Quest.Name}\"."), false);
        DebugLog.Write("tribes", $"unlock play {p.Quest.Number} done: {p.Clock.Spent(now).TotalMinutes:0.0} minutes of play");
        play = null;
        quest = null;
        NextUnlock();
    }

    /// <summary>Knocked out during the unlock: once back up, the run waits for the player (Resume tries the quest again).</summary>
    private void UnlockBackUp()
    {
        pauseWhenUp = false;
        var name = unlock!.DownOn;
        unlock.DownOn = null;
        Log(L("Back up."), false);
        AwaitUser(name != null
            ? L($"You were knocked out during \"{name}\". Resume tries it again, or play it yourself and then resume.")
            : L("You were knocked out. Resume carries on with the unlock."));
    }

    private IEnumerable<string> DescribeUnlock()
    {
        if (unlock is not { } u) yield break;
        yield return $"unlock: society {u.Tribe.Id}, class {u.Job}, chain [{string.Join(",", u.Tribe.Unlock.Select(s => $"{s.QuestId - 0x10000}{(Game.Tribes.QuestDone(s.QuestId) ? " done" : QuestSteps.Accepted(s.QuestId) ? " accepted" : "")}"))}]"
                     + (u.RankSince != default ? ", waiting for the rank" : "");
    }
}
