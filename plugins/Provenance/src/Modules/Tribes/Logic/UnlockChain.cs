using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Quests;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Tribes.Logic;

/// <summary>Where one quest of a society's unlock chain stands.</summary>
public enum UnlockQuestState
{
    Done,
    /// <summary>In the journal: the run goes on with it where it is.</summary>
    UnderWay,
    /// <summary>Still to do: the run plays it.</summary>
    Planned,
    /// <summary>The policy keeps it with the player (<see cref="UnlockQuestLine.Reason"/> says why).</summary>
    Yours,
}

/// <summary>One quest of the chain, for the Run tab's list and the card.</summary>
public sealed record UnlockQuestLine(TribeUnlockStep Step, UnlockQuestState State, string? Reason);

/// <summary>What keeps the Unlock button from starting (None: it starts).</summary>
public enum UnlockBlock
{
    None,
    /// <summary>Every quest of the chain is done (the game may not have sent the rank yet).</summary>
    AllDone,
    /// <summary>A quest outside the chain (the main scenario, a gate side quest) isn't done.</summary>
    Prerequisite,
    /// <summary>No class of the player can take the next quest.</summary>
    Class,
    /// <summary>The policy keeps the next quest with the player.</summary>
    Policy,
    /// <summary>The next quest's data couldn't be read.</summary>
    Missing,
}

/// <summary>The verdict on the Unlock button.</summary>
/// <param name="Next">The chain's first quest not done (its index in the chain); -1 when all are.</param>
/// <param name="ClassJob">The class the next quest is accepted on (0 when it's in the journal already, or can't be).</param>
public sealed record UnlockStart(UnlockBlock Block, string? Reason, int Next, uint ClassJob)
{
    public bool CanStart => Block == UnlockBlock.None;
}

/// <summary>
/// A society's unlock chain (one or two quests, <see cref="Tribe.Unlock"/>): where each quest stands, and whether the
/// Unlock button can start and why not. The run asks it again before each quest, so a refusal found on the way is said
/// the same way as on the card.
/// </summary>
/// <remarks>
/// Spec (tribe unlock, 2026-12-20): only the next quest's direct prerequisites are named, and never played; a gate whose
/// own prerequisite isn't done is named alone (the player follows the game's chain). A quest already in the journal goes
/// on where it is (no gate or class check: the game took it). A fitting class that isn't on is no reason: the run puts it
/// on. The policy is <see cref="UnlockQuestPolicy"/>.
/// </remarks>
public static class UnlockChain
{
    /// <summary>The journal sections of the main scenario (<c>JournalSection</c> 0: A Realm Reborn to Endwalker, 1: Dawntrail).</summary>
    public static bool MainScenarioSection(uint section) => ChainPrerequisite.MainScenarioSection(section);

    /// <summary>Each quest of the chain: done, under way, planned, or the player's (and why).</summary>
    /// <param name="says">The quest's script has a /say line (the data reads the /say text of dailies only).</param>
    public static IReadOnlyList<UnlockQuestLine> Lines(IReadOnlyList<TribeUnlockStep> steps, Func<uint, TribeQuest?> quest,
        Func<uint, bool> done, Func<uint, bool> accepted, bool leaveOutSay, Func<uint, bool>? says = null)
    {
        var list = new List<UnlockQuestLine>(steps.Count);
        foreach (var s in steps)
        {
            if (done(s.QuestId)) { list.Add(new UnlockQuestLine(s, UnlockQuestState.Done, null)); continue; }
            if (quest(s.QuestId) is { } q && UnlockQuestPolicy.Judge(q, leaveOutSay, says?.Invoke(s.QuestId) == true) is { CanPlay: false, Reason: var why })
            {
                list.Add(new UnlockQuestLine(s, UnlockQuestState.Yours, why));
                continue;
            }
            list.Add(new UnlockQuestLine(s, accepted(s.QuestId) ? UnlockQuestState.UnderWay : UnlockQuestState.Planned, null));
        }
        return list;
    }

    /// <summary>
    /// Whether the Unlock button starts now, on the next quest of the chain, and on which class. Only the next quest keeps
    /// it from starting (spec, criterion 1); a later one's refusal is <see cref="LaterRefusal"/>, said under the button, and
    /// ends the run when it comes to it.
    /// </summary>
    /// <param name="says">The quest's script has a /say line (the data reads the /say text of dailies only).</param>
    public static UnlockStart Verdict(IReadOnlyList<TribeUnlockStep> steps, Func<uint, TribeQuest?> quest, Func<uint, bool> done,
        Func<uint, bool> accepted, PlayerClasses who, bool leaveOutSay, Func<uint, bool>? says = null)
    {
        var next = -1;
        for (var i = 0; i < steps.Count; i++)
            if (!done(steps[i].QuestId)) { next = i; break; }
        if (next < 0) return new UnlockStart(UnlockBlock.AllDone, L("Its unlock quests are done, but the game hasn't sent the rank yet."), -1, 0);
        return Judge(steps, next, quest, done, accepted, who, leaveOutSay, says);
    }

    /// <summary>
    /// The first refusal among the quests after the next one (its data, a prerequisite outside the chain, the policy, a
    /// class that can take it), as the card says it under the button: the run plays up to it, then stops. Null when none.
    /// </summary>
    public static UnlockStart? LaterRefusal(IReadOnlyList<TribeUnlockStep> steps, Func<uint, TribeQuest?> quest, Func<uint, bool> done,
        Func<uint, bool> accepted, PlayerClasses who, bool leaveOutSay, Func<uint, bool>? says = null)
    {
        var next = -1;
        for (var i = 0; i < steps.Count; i++)
            if (!done(steps[i].QuestId)) { next = i; break; }
        if (next < 0) return null;
        for (var i = next + 1; i < steps.Count; i++)
        {
            if (done(steps[i].QuestId)) continue;
            if (Judge(steps, i, quest, done, accepted, who, leaveOutSay, says, later: true) is { CanStart: false } refused) return refused;
        }
        return null;
    }

