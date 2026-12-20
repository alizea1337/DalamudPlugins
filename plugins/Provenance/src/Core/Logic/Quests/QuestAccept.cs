using System;
using System.Collections.Generic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Quests;

/// <summary>What the accept phase does next at a quest's giver.</summary>
public enum AcceptStep
{
    /// <summary>The quest is in the journal: on to its steps.</summary>
    Done,
    Wait,
    /// <summary>Click through the talk.</summary>
    SkipTalk,
    /// <summary>Pick <see cref="AcceptDecision.Entry"/> in the open menu (the quest's own title).</summary>
    Pick,
    /// <summary>Accept the offer: it's this quest.</summary>
    Accept,
    /// <summary>Decline the offer: it's another quest.</summary>
    Decline,
    /// <summary>Talk to the giver.</summary>
    Talk,
    /// <summary>Stop and ask the player (<see cref="AcceptDecision.Reason"/> says what).</summary>
    Ask,
    /// <summary>Press Complete in the quest's own result window (it came up with the accept).</summary>
    Complete,
    /// <summary>Select <see cref="AcceptDecision.Reward"/> in that window (the engine's rule, as at a hand-in).</summary>
    PickReward,
}

public sealed record AcceptDecision(AcceptStep Step, int Entry = -1, string? Reason = null, RewardOption? Reward = null);

/// <summary>What the game shows at the giver, read on the framework thread.</summary>
/// <param name="SceneBusy">The game has scene tasks pending: no click, no callback.</param>
/// <param name="GameBusy">An event, a cast, a cutscene or a zone change is under way: nothing new is started.</param>
/// <param name="Offer">The title of the quest the journal window offers ("" when it can't be read, null when none is open).</param>
/// <param name="QuestionOpen">A Yes/No question is open (its text isn't passed: it can carry another player's name).</param>
/// <param name="Menu">The open menu's entries (null when none).</param>
/// <param name="TalkOpen">A talk window waits to be clicked through.</param>
/// <param name="AcceptEnabled">The offer's Accept button can be pressed (false: the game says a requirement isn't met).</param>
/// <param name="OtherWindow">The name of another window in the way (a request, a reward, a shop, the teleport list), or null.</param>
/// <param name="Completed">The quest is already done (one with nothing between accept and report can end in the same talk).</param>
/// <param name="OwnResult">
/// The quest's own result window is open. With the quest in the journal that's the step engine's (Done); before the journal
/// has it (the quest ended in the accept's talk) the table picks a reward if one is to be chosen, then presses Complete.
/// </param>
/// <param name="CanComplete">That window's Complete button is lit (it can be lit before a reward is chosen).</param>
/// <param name="Rewards">The rewards that window asks to choose from (empty or null: none read).</param>
/// <param name="ExpectsChoice">The quest has rewards to choose from (its sheet's optional rewards, or the window lists some).</param>
/// <param name="OwnPick">
/// For a menu without the quest's title: the entry the step engine picks when the menu is the quest's own (a role-play
/// question in its text, where any answer goes on; <see cref="StepRules.ChooseEntry"/>), else -1.
/// </param>
public readonly record struct AcceptView(bool Accepted, bool SceneBusy, bool GameBusy, string? Offer, bool QuestionOpen,
    IReadOnlyList<string>? Menu, bool TalkOpen, bool AcceptEnabled = true, string? OtherWindow = null, bool Completed = false,
    bool OwnResult = false, bool CanComplete = false, IReadOnlyList<RewardOption>? Rewards = null, bool ExpectsChoice = false,
    int OwnPick = -1);

/// <summary>
/// The accept phase of a quest (an allied society's rank or stela quest, a Sightseeing Log unlock quest), as a table: talk to the giver, click through the talk, pick the
/// quest's title in a menu, accept the offer with its title and decline any other; everything else (a Yes/No question, a
/// menu that is neither the quest's title nor its own question, an offer whose title can't be read or whose Accept is greyed, any other window) is the
/// player's at once. Bounded by <see cref="Limit"/> and <see cref="MaxTalks"/> in all, trips back to the giver included;
/// nothing is clicked while the game has scene tasks pending.
/// </summary>
public sealed class QuestAccept
{
    /// <summary>The whole accept phase at most (as the dailies' accepts).</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(90);
    /// <summary>Talks to the giver before the player is asked.</summary>
    public const int MaxTalks = 3;
    /// <summary>After a click on Accept, how long to wait for the journal before anything else is tried.</summary>
    public static readonly TimeSpan AcceptSettle = TimeSpan.FromSeconds(3);

    private readonly string name;
    private readonly uint preferredStat;
    private DateTime started;
    private DateTime pressedAt;
    private DateTime completedAt;
    /// <summary>Presses of Complete in the quest's own result window before the player is asked.</summary>
    public const int MaxCompletes = 3;

    /// <param name="questName">The quest's title as the game shows it (compared without control characters, ignoring case).</param>
    /// <param name="preferredStat">The materia stat a reward choice prefers (<see cref="RewardChoice.Pick"/>).</param>
    public QuestAccept(string questName, DateTime started, uint preferredStat = 0)
    {
        name = StepRules.Normal(questName);
        this.started = started;
        this.preferredStat = preferredStat;
    }

    /// <summary>At the giver again after another trip there: the accept's time starts again (the talks so far still count).</summary>
    public void Arrived(DateTime now) => started = now;

    /// <summary>Picks of a reward that didn't make Complete selectable before the player is asked.</summary>
    public const int MaxRewardPicks = 3;
    private RewardOption? picked;
    private int picks;
    private DateTime pickedAt;

    public void Picked(RewardOption reward, DateTime now)
    {
        picked = reward;
        picks++;
        pickedAt = now;
    }

