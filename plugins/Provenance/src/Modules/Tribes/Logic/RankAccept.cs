using System;
using System.Collections.Generic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Tribes.Logic;

/// <summary>What the accept phase does next at a rank quest's giver.</summary>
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
}

public sealed record AcceptDecision(AcceptStep Step, int Entry = -1, string? Reason = null);

/// <summary>What the game shows at the giver, read on the framework thread.</summary>
/// <param name="SceneBusy">The game has scene tasks pending: no click, no callback.</param>
/// <param name="GameBusy">An event, a cast, a cutscene or a zone change is under way: nothing new is started.</param>
/// <param name="Offer">The title of the quest the journal window offers ("" when it can't be read, null when none is open).</param>
/// <param name="QuestionOpen">A Yes/No question is open (its text isn't passed: it can carry another player's name).</param>
/// <param name="Menu">The open menu's entries (null when none).</param>
/// <param name="TalkOpen">A talk window waits to be clicked through.</param>
/// <param name="AcceptEnabled">The offer's Accept button can be pressed (false: the game says a requirement isn't met).</param>
/// <param name="OtherWindow">The name of another window in the way (a request, a reward, a shop, the teleport list), or null.</param>
public readonly record struct AcceptView(bool Accepted, bool SceneBusy, bool GameBusy, string? Offer, bool QuestionOpen,
    IReadOnlyList<string>? Menu, bool TalkOpen, bool AcceptEnabled = true, string? OtherWindow = null);

/// <summary>
/// The accept phase of a rank quest (or stela quest), as a table: talk to the giver, click through the talk, pick the
/// quest's title in a menu, accept the offer with its title and decline any other; everything else (a Yes/No question, a
/// menu without the quest, an offer whose title can't be read or whose Accept is greyed, any other window) is the
/// player's at once. Bounded by <see cref="Limit"/> and <see cref="MaxTalks"/> in all, trips back to the giver included;
/// nothing is clicked while the game has scene tasks pending.
/// </summary>
public sealed class RankAccept
{
    /// <summary>The whole accept phase at most (as the dailies' accepts).</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(90);
    /// <summary>Talks to the giver before the player is asked.</summary>
    public const int MaxTalks = 3;
    /// <summary>After a click on Accept, how long to wait for the journal before anything else is tried.</summary>
    public static readonly TimeSpan AcceptSettle = TimeSpan.FromSeconds(3);

    private readonly string name;
    private readonly DateTime started;
    private DateTime pressedAt;

    /// <param name="questName">The quest's title as the game shows it (compared without control characters, ignoring case).</param>
    public RankAccept(string questName, DateTime started)
    {
        name = StepRules.Normal(questName);
        this.started = started;
    }

    /// <summary>Talks to the giver so far.</summary>
    public int Talks { get; private set; }

    public void Talked() => Talks++;

    public void Pressed(DateTime now) => pressedAt = now;

    public AcceptDecision Next(AcceptView v, DateTime now)
    {
        if (v.Accepted) return new AcceptDecision(AcceptStep.Done);
        if (now - started >= Limit)
            return new AcceptDecision(AcceptStep.Ask, Reason: L($"Couldn't accept \"{name}\" within {Limit.TotalSeconds:0} seconds. Accept it yourself, then resume."));
        if (v.SceneBusy) return new AcceptDecision(AcceptStep.Wait);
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
            return new AcceptDecision(AcceptStep.Ask, Reason: L($"The menu doesn't offer \"{name}\". Pick it yourself, then resume."));
        }
        if (v.GameBusy || pending) return new AcceptDecision(AcceptStep.Wait);
        if (Talks >= MaxTalks)
            return new AcceptDecision(AcceptStep.Ask, Reason: L($"Talked to the giver {Talks} times and \"{name}\" wasn't offered. Accept it yourself, then resume."));
        return new AcceptDecision(AcceptStep.Talk);
    }

    private bool Same(string text) => name.Length > 0 && StepRules.Normal(text).Equals(name, StringComparison.CurrentCultureIgnoreCase);
}

/// <summary>
/// The time a rank quest's play has been working, without the pauses (a cutscene watched, a step the player did), and how
/// many times the player has started it this run. Past <see cref="Limit"/> the run stops and asks; past
/// <see cref="MaxPlays"/> it no longer offers the button.
/// </summary>
public sealed class RankPlayClock
{
    /// <summary>A whole rank quest at most: several zone trips, cutscenes and fights.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromMinutes(45);
    /// <summary>Starts of one quest per run (the first and two more after a stop); the run never starts it again by itself.</summary>
    public const int MaxPlays = 3;

    private TimeSpan spent;
    private DateTime since;

    public RankPlayClock(DateTime now) => since = now;

    public bool Running => since != default;

    public void Pause(DateTime now)
    {
        if (!Running) return;
        spent += now - since;
        since = default;
    }

    public void Resume(DateTime now)
    {
        if (!Running) since = now;
    }

    public TimeSpan Spent(DateTime now) => spent + (Running ? now - since : TimeSpan.Zero);

    public bool Expired(DateTime now) => Spent(now) >= Limit;

    /// <summary>Another start of a quest started <paramref name="plays"/> times already is allowed.</summary>
    public static bool MayStart(int plays) => plays < MaxPlays;
}
