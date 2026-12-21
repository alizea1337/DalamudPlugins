namespace Gambit.Logic;

/// <summary>Beat: each unbeaten NPC once. Farm: one NPC, rematches until its cards are got.</summary>
internal enum TourKind { Beat, Farm }

/// <summary>Provenance's trip for a plugin, from the first word of <c>Provenance.Nav.State</c>; Missing when Provenance can't be asked.</summary>
internal enum Trip { Missing, Idle, Planning, Moving, Arrived, Failed }

/// <summary>The game window the tour is looking at (the game layer picks the one that matters).</summary>
internal enum Shown
{
    None,
    /// <summary>NPC dialogue being shown.</summary>
    Talk,
    /// <summary>The NPC's menu (SelectString, SelectIconString).</summary>
    Menu,
    /// <summary>A Yes/No or a match-type choice owned by the Triple Triad agent.</summary>
    Challenge,
    /// <summary>A Yes/No not owned by the Triple Triad agent: only the player answers it.</summary>
    Question,
    /// <summary>TripleTriadRequest: rules, fee and the Challenge button.</summary>
    Request,
    /// <summary>TripleTriadSelDeck.</summary>
    Deck,
    Board,
    /// <summary>TripleTriadResult.</summary>
    Result,
}

/// <summary>What the tour asks the game layer for. Advance: a click on the NPC's dialogue to show its next line.</summary>
internal enum TourAct { None, Travel, StopTrip, Interact, Advance, PickEntry, AnswerYes, Challenge, Quit, Rematch, Leave }

internal enum TourStep { Travel, Talk, Menu, Challenge, Request, Deck, Match, Result, Rematching, Leaving }

/// <summary>Why one NPC was left out; the tour goes on with the next. LostTooOften: three matches in a row not won (draws count).</summary>
internal enum Skip { TravelFailed, NpcNotFound, NoAnswer, LostTooOften, FarmLimit, NoResult, DeckClosed }

/// <summary>Why the tour stopped.</summary>
internal enum TourEnd
{
    None, Finished, Player, LoggedOut, AutoplayOff, TripsFailed, ProvenanceMissing, ProvenanceBusy, NotEnoughMgp, Question, NoEntry,
    GameBusy, DeckNotChosen, MatchTooLong, Stuck,
    /// <summary>In combat, a cutscene or a duty for longer than the tour waits.</summary>
    Interrupted,
    /// <summary>No button in the window carried the game's own label.</summary>
    NoButton,
}

/// <summary>
/// One tick's reading of the game for the tour (framework thread). <paramref name="Distance"/>: to the NPC, null when
/// it isn't seen. <paramref name="Entry"/>: the menu holds the Triple Triad entry, or the challenge its Yes.
/// <paramref name="Outcome"/>: the result's 1 won, 0 drawn, -1 lost. <paramref name="CardsDone"/>: every card the NPC
/// can give is registered or held as an item. <paramref name="Flying"/>: the character is in the air.
/// <paramref name="ShortOfMgp"/>: the fee would leave less MGP than the player keeps. <paramref name="Interrupted"/>: in a
/// cutscene or a duty. <paramref name="ButtonsReady"/>: the request's or result's buttons carry the game's labels.
/// </summary>
internal readonly record struct TourView(bool SceneClear, Trip Trip, float? Distance, Shown Window, bool Entry = false,
    int? Outcome = null, bool Beaten = false, bool CardsDone = false, bool ShortOfMgp = false, bool RematchDeclined = false,
    bool Flying = false, bool Interrupted = false, bool ButtonsReady = true, bool InCombat = false)
{
    public static Trip ParseTrip(string? state)
    {
        if (state == null) return Trip.Missing;
        var cut = state.IndexOf(':');
        return (cut < 0 ? state : state[..cut]).Trim() switch
        {
            "planning" => Trip.Planning,
            "moving" => Trip.Moving,
            "arrived" => Trip.Arrived,
            "failed" => Trip.Failed,
            _ => Trip.Idle,
        };
    }
}