    /// <summary>Talks to the giver so far.</summary>
    public int Talks { get; private set; }

    public void Talked() => Talks++;

    public void Pressed(DateTime now) => pressedAt = now;

    /// <summary>Picks in the accept's menus before the quest's own questions go to the player (a menu that keeps coming back).</summary>
    public const int MaxOwnPicks = 6;
    private int ownPicks;

    /// <summary>The answers given in this accept's menus, for <see cref="StepRules.ChooseEntry"/> (the next answer when one comes back unchanged).</summary>
    public StepMemory Menus { get; } = new();

    /// <summary>An entry of a menu was picked: the quest's title, or one of its own questions (<see cref="AcceptView.OwnPick"/>), which
    /// alone count towards <see cref="MaxOwnPicks"/>.</summary>
    public void MenuPicked(string entry)
    {
        if (!Same(entry)) ownPicks++;
    }

    /// <summary>Presses of Complete so far.</summary>
    public int Completes { get; private set; }

    public void Completing(DateTime now)
    {
        Completes++;
        completedAt = now;
    }

    public AcceptDecision Next(AcceptView v, DateTime now)
    {
        if (v.Accepted || v.Completed) return new AcceptDecision(AcceptStep.Done);
        if (now - started >= Limit)
            return new AcceptDecision(AcceptStep.Ask, Reason: L($"Couldn't accept \"{name}\" within {Limit.TotalSeconds:0} seconds. Accept it yourself, then resume."));
        if (v.SceneBusy) return new AcceptDecision(AcceptStep.Wait);
        // The quest's own result right after the accept (a quest with nothing between accept and report): with the journal
        // behind, Complete is pressed here, a few times at most; a window waiting for a reward choice is waited on (Limit).
        if (v.OwnResult)
        {
            if (completedAt != default && now - completedAt < AcceptSettle) return new AcceptDecision(AcceptStep.Wait);
            if (Completes >= MaxCompletes)
                return new AcceptDecision(AcceptStep.Ask, Reason: L($"The reward window of \"{name}\" didn't close. Complete it yourself, then resume."));
            // A reward to choose: the engine's own rule picks it, as at a hand-in; never Complete before it's picked.
            var offered = v.Rewards ?? Array.Empty<RewardOption>();
            var pick = offered.Count > 0 ? RewardChoice.Pick(offered, preferredStat) : null;
            var action = RewardChoice.Next(v.ExpectsChoice || offered.Count > 0, pick, picked, v.CanComplete);
            if (action == RewardAction.Select && pick != null)
            {
                if (pickedAt != default && now - pickedAt < TimeSpan.FromSeconds(1.5)) return new AcceptDecision(AcceptStep.Wait);
                if (picks >= MaxRewardPicks)
                    return new AcceptDecision(AcceptStep.Ask, Reason: L($"Couldn't choose a reward for \"{name}\". Choose one and complete it yourself, then resume."));
                return new AcceptDecision(AcceptStep.PickReward, Reward: pick);
            }
            return new AcceptDecision(action == RewardAction.Complete ? AcceptStep.Complete : AcceptStep.Wait);
        }
        // A question first: it can sit in front of the offer (after Accept), and nothing behind it is clicked.
        if (v.QuestionOpen)
            return new AcceptDecision(AcceptStep.Ask, Reason: L($"The game asks a question while accepting \"{name}\"; answer it yourself, then resume."));
        if (v.OtherWindow != null)
            return new AcceptDecision(AcceptStep.Ask, Reason: L($"A window Provenance doesn't expect here is open ({v.OtherWindow}). Close it or accept \"{name}\" yourself, then resume."));
        var pending = pressedAt != default && now - pressedAt < AcceptSettle;
        if (v.Offer != null)
        {
            if (v.Offer.Length == 0)
                return new AcceptDecision(AcceptStep.Ask, Reason: L($"Couldn't read the offered quest's title. If it's \"{name}\", accept it yourself, then resume."));
            if (!Same(v.Offer)) return new AcceptDecision(AcceptStep.Decline);
            if (pending) return new AcceptDecision(AcceptStep.Wait);
            if (!v.AcceptEnabled)
                return new AcceptDecision(AcceptStep.Ask, Reason: L($"The game won't let you accept \"{name}\" yet (its Accept button is greyed out). Check the quest window, then resume."));
            return new AcceptDecision(AcceptStep.Accept);
        }
        if (v.TalkOpen) return new AcceptDecision(AcceptStep.SkipTalk);
        if (v.Menu != null)
        {
            for (var i = 0; i < v.Menu.Count; i++)
                if (Same(v.Menu[i])) return new AcceptDecision(AcceptStep.Pick, i);
            // The quest's own question in the accept's talk (the Ixal's "Burning with questions?"): any answer goes on.
            if (v.OwnPick >= 0 && v.OwnPick < v.Menu.Count && ownPicks < MaxOwnPicks) return new AcceptDecision(AcceptStep.Pick, v.OwnPick);
            return new AcceptDecision(AcceptStep.Ask, Reason: L($"The menu doesn't offer \"{name}\". Pick it yourself, then resume."));
        }
        if (v.GameBusy || pending) return new AcceptDecision(AcceptStep.Wait);
        if (Talks >= MaxTalks)
            return new AcceptDecision(AcceptStep.Ask, Reason: L($"Talked to the giver {Talks} times and \"{name}\" wasn't offered. Accept it yourself, then resume."));
        return new AcceptDecision(AcceptStep.Talk);
    }

    private bool Same(string text) => name.Length > 0 && StepRules.Normal(text).Equals(name, StringComparison.CurrentCultureIgnoreCase);
}