    /// <summary>One quest of the chain. A later one's prerequisites inside the chain are the quests before it.</summary>
    private static UnlockStart Judge(IReadOnlyList<TribeUnlockStep> steps, int index, Func<uint, TribeQuest?> quest, Func<uint, bool> done,
        Func<uint, bool> accepted, PlayerClasses who, bool leaveOutSay, Func<uint, bool>? says, bool later = false)
    {
        var step = steps[index];
        if (quest(step.QuestId) is not { } q)
            return new UnlockStart(UnlockBlock.Missing, L($"Couldn't read the data of \"{step.Name}\"."), index, 0);
        var inJournal = accepted(step.QuestId);
        if (!inJournal && step.Territory == 0)
            return new UnlockStart(UnlockBlock.Missing, L($"Couldn't tell where \"{step.Name}\" starts: accept it yourself, then press Unlock."), index, 0);
        if (!inJournal && MissingPrerequisite(step, steps, done) is { } missing)
            return new UnlockStart(UnlockBlock.Prerequisite, Describe(missing), index, 0);
        if (UnlockQuestPolicy.Judge(q, leaveOutSay, says?.Invoke(step.QuestId) == true) is { CanPlay: false, Reason: var why })
            return new UnlockStart(UnlockBlock.Policy, L($"\"{step.Name}\": {why}."), index, 0);
        if (inJournal) return new UnlockStart(UnlockBlock.None, null, index, 0);
        var job = ChooseClass(q, who);
        if (job == 0)
        {
            var level = Math.Max(1, q.Level);
            var need = q.AnyClass ? L($"Needs a class at level {level} with a saved gearset")
                : TribeClasses.ClassNeed(q, who)?.Text ?? L($"Needs {TribeClasses.Who(q.Classes)} at level {level}");
            return new UnlockStart(UnlockBlock.Class, L($"\"{step.Name}\": {need}."), index, 0);
        }
        // A fight on the class it's accepted on needs no other job: only a crafter or gatherer changes to the Monster drops job.
        var fightsOnIt = q.AnyClass && who.Of(job) is { Fights: true };
        if (!fightsOnIt && TribeClasses.FighterNeed(q, who) is { } fight)
            return new UnlockStart(UnlockBlock.Class, L($"\"{step.Name}\": {fight.Text}."), index, 0);
        return new UnlockStart(UnlockBlock.None, null, index, later ? 0 : job);
    }

    /// <summary>
    /// The class an unlock quest is accepted on: for an "All Classes" quest the one that's on when it's at the quest's level
    /// (else any at the level with a gearset), otherwise the society quests' own choice (<see cref="TribeClasses.Choose"/>).
    /// 0 when none can.
    /// </summary>
    public static uint ChooseClass(TribeQuest quest, PlayerClasses who)
    {
        if (!quest.AnyClass) return TribeClasses.Choose(quest, who);
        var level = Math.Max(1, quest.Level);
        if (who.Current != 0 && who.Of(who.Current) is { } on && on.Level >= level) return who.Current;
        return who.All.Where(c => c.HasGearset && c.Level >= level).Select(c => c.ClassJob).FirstOrDefault();
    }

    /// <summary>
    /// The first prerequisite outside the chain that keeps the quest from being offered: with "any one" (join 2), the
    /// first of them when none is done; otherwise the first not done. Null when none.
    /// </summary>
    public static UnlockPrerequisite? MissingPrerequisite(TribeUnlockStep step, IReadOnlyList<TribeUnlockStep> chain, Func<uint, bool> done)
    {
        var inChain = chain.Select(s => s.QuestId).ToHashSet();
        var outside = step.Previous.Where(p => !inChain.Contains(p.QuestId)).ToList();
        if (outside.Count == 0) return null;
        // With "any one", a quest of the chain before it is enough (the run plays it first).
        if (step.AnyOnePrevious) return outside.Count < step.Previous.Count || outside.Any(p => done(p.QuestId)) ? null : outside[0];
        return outside.FirstOrDefault(p => !done(p.QuestId));
    }

    /// <summary>
    /// "Needs the main scenario quest "In Pursuit of the Past" done first: from Alphinaud in Coerthas Central Highlands
    /// (12.5, 16.4), on a combat class at level 41."
    /// </summary>
    public static string Describe(UnlockPrerequisite p)
    {
        var giver = p.Giver.Length > 0 ? p.Giver : L("its giver");
        var where = p.MapPosition == Vector2.Zero ? p.Place : $"{p.Place} ({p.MapPosition.X:0.0}, {p.MapPosition.Y:0.0})";
        return (p.MainScenario, p.Requirement.Length > 0) switch
        {
            (true, true) => L($"Needs the main scenario quest \"{p.Name}\" done first: from {giver} in {where}, on {p.Requirement}."),
            (true, false) => L($"Needs the main scenario quest \"{p.Name}\" done first: from {giver} in {where}."),
            (false, true) => L($"Needs the quest \"{p.Name}\" done first: from {giver} in {where}, on {p.Requirement}."),
            _ => L($"Needs the quest \"{p.Name}\" done first: from {giver} in {where}."),
        };
    }
}