/// <summary>
/// The NPC tour as a state machine: travel with Provenance, talk, pick the Triple Triad entry, accept, challenge, wait
/// for the player's deck, let autoplay play, then leave or ask for a rematch. Every step has a bound. A step with only
/// the world around it skips the NPC when its bound runs out; a step with a game window still open stops the tour,
/// so the player finds the window as it was. Windows are answered only while the game's scene is clear.
/// </summary>
internal sealed class Tour
{
    /// <summary>In reach to talk (yalms): the trip is ended here and the NPC talked to.</summary>
    public const float Reach = 4.5f;
    public const int MaxLosses = 3, FarmLimit = 30, InteractTries = 6, TalkClicks = 15, TriesWithoutMatch = 3;
    private const long TripBound = 11 * 60_000, TripSettle = 3000, NotFoundBound = 15_000, TalkBound = 12_000, InteractGap = 1000,
        WindowBound = 10_000, DeckBound = 90_000, MatchBound = 6 * 60_000, ResultSettle = 1500, ResultBound = 15_000,
        GoneBound = 10_000, EntrySettle = 1000, ClickGap = 1000, TalkEnd = 3000, DeckGone = 5000, PauseBound = 2 * 60_000;

    private readonly HashSet<uint> been = [];
    private readonly List<(uint Id, Skip Why)> skipped = [];
    private long since, lastInteract, lastClick, arrivedAt, seenAt;
    private long? pausedAt;
    // asked: this visit talked to the NPC or picked its Triple Triad entry, so the Triple Triad challenge that follows is ours to answer.
    private bool sent, underway, travelling, asked;
    // attempts: talks and menu picks since the last match against this NPC.
    private int tries, clicks, tripFailures, losses, attempts, reasks;
    private int? outcome;
    private Trip trip;
    // What leaving the result leads to: the next NPC, talking again, a skip or a stop.
    private (Skip? Skip, TourEnd End, bool Again) after;

    public TourKind Kind { get; private set; }
    public bool Running { get; private set; }
    public TourEnd Stopped { get; private set; }
    public TourStep Step { get; private set; }
    public TriadNpc? Target { get; private set; }
    public IReadOnlyList<(uint Id, Skip Why)> Skipped => skipped;
    /// <summary>NPCs beaten on this tour, and matches played (all NPCs).</summary>
    public int Won { get; private set; }
    public int Matches { get; private set; }
    /// <summary>Matches in a row against this NPC not won (draws count).</summary>
    public int Losses => losses;
    /// <summary>The trip under way is this tour's: only then may the game layer end it.</summary>
    public bool Travelling => travelling;

    public void Start(TourKind kind)
    {
        Kind = kind;
        Running = true;
        Stopped = TourEnd.None;
        been.Clear();
        skipped.Clear();
        Won = Matches = tripFailures = 0;
        Target = null;
        pausedAt = null;
    }

    /// <summary>Ends the tour. True when a trip of ours was under way (the game layer ends it).</summary>
    public bool Stop(TourEnd why)
    {
        if (!Running) return false;
        var trip = travelling;
        Running = false;
        Stopped = why;
        travelling = false;
        Target = null;
        return trip;
    }

    /// <summary>Provenance answered the Travel request with "refused" (a run or another plugin's trip under way).</summary>
    public void TravelRefused() => Stop(TourEnd.ProvenanceBusy);

    /// <param name="next">The next NPC to visit, given the ones this tour has been to; null when none is left.</param>
    public TourAct Tick(long now, TourView view, Func<IReadOnlySet<uint>, TriadNpc?> next)
    {
        if (!Running) return TourAct.None;
        trip = view.Trip;
        if (Target == null)
        {
            Target = next(been);
            if (Target == null) { Stop(TourEnd.Finished); return TourAct.None; }
            losses = attempts = reasks = 0;
            outcome = null;
            Enter(TourStep.Travel, now);
        }
        if (Step != TourStep.Travel && view.Window == Shown.Question) return Stopping(TourEnd.Question);
        // A Triple Triad challenge this visit didn't lead to is the player's to answer.
        if (Step != TourStep.Challenge && view.Window == Shown.Challenge && !asked) return Stopping(TourEnd.Question);
        // In combat nothing is sent; in a cutscene or a duty no trip, no talking, no click on dialogue (the match's own
        // windows go on). The step's time stands still meanwhile.
        if (view.InCombat || view.Interrupted && view.Window is Shown.None or Shown.Talk)
        {
            pausedAt ??= now;
            return now - pausedAt > PauseBound ? Stopping(TourEnd.Interrupted) : TourAct.None;
        }
        if (pausedAt is { } paused)
        {
            long held = now - paused;
            since += held;
            seenAt += held;
            if (arrivedAt != 0) arrivedAt += held;
            pausedAt = null;
            // An attack fails Provenance's trip: the trip is asked for again, twice at most for one NPC.
            if (Step == TourStep.Travel && sent && view.Trip == Trip.Failed)
            {
                if (++reasks > 2) return End(Skip.TravelFailed);
                Enter(TourStep.Travel, now);
            }
        }
        long age = now - since;
        switch (Step)
        {
            case TourStep.Travel: return Travel(now, view, age);
            case TourStep.Talk:
                if (attempts > TriesWithoutMatch) return End(Skip.NoAnswer);
                if (Follow(view.Window, now)) return TourAct.None;
                if (view.Window == Shown.Talk) return Dialogue(now, view);
                if (age > TalkBound) return End(Skip.NoAnswer);
                if (view.Window != Shown.None || !view.SceneClear || tries >= InteractTries || now - lastInteract < InteractGap) return TourAct.None;
                tries++;
                lastInteract = now;
                asked = true;
                return TourAct.Interact;
            case TourStep.Menu:
                // The menu back again and again without a match (the player quitting each request): left to the player.
                if (attempts > TriesWithoutMatch) return Stopping(TourEnd.Stuck);
                return Answer(view, now, age, Shown.Menu, TourAct.PickEntry, TourEnd.NoEntry);
            case TourStep.Challenge: return Answer(view, now, age, Shown.Challenge, TourAct.AnswerYes, TourEnd.NoEntry);
            case TourStep.Request:
                if (view.Window != Shown.Request)
                {
                    if (!Follow(view.Window, now) && age > WindowBound) return Leave((Skip.NoAnswer, TourEnd.None, false), now);
                    return TourAct.None;
                }
                if (sent) return age > WindowBound ? Stopping(TourEnd.Stuck) : TourAct.None;
                if (!view.SceneClear) return age > WindowBound ? Stopping(TourEnd.GameBusy) : TourAct.None;
                if (!view.ButtonsReady) return age > WindowBound ? Stopping(TourEnd.NoButton) : TourAct.None;
                sent = true;
                since = now;
                if (view.ShortOfMgp) return Leave((null, TourEnd.NotEnoughMgp, false), now, TourAct.Quit);
                return TourAct.Challenge;
            case TourStep.Deck:
                if (view.Window is Shown.Board) { Enter(TourStep.Match, now); return TourAct.None; }
                if (view.Window == Shown.Deck) seenAt = now;
                // The deck window gone for good without a board: the player closed it, so this NPC is left for now.
                else if (view.Window is Shown.None or Shown.Talk && now - seenAt > DeckGone) return Leave((Skip.DeckClosed, TourEnd.None, false), now);
                return age > DeckBound ? Stopping(TourEnd.DeckNotChosen) : TourAct.None;
            case TourStep.Match:
                if (view.Window == Shown.Result)
                {
                    outcome = view.Outcome;
                    Matches++;
                    attempts = 0;
                    if (outcome == 1) losses = 0;
                    else losses++;
                    Enter(TourStep.Result, now);
                    return TourAct.None;
                }
                if (view.Window == Shown.Board)
                {
                    seenAt = now;
                    return age > MatchBound ? Stopping(TourEnd.MatchTooLong) : TourAct.None;
                }
                // The board gone without a result window: count it by the beaten flag alone.
                if (now - seenAt < GoneBound) return TourAct.None;
                return Kind == TourKind.Beat && view.Beaten ? End(null, won: true) : End(Skip.NoResult);
            case TourStep.Result: return Result(view, now, age);
            case TourStep.Rematching:
                if (view.Window is Shown.Request or Shown.Deck or Shown.Board) { Follow(view.Window, now); return TourAct.None; }
                if (view.Window is Shown.None or Shown.Talk) { Enter(TourStep.Talk, now); return TourAct.None; }
                return age > ResultBound ? Stopping(TourEnd.Stuck) : TourAct.None;
            case TourStep.Leaving:
                // The NPC's closing line comes first: nothing goes on while it shows.
                if (view.Window == Shown.Talk) return Dialogue(now, view);
                if (view.Window != Shown.None) return age > GoneBound ? Stopping(TourEnd.Stuck) : TourAct.None;
                if (after.End != TourEnd.None) return Stopping(after.End);
                if (after.Again) { Enter(TourStep.Talk, now); return TourAct.None; }
                return End(after.Skip, won: after.Skip == null && Kind == TourKind.Beat);
        }
        return TourAct.None;
    }

    private TourAct Travel(long now, TourView view, long age)
    {
        if (Kind == TourKind.Beat && view.Beaten) return End(null);
        // No trip (and no teleport fee) to an NPC the tour could only quit for want of MGP.
        if (view.ShortOfMgp) return Stopping(TourEnd.NotEnoughMgp);
        if (view.Distance is <= Reach)
        {
            // Overhead in the air: the trip lands first, rather than ending with the character on the mount mid-air.
            if (travelling && view.Flying && view.Trip is Trip.Planning or Trip.Moving) return TourAct.None;
            tripFailures = 0;
            var stop = travelling && view.Trip is Trip.Planning or Trip.Moving;
            travelling = false;
            Enter(TourStep.Talk, now);
            return stop ? TourAct.StopTrip : TourAct.None;
        }
        if (!sent)
        {
            if (!view.SceneClear) return age > WindowBound ? Stopping(TourEnd.GameBusy) : TourAct.None;
            sent = travelling = true;
            underway = false;
            return TourAct.Travel;
        }
        if (view.Trip == Trip.Missing) return Stopping(TourEnd.ProvenanceMissing);
        if (view.Trip is Trip.Planning or Trip.Moving) underway = true;
        // An end state read before the trip was seen under way may be the last trip's.
        var ended = underway || age > TripSettle;
        if (ended && view.Trip == Trip.Failed || age > TripBound)
        {
            if (++tripFailures >= 2) return Stopping(TourEnd.TripsFailed);
            return End(Skip.TravelFailed);
        }
        if (ended && view.Trip is Trip.Arrived or Trip.Idle)
        {
            travelling = false;
            if (arrivedAt < since) arrivedAt = now;
            if (now - arrivedAt > NotFoundBound) return End(Skip.NpcNotFound);
        }
        return TourAct.None;
    }

    /// <summary>
    /// One click on the dialogue a second, at most <see cref="TalkClicks"/>, each only while the scene is clear; dialogue
    /// still there after that, or a scene that stays busy, stops the tour.
    /// </summary>
    private TourAct Dialogue(long now, TourView view)
    {
        if (!view.SceneClear) return now - since > TalkBound ? Stopping(TourEnd.GameBusy) : TourAct.None;
        if (now - lastClick < ClickGap) return TourAct.None;
        if (clicks >= TalkClicks) return now - lastClick > TalkEnd ? Stopping(TourEnd.Stuck) : TourAct.None;
        clicks++;
        lastClick = now;
        // The step's bound counts from the last line shown.
        since = now;
        return TourAct.Advance;
    }

    private TourAct Answer(TourView view, long now, long age, Shown window, TourAct act, TourEnd missing)
    {
        if (view.Window != window)
        {
            if (!Follow(view.Window, now) && age > WindowBound) return Leave((Skip.NoAnswer, TourEnd.None, false), now);
            return TourAct.None;
        }
        // A window that has just opened may not have filled its entries yet.
        if (!view.Entry) return age > EntrySettle ? Stopping(missing) : TourAct.None;
        if (sent) return age > WindowBound ? Stopping(TourEnd.Stuck) : TourAct.None;
        if (!view.SceneClear) return age > WindowBound ? Stopping(TourEnd.GameBusy) : TourAct.None;
        sent = true;
        since = now;
        // One answer per question: the next challenge needs a new talk or menu pick.
        asked = act == TourAct.PickEntry;
        if (asked) attempts++;
        return act;
    }

    private TourAct Result(TourView view, long now, long age)
    {
        if (view.Window != Shown.Result)
        {
            // Only the match's own windows lead on from here; a menu or a question is never answered from the result.
            if (view.Window is Shown.Request or Shown.Deck or Shown.Board && Follow(view.Window, now)) return TourAct.None;
            return age > GoneBound ? End(null, won: Kind == TourKind.Beat && view.Beaten) : TourAct.None;
        }
        // The beaten flag and a dropped card arrive a moment after the window.
        if (age < ResultSettle) return TourAct.None;
        if (!view.SceneClear) return age > ResultBound ? Stopping(TourEnd.GameBusy) : TourAct.None;
        if (!view.ButtonsReady) return age > ResultBound ? Stopping(TourEnd.NoButton) : TourAct.None;
        bool won = outcome == 1 || view.Beaten;
        (Skip? Skip, TourEnd End, bool Again)? leave = Kind switch
        {
            TourKind.Beat when won => (null, TourEnd.None, false),
            TourKind.Beat when losses >= MaxLosses => (Skip.LostTooOften, TourEnd.None, false),
            TourKind.Farm when view.CardsDone => (null, TourEnd.None, false),
            TourKind.Farm when Matches >= FarmLimit => (Skip.FarmLimit, TourEnd.None, false),
            _ when view.ShortOfMgp => (null, TourEnd.NotEnoughMgp, false),
            _ => null,
        };
        if (leave == null && view.RematchDeclined) leave = (null, TourEnd.None, true);
        if (leave is { } l) return Leave(l, now, TourAct.Leave);
        Step = TourStep.Rematching;
        since = now;
        return TourAct.Rematch;
    }

    /// <summary>Moves to the step a window belongs to; true when the window led somewhere.</summary>
    private bool Follow(Shown window, long now)
    {
        TourStep? to = window switch
        {
            Shown.Menu => TourStep.Menu,
            Shown.Challenge => TourStep.Challenge,
            Shown.Request => TourStep.Request,
            Shown.Deck => TourStep.Deck,
            Shown.Board => TourStep.Match,
            _ => null,
        };
        if (to is not { } step || step == Step) return false;
        Enter(step, now);
        return true;
    }

    /// <summary>To the Leaving step: the NPC's closing line is clicked away, then <paramref name="then"/> is carried out.</summary>
    private TourAct Leave((Skip? Skip, TourEnd End, bool Again) then, long now, TourAct act = TourAct.None)
    {
        after = then;
        Step = TourStep.Leaving;
        clicks = 0;
        since = now;
        return act;
    }

    private void Enter(TourStep step, long now)
    {
        Step = step;
        since = now;
        sent = false;
        seenAt = now;
        if (step is TourStep.Talk or TourStep.Travel) asked = false;
        if (step == TourStep.Talk) { tries = 0; attempts++; }
        if (step is TourStep.Talk or TourStep.Leaving) clicks = 0;
        if (step == TourStep.Travel) { arrivedAt = 0; underway = false; }
    }

    /// <summary>
    /// A trip of ours that may still be under way: asked for and not seen under way yet (the state read may still be the
    /// last trip's), or seen planning or moving.
    /// </summary>
    private bool OursUnderWay => travelling && (!underway || trip is Trip.Planning or Trip.Moving);

    /// <summary>Stops the tour; a trip of ours still under way is ended with it.</summary>
    private TourAct Stopping(TourEnd why)
    {
        var ours = OursUnderWay;
        Stop(why);
        return ours ? TourAct.StopTrip : TourAct.None;
    }

    /// <summary>Done with this NPC; a trip of ours still under way is ended.</summary>
    private TourAct End(Skip? skip, bool won = false)
    {
        var ours = OursUnderWay;
        if (Target != null)
        {
            been.Add(Target.Id);
            if (skip is { } s) skipped.Add((Target.Id, s));
            else if (won) Won++;
        }
        Target = null;
        travelling = false;
        return ours ? TourAct.StopTrip : TourAct.None;
    }
}

/// <summary>
/// The autoplay setting a tour switches on, given back when the tour ends: the player's own choice from before the tour,
/// unless autoplay went off meanwhile (the player, the stop command or a wrong input), which then stands.
/// </summary>
internal sealed class AutoplayLoan
{
    private bool? before;

    /// <summary>The tour switched autoplay on and has not given it back yet.</summary>
    public bool Lent => before != null;

    /// <summary>Called as the tour switches autoplay on. A tour started again before the last gave it back keeps the first choice.</summary>
    public void Take(bool current) => before ??= current;

    /// <summary>The autoplay setting once the tour has ended, from the one it has now.</summary>
    public bool GiveBack(bool current)
    {
        var was = before ?? current;
        before = null;
        return was && current;
    }
}
