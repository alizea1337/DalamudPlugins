using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;
using TableUI;
using TableUI.Logic;
using Tenpai.Logic;

namespace Tenpai.Game;

internal sealed partial class Mahjong(IGameGui gui, IDataManager data, ITextureProvider textures, Journal log, Journal game,
    RecordFile<MahjongMatch> records, IPlayerState player, IDutyState duty, WindowInputs inputs) : Table(gui, "Emj")
{
    private readonly EmjReader reader = new(data);
    private readonly Analysis<Decision> solver = new();
    // A discard's highlight and commit on separate readings, and the decision they carry out.
    private readonly DiscardSteps steps = new();
    private (Decision Plan, long Hand) committing;
    // The discard sent this turn, until its tile is seen landing in the own river.
    private readonly DiscardCheck landing = new();
    private int landingKind = -1;
    private long? disabledSince;
    private long handedLogged = -1, playedPrompt = -1;
    // Who has answered the call list, Tenpai or the player.
    private readonly CallAnswers answers = new();
    // The prompt whose self-drawn win was passed.
    private long passedWin = -1;
    private Situation? turn;
    private Decision? plan;
    private Target target;
    private long? entered;
    // The first moments at a table are the player's.
    private const long Settling = 6000;
    private (long Hand, int Slot)? declared;
    private readonly PromptCycle cycle = new();
    // Tells the player raising a tile from the game's own raise; fed from every reading of a readable turn. A new one for every
    // match: what it has learnt about a resting cursor may be wrong, and must not go on for longer.
    private RaiseWatch raise = new();
    private readonly PromptLog<(int State, int Op, int Value)> hears = new(8);
    // What kept autoplay from sending on its turn, and what the game showed raised in which state.
    private readonly PromptLog<string> waits = new(6);
    private readonly PromptLog<(int State, string Raise, int Calls)> raises = new(8);
    // The first reading with the game selecting is told even when a sliding tile has used up the lines before it.
    private readonly PromptLog<bool> selects = new(1);
    private long? unclear, unsure;
    private long shownPrompt = -1;
    // Own called sets only ever grow within a hand, so a flickering meld strip cannot fake a new prompt.
    private int sets;
    // The chi sequence chosen before the game's picker opens.
    private (int Low, int Offered)? chi;
    // Why the last reading failed or input stopped. Kept across ticks so the window can say it.
    private Reason why;
    private int detail;
    private (Reason, int, int) logged;
    private int[] risks = new int[14];
    // The look-ahead: one search per table, a deadline per prompt, and the engine's choice whenever it cannot run.
    private static readonly int Threads = Math.Clamp(Environment.ProcessorCount / 2 - 1, 1, 4);
    private readonly Thinker search = new();

    /// <summary>The stop command and unloading: the look-ahead's threads stop thinking now, not when their budget runs out.</summary>
    public override void Stop() => search.Invalidate();
    private Look? look;
    private TurnClock clock = new();
    // The prompt on which the engine's choice was used because the look-ahead ran late: it stays for that prompt.
    private long fellBack = -1;
    private string? failureNoted;
    // Why the engine's choice stands without a look-ahead, for the game log; null when the look-ahead decided.
    private string? unlooked;
    // The game told line by line: every player's moves and how each own decision was made.
    private readonly GameLog story = new();
    private string? ended;
    private long promptSince;
    private readonly PromptLog<(Call Action, int Kind, int Low)> decided = new(3);
    // A quiet ready hand chosen at the riichi prompt, carried past the Pass to its discard.
    private (long Prompt, Candidate Move)? follow;

    public override string Name => "Tenpai";
    public override Mode Mode => Modes.Tenpai;
    public override Dalamud.Game.Text.SeIconChar Mark => Dalamud.Game.Text.SeIconChar.BoxedLetterT;

    protected override void Clear()
    {
        inputs.Watch(0);
        turn = null;
        plan = null;
        target = default;
        entered = unclear = unsure = null;
        declared = null;
        chi = null;
        sets = 0;
        why = Reason.None;
        detail = 0;
        landing.Cancel();
        steps.Clear();
        undecided = null;
        disabledSince = null;
        solver.Invalidate();
        reader.Reset();
        search.Invalidate();
        look = null;
        clock = new();
        fellBack = -1;
        follow = null;
    }

    // Starts the prompt's clock from a fresh reading of the turn timer. The reading and the digits it came from are logged
    // when they change.
    private string clockLogged = "";
    private unsafe void OpenClock(AtkUnitBase* addon, long prompt, long now, bool calls)
    {
        int? left = reader.TimeLeft(addon, now, fresh: true);
        if (reader.TakeClockLayout() is { } layout) log.Information("Tenpai turn timer nodes: {Layout}", layout);
        clock.Open(prompt, left, Settings.ThinkSeconds, now, promptSince, calls);
        var key = $"{left?.ToString() ?? "unread"} ({reader.ClockDigits})";
        if (key == clockLogged) return;
        clockLogged = key;
        log.Information("Tenpai turn clock opens at {Clock} s, look-ahead budget {Budget} ms of the {Setting} s setting", key, clock.Budget, Settings.ThinkSeconds);
    }

    // Opens the prompt's clock, or gives it the timer's next reading.
    private unsafe void KeepTime(AtkUnitBase* addon, long prompt, long now, bool calls)
    {
        if (!clock.Opened(prompt)) OpenClock(addon, prompt, now, calls);
        else clock.Read(reader.TimeLeft(addon, now), now);
    }

    // The look-ahead's decision so far and whether it is final. Only a final decision may send input; until then the
    // current leader is shown and outlined. The engine's choice stands when there is nothing to compare, the
    // budget is too short, or the search fails.
    private unsafe (Decision Plan, bool Final) Think(AtkUnitBase* addon, Situation snapshot, Decision prior, long key, long prompt, long now)
    {
        if (follow is { } f && f.Prompt == prompt && snapshot.Options.Length == 0 && prior.Action == Call.Discard &&
            prior.Moves.Any(m => snapshot.Slots[m.Index].Tile.Kind == f.Move.Kind))
        {
            unlooked = "kept from the passed riichi";
            return (Lookahead.Decide(snapshot, prior, f.Move), true);
        }
        bool calls = snapshot.Options.Length > 0 && snapshot.Slots.Length % 3 == 2;
        KeepTime(addon, prompt, now, calls);
        // The list can come after the clock was opened. Told before the search starts: it takes its time from the deadline.
        if (calls) clock.Calls(now);
        if (clock.Budget < 300 || fellBack == prompt)
        {
            if (fellBack != prompt) unlooked = Settings.ThinkSeconds <= 0 ? "the look-ahead is off" : $"the turn clock left {clock.Budget} ms to look ahead";
            search.Invalidate();
            look = null;
            return (prior, true);
        }
        // Finding the candidates runs in the search too: a call prompt's options are costly to judge on the framework thread.
        long remaining = Math.Max(0, clock.Deadline - now);
        var current = search.Get(key, (token, progress) =>
            Lookahead.Think(snapshot, prior, new Limits(Budget: remaining, Threads: Threads), token, progress));
        if (now >= clock.Deadline) search.Finish();
        // Act the moment the budget ends: a search that has not answered a second later is dropped for the engine's
        // choice, which then stands for the rest of the prompt.
        if (search.Failure is { } failure && failure != failureNoted)
        {
            failureNoted = failure;
            log.Warning("Tenpai look-ahead failed ({Error}); the engine's choice stands", failure);
        }
        if (search.Failed || current?.Done != true && now >= clock.Deadline + TurnClock.Grace)
        {
            fellBack = prompt;
            unlooked = search.Failed ? "the look-ahead failed" : "the look-ahead ran late";
            search.Invalidate();
            look = null;
            return (prior, true);
        }
        look = current;
        unlooked = null;
        return current == null ? (prior, false) : (current.Choice, current.Done);
    }


    // No advice and no input while the table can't be read safely at all; logged once per match and reason.
    private Reason refused;
    private void Refuse(Reason reason, int info)
    {
        turn = null;
        plan = null;
        target = default;
        why = reason;
        detail = info;
        if (refused != reason)
        {
            refused = reason;
            log.Warning("Tenpai leaves the table to the player: {Reason} {Detail}", reason, info);
        }
        HandOver();
    }

    // Stops input for the rest of this prompt. Advice keeps following the table.
    private void Stop(Reason reason, int info = 0)
    {
        why = reason;
        detail = info;
        HandOver();
    }

    private void Note(Reason reason, int info, int state, Reading table)
    {
        why = reason;
        detail = info;
        if (logged == (reason, info, state)) return;
        logged = (reason, info, state);
        if (reason == Reason.None) return;
        // Ids and counts only: nothing read from the game's text.
        // An unreadable hand slot also gives its texture number, so a new face can be told from an empty slot.
        int icon = reason == Reason.HandTile ? table.Slots.FirstOrDefault(s => s.Number == info).Icon : 0;
        log.Information("Tenpai could not read the table: {Reason} {Detail} (state {State}, {Slots} hand slots, {Options} options, popup {Popup}, picker {Picker}, rivers {Rivers}, own sets {Melds}, icon {Icon})",
            reason, info, state, table.Slots.Length, table.Options.Length, table.Popup, table.Picker == true,
            string.Join("/", table.Rivers.Select(r => r.Length)), table.Melds.Length > 0 ? table.Melds[0].Length : 0, icon);
    }

    protected override unsafe void Observe(AtkUnitBase* addon, long now, bool auto)
    {
        long prompt;
        int state;
        inputs.Own = true;
        try { prompt = Play(addon, now, auto, out state); }
        finally { inputs.Own = false; }
        // After a hand-over a tile in the river is the player's: it no longer tells whether Tenpai's input landed.
        if (Manual) landing.Cancel();
        // Every hand-over of a turn autoplay was playing is logged once per prompt with its reason (ids and numbers only).
        if (Manual && prompt == playedPrompt && prompt != handedLogged)
        {
            handedLogged = prompt;
            log.Information("Tenpai handed the turn to the player: {Reason} {Detail} (state {State}, {Gate}, {Time} ms into the prompt)",
                why == Reason.None ? Reason.Stalled : why, detail, state, Blocked(addon) ?? "nothing in the way", now - promptSince);
        }
    }

    private unsafe long Play(AtkUnitBase* addon, long now, bool auto, out int state)
    {
        entered ??= now;
        var given = inputs.Take();
        state = EmjReader.State(addon);
        if (reader.Broken)
        {
            Track(addon, state, now);
            Refuse(Reason.GameData, 0);
            return -1;
        }
        if (state == EmjState.Deal) sets = 0;
        var table = reader.Gather(addon, state, now);
        Track(addon, state, now);
        // The reading takes seat 0 as the player's own (melds, river, riichi); a panel found elsewhere would play another seat's tiles.
        // For as long as it reads so: one reading while the panels slide in must not cost the whole match.
        if (own is int seat && seat != 0) { Refuse(Reason.OwnSeat, seat); return -1; }
        table = table with { Standing = Stand(addon, table, state), Scores = standing.Scores };
        risks = Faces.Risks(addon);
        Tell(addon, table, now);
        Land(table, now);
        sets = Math.Max(sets, PromptCycle.Sets(table.Melds[0]));
        // Gate stages per prompt: +0 a call, a pass or Next; +1 the chi sequence; +2 the discard's highlight; +3 its commit, or
        // the win that comes on offer only after the highlight.
        long prompt = cycle.Observe(state, sets, table.Rivers.Skip(1).Sum(r => r.Length)) * 4;
        bool mine = BeginTurn(prompt);
        // A wrong discard seen this tick has switched autoplay off already.
        bool play = auto && Settings.Autoplay && now - entered >= Settling && mine;
        if (play) playedPrompt = prompt;
        turn = null;
        plan = null;
        target = default;
        if (prompt != shownPrompt || !EmjState.Playing(state)) Undecided(now);
        if (prompt != shownPrompt) { shownPrompt = prompt; promptSince = now; why = Reason.None; detail = 0; unclear = unsure = null; disabledSince = null; }
        if (!EmjState.Playing(state)) unclear = null;
        Hear(given, table, prompt, now);
        table = table with { WinPassed = prompt == passedWin };
        if (state is EmjState.Result or EmjState.HandEnd)
        {
            plan = new(Call.Next, -1, []);
            if (MayAct(prompt, now, play) && !Logged(reader.NextButton(addon), "next")) Stop(Reason.NotReady);
            return prompt;
        }

        // New deals (state 2) advance on their own. Never acknowledge one twice.
        if (state == EmjState.Deal) { reader.Reset(); declared = null; }
        if (chi is { } pick && table.Picker == true && !answers.ByHand(prompt))
        {
            if (MayAct(prompt + 1, now, play) && !Logged(reader.PickSequence(addon, pick.Low, pick.Offered), "chi pick")) Stop(Reason.Picker);
            return prompt;
        }
        if (state != EmjState.Others) chi = null;
        if (!EmjState.Playing(state))
        {
            declared = null;
            solver.Invalidate();
            search.Invalidate();
            look = null;
            return prompt;
        }
        var snapshot = Board.Read(table, out var reason, out int info, Settings.DoraMode);
        if (snapshot == null && reason == Reason.Waiting)
        {
            // An opponent's turn: nothing failed and nothing is handed over. The time to answer its discard starts with
            // the call list.
            unclear = null;
            Undecided(now);
            promptSince = now;
            clock = new();
            Note(Reason.None, 0, state, table);
            return prompt;
        }
        if (snapshot == null)
        {
            Note(reason, info, state, table);
            if (mine && Board.WinMayCome(table, reason))
            {
                AwaitWin(addon, prompt, now, play);
                // The check for a turn running out below is not reached from here.
                if (clock.Late(prompt, now)) Stop(reason, info);
                return prompt;
            }
            unclear ??= now;
            if (now - unclear >= 800 && mine) Stop(reason, info);
            return prompt;
        }
        unclear = null;
        if (mine) Note(Reason.None, 0, state, table);
        snapshot = snapshot.ResolveDora(Settings.DoraMode);
        // The badge can appear before the declaration discard. Only unlock this exact hand.
        if (declared is { } pending && snapshot.Options.Length == 0)
        {
            if (pending.Hand != snapshot.ActionKey()) { Stop(Reason.Declared); return prompt; }
            snapshot = snapshot with { DeclaredSlot = pending.Slot };
        }
        // The clock runs since the win was first waited for (AwaitWin).
        if (mine && EmjState.Own(state) && Placement.NoWin(snapshot, table, clock.Closing(prompt, now))) snapshot = snapshot with { NoWin = true };
        turn = snapshot;
        raise.Observe(prompt, state, table.Raised, now, table.Popup);
        // What the game shows raised on the own turn: it tells a hover, the drawn tile's own place and a real highlight apart.
        // The calls on offer and the timer tell how late the call list comes and whether a riichi starts the timer anew.
        if (mine && EmjState.Own(state) && (raises.First(prompt, (state, table.Raise, snapshot.Options.Length)) | (state == EmjState.Selecting && selects.First(prompt, true))))
            log.Information("Tenpai raise on the own turn: {Raise} (state {State}, read as {Raised}, {Calls} calls on offer, timer {Timer}, {Time} ms into the prompt)",
                table.Raise, state, string.Join("+", table.Raised), snapshot.Options.Length, reader.TimeLeft(addon, now)?.ToString() ?? "unread", now - promptSince);
        // A turn autoplay has not finished goes to the player while there is time to play it. A commit just sent may still land.
        if (play && clock.Late(prompt, now) && !steps.Landing(prompt, now)) { Stop(Reason.Stalled); return prompt; }
        // A tile Tenpai highlighted is the one it commits, whatever the plan would be for the table as it reads now: only a win
        // that comes on offer after all is taken instead.
        if (play && steps.Tile(prompt) is { } highlighted && !snapshot.Options.Contains(Call.Tsumo))
        {
            if (committing.Hand == snapshot.ActionKey()) plan = committing.Plan;
            target = Target.Read(Faces.HandNode(addon, highlighted.Number));
            Finish(addon, table, snapshot, highlighted, state, prompt, now);
            return prompt;
        }
        long key = snapshot.Key();
        plan = solver.Get(key, now, () => Placement.Choose(snapshot));
        if (plan == null)
        {
            if (solver.Expired && mine) Stop(Reason.Slow);
            return prompt;
        }
        if (plan.Action == Call.Manual)
        {
            look = null;
            if (mine && Board.WinMayCome(table, plan.Why))
            {
                (why, detail) = (plan.Why, 0);
                AwaitWin(addon, prompt, now, play);
                return prompt;
            }
            // Anything else gets a moment too: a reading can be wrong while the table is still changing.
            unsure ??= now;
            if (mine && now - unsure >= 800) Stop(plan.Why);
            return prompt;
        }
        unsure = null;
        var prior = plan;
        (plan, bool final) = Think(addon, snapshot, plan, key, prompt, now);
        if (final) Decided(addon, snapshot, prior, plan, prompt, now, play);
        else if (!decided.Told(prompt)) undecided = (snapshot, prior);
        if (final && plan.Action == Call.Pass && snapshot.Slots.Length % 3 == 2 && plan.Moves.Length > 0)
            follow = (prompt, new Candidate(Call.Discard, snapshot.Slots[plan.Moves[0].Index].Tile.Kind));
        var aim = Aiming.Of(plan.Action, snapshot.Options.Length);
        if (aim == Aim.Tile)
        {
            int number = snapshot.Slots[plan.Moves[0].Index].Number;
            target = Target.Read(Faces.HandNode(addon, number));
            NoteTarget(aim, number, prompt, now);
            if (!target.Valid) { if (mine && final) Stop(Reason.LostTile); return prompt; }
        }
        // A call, a win, a pass or the riichi itself is outlined on its line in the game's call list while it shows.
        else if (aim == Aim.Option)
        {
            target = EmjReader.OptionTarget(addon, plan.Option);
            NoteTarget(aim, plan.Option, prompt, now);
        }
        // While the look-ahead thinks, its leader is shown and outlined, but nothing is sent.
        if (!final) return prompt;
        // What the game has in the way stops the input without another word.
        if (Settings.Autoplay && mine && now - entered >= Settling && Blocked(addon) is { } gate) Wait(prompt, gate);
        if (plan.Action != Call.Discard)
        {
            // The player's own answer stands, whatever the list still shows. One the game did not take leaves the turn to them.
            if (answers.ByHand(prompt))
            {
                if (play) Wait(prompt, "the player has answered the call list");
                return prompt;
            }
            // On the own turn a tile the player took comes before a quad or a riichi as well, and before a win when they took it
            // with the win on offer. A quad discards none, and the drawn tile doesn't hold back the win it makes.
            if (play && EmjState.Own(state) &&
                Held(plan.Action == Call.Tsumo ? DiscardInput.Drawn(snapshot.Slots)
                    : plan.Action != Call.Kan && plan.Moves.Length > 0 ? snapshot.Slots[plan.Moves[0].Index] : null, prompt, win: plan.Action == Call.Tsumo)) return prompt;
            // After a highlight the gate takes no earlier stage: the win goes out in place of the commit.
            long stage = steps.Tile(prompt) == null ? prompt : prompt + 3;
            bool send = MayAct(stage, now, play, key);
            // A list still moving in can swallow the answer: when the same line can still be chosen a second later, and the player
            // has done nothing meanwhile, it is given once more.
            if (send || play && answers.Repeats(prompt, plan.Action, plan.Option) && reader.ActionReady(addon, snapshot, plan) && MayRepeat(stage, now))
            {
                // The window's answer tells nothing certain; a call the game did not take leaves the gate waiting, and the turn
                // goes to the player after its bound.
                if (!reader.ActionReady(addon, snapshot, plan)) { Stop(Reason.NotReady); return prompt; }
                if (Fire(addon, [11, plan.Option]) == null) { Stop(Reason.Refused); return prompt; }
                answers.Give(prompt, plan.Action, plan.Option);
                if (EmjState.Own(state)) raise.Restart();
                if (plan.Action == Call.Pass && snapshot.Options.Contains(Call.Tsumo)) passedWin = prompt;
                if (plan.Action == Call.Riichi)
                    declared = ((snapshot with { Options = [] }).ActionKey(), snapshot.Slots[plan.Moves[0].Index].Number);
                else if (plan.Action == Call.Chi) chi = (plan.Low, snapshot.Offered);
            }
            return prompt;
        }
        var slot = snapshot.Slots[plan.Moves[0].Index];
        if (!play || state == EmjState.Others) return prompt;
        if (!slot.Enabled)
        {
            // The game greys out the planned slot: give the reading a moment to catch up, then the turn is the player's.
            disabledSince ??= now;
            if (now - disabledSince >= 1500) Stop(Reason.NotReady, slot.Number);
            return prompt;
        }
        disabledSince = null;
        if (Held(slot, prompt)) return prompt;
        // While an earlier discard has not landed, a flickering state that starts a new prompt must not send it twice.
        if (landing.Pending) { Wait(prompt, "the last discard has not landed yet"); return prompt; }
        // A discard decided early, or taken over from the player, must not go out past a riichi or a quad about to be offered.
        if (DiscardInput.ListMayCome(state, snapshot.Options.Length, now - promptSince)) return prompt;
        // The player raised the planned tile already: only the commit is left.
        if (!DiscardInput.IsHighlighted(state, table.Raised, slot))
        {
            if (!MayAct(prompt + 2, now, true, key)) return prompt;
            // The window's answer tells nothing about the highlight: the next readings do.
            if (Fire(addon, DiscardInput.Highlight(slot)) == null) { Stop(Reason.Refused); return prompt; }
        }
        raise.Own(slot, snapshot.Slots);
        steps.Highlighted(prompt, slot, now);
        committing = (plan, snapshot.ActionKey());
        return prompt;
    }

    // The discard's second input, on a later reading than its highlight. One the game does not take leaves the gate waiting,
    // and the turn goes to the player after its bound.
    private unsafe void Finish(AtkUnitBase* addon, Reading table, Situation snapshot, Slot tile, int state, long prompt, long now)
    {
        var next = steps.Next(state, snapshot.Slots, now);
        // A commit the game ignored, and another tile taken since: what lands next is the player's own discard.
        if (next == Commit.Sent && raise.Blocked(tile)) landing.Cancel();
        if (next != Commit.Sent && Held(tile, prompt) || next == Commit.Wait) return;
        if (!MayAct(prompt + 3, now, true)) return;
        if (next == Commit.Unseen)
            log.Information("Tenpai commits a highlight the game has not shown (state {State}, raised: {Raise})", state, table.Raise);
        if (Fire(addon, DiscardInput.Commit(tile)) == null) { Stop(Reason.Refused); return; }
        steps.Committed(now);
        landingKind = tile.Tile.Kind;
        landing.Sent(landingKind, table.Rivers.Length > 0 ? table.Rivers[0].Length : 0, now);
    }

    // The drawn tile wins, but its call list isn't up yet. Nothing else is worth the turn, so there is no short bound: the wait
    // ends when the turn has to go to the player (TurnClock.Late), for which the clock must run. A list that then comes with
    // something unreadable gets its own moment.
    private unsafe void AwaitWin(AtkUnitBase* addon, long prompt, long now, bool play)
    {
        unclear = unsure = null;
        KeepTime(addon, prompt, now, calls: true);
        if (play) Wait(prompt, "the hand is complete or the game names a win, and none is on offer yet");
    }

    // The inputs the window took that Tenpai did not give: the player's, or the game's own. Logged as numbers, so one match shows
    // what the game sends when the player plays by hand.
    private void Hear((int Op, int Value)[] given, Reading table, long prompt, long now)
    {
        foreach (var (op, value) in given)
        {
            if (hears.First(prompt, (table.State, op, value)))
                log.Information("Tenpai heard an input that is not its own: {Op} {Value} (state {State}, {Time} ms into the prompt)",
                    op, value, table.State, now - promptSince);
            // The player passed the win themselves.
            if (op == 11 && table.Options.Contains(Call.Tsumo) && table.Options.ElementAtOrDefault(value) == Call.Pass) passedWin = prompt;
        }
        answers.Hear(prompt, given, table);
        raise.Hear(prompt, given.Select(g => new Heard(g.Op, table.Slots.Where(s => s.Tile.Kind >= 0 && s.Icon == g.Value).Select(s => s.Number).ToArray())), now);
    }

    // The player holds another tile up, or may be about to: nothing is sent now. Putting it down gives the turn back; one still
    // up when the time to play the turn is over leaves it to the player (TurnClock.Late).
    private bool Held(Slot? tile, long prompt, bool win = false)
    {
        bool taken = raise.Blocked(tile, win);
        // The gate's own bound must not run out while the player decides.
        if (taken || raise.Unsettled) Pause();
        if (taken)
        {
            (why, detail) = (Reason.Raised, raise.Choice);
            Wait(prompt, "the player holds another tile up");
            return true;
        }
        if (!raise.Unsettled) return false;
        Wait(prompt, "a raise moved to another tile, or was let go of only now; waiting to see what the player does");
        return true;
    }

    // The game log: what the table shows new, once it stands still. A hand's result is told when the game has shown all of it
    // (29), or at the score transfer when Next was pressed before that.
    private unsafe void Tell(AtkUnitBase* addon, Reading table, long now)
    {
        if (untold || cap.Reached || span.Phase != MatchPhase.Playing) return;
        try
        {
            if (table.State is EmjState.HandEnd or EmjState.Result) ended = reader.Result(addon) ?? ended;
            else if (table.State != EmjState.ScoreTransfer) ended = null;
        }
        catch (Exception e) { Untold(e); return; }
        var seen = table with { Look = (seat, slot) => EmjReader.Look(addon, seat, slot) };
        Story(() => story.Watch(seen, now, table.State == EmjState.HandEnd ? null : ended));
    }

    // Writes lines of the game log. One that fails must not cost the turn: it goes quiet for the match, and advice and
    // autoplay carry on. A match has a few hundred lines; one that keeps finding something new is cut.
    private readonly LineCap cap = new(3000);
    private bool untold;
    private void Story(Func<string[]> lines)
    {
        if (untold || cap.Reached) return;
        try
        {
            foreach (var line in cap.Take(lines())) game.Debug("{Line}", line);
        }
        catch (Exception e) { Untold(e); }
    }

    private void Untold(Exception e)
    {
        untold = true;
        log.Warning("Tenpai's game log stopped after an error ({Error})", e.GetType().Name);
    }

    // How a decision was made, once per prompt and again when the table changes it, at most three times.
    private unsafe void Decided(AtkUnitBase* addon, Situation snapshot, Decision prior, Decision choice, long prompt, long now, bool play)
    {
        undecided = null;
        int lead = choice.Moves.Length > 0 ? snapshot.Slots[choice.Moves[0].Index].Tile.Kind : -1;
        if (!decided.Changed(prompt, (choice.Action, lead, choice.Low))) return;
        var input = GameLog.Input(play, Settings.Autoplay, Manual, now - entered < Settling, Blocked(addon));
        Add(() => GameLog.Decision(snapshot, prior, choice, look, unlooked, now - promptSince, input));
    }

    // The turn ended (the player played it, or the game did) before the look-ahead had an answer: the engine's choice is told.
    private (Situation Turn, Decision Prior)? undecided;
    private void Undecided(long now)
    {
        if (undecided is not { } open) return;
        undecided = null;
        Add(() => GameLog.Decision(open.Turn, open.Prior, open.Prior, null, "the turn ended before the look-ahead did", now - promptSince, "not played by autoplay"));
    }

    private void Add(Func<string[]> lines) => Story(() => { story.Add(lines()); return []; });

    // A landing was told in this match.
    private bool landed;

    // Checks that the tile Tenpai discarded is the one that landed in the own river. A different tile switches autoplay
    // off: the slot numbers the input uses no longer match what is read.
    private void Land(Reading table, long now)
    {
        var result = landing.Observe(table.Rivers.Length > 0 ? table.Rivers[0] : [], now);
        if (result == Landing.Wrong)
        {
            log.Warning("Tenpai discarded tile kind {Seen} where it planned kind {Planned}; autoplay is off", landing.LastSeen, landingKind);
            Halt("Tenpai turned autoplay off: the tile it discarded wasn't the one it chose. Play on yourself; a bug report (/tenpai bugreport) helps fix it.",
                "Tenpai hat die Automatik ausgeschaltet: Der abgeworfene Stein war nicht der gewählte. Spiel selbst weiter; ein Fehlerbericht (/tenpai bugreport) hilft, es zu beheben.");
            HandOver();
        }
        else if (result == Landing.Landed && !landed)
        {
            landed = true;
            log.Information("Tenpai's discard (kind {Planned}) landed in the river", landingKind);
        }
        else if (result == Landing.Unseen) log.Information("Tenpai did not see its discard (kind {Planned}) land in the river", landingKind);
    }

    // Diagnostic for the outline: a target that stays undrawable for 300 ms is logged once per prompt with what it was for.
    private long targetNoted = -1, invalidPrompt = -1, invalidSince;
    private void NoteTarget(Aim aim, int index, long prompt, long now)
    {
        if (target.Valid) { invalidPrompt = -1; return; }
        if (invalidPrompt != prompt) { invalidPrompt = prompt; invalidSince = now; }
        if (targetNoted == prompt || now - invalidSince < 300) return;
        targetNoted = prompt;
        log.Information("Tenpai cannot outline the {Aim} {Index}: place {X:0},{Y:0}, size {W:0}x{H:0}",
            aim, index, target.Position.X, target.Position.Y, target.Size.X, target.Size.Y);
    }

    // A gate that kept autoplay from sending, logged once per prompt.
    private void Wait(long prompt, string gate)
    {
        if (waits.First(prompt, gate)) log.Information("Tenpai autoplay waits: {Gate}", gate);
    }

    // What stops an input from being handed to the window now, or null.
    private unsafe string? Blocked(AtkUnitBase* addon) =>
        !SceneClear() ? "a scene is running" : addon->NumBlockingAddons != 0 ? "another window blocks the table"
        : !addon->IsVisible || !addon->IsReady ? "the table is not ready" : addon->ShouldIgnoreInputs() ? "the table takes no input now" : null;

    // Hands one input to the window: what it answered, or null when it was not handed over at all.
    private unsafe bool? Fire(AtkUnitBase* addon, int[] input)
    {
        bool? answer = null;
        var blocked = Blocked(addon);
        if (blocked == null)
        {
            AtkValue* values = stackalloc AtkValue[2];
            values[0] = values[1] = default;
            for (int i = 0; i < 2; i++) values[i].SetInt(input[i]);
            answer = addon->FireCallback(2, values, true);
        }
        // Every input Tenpai gives is logged with the autoplay setting, so input can always be told from the game's own.
        log.Information("Tenpai input {Input}: {Result} (autoplay {Autoplay})", string.Join(" ", input),
            blocked ?? (answer == true ? "sent" : "sent, the window answered no"), Settings.Autoplay);
        return answer;
    }

    private bool Logged(bool clicked, string what)
    {
        log.Information("Tenpai clicked {What}: {Clicked} (autoplay {Autoplay})", what, clicked, Settings.Autoplay);
        return clicked;
    }

    private readonly TableUI.Logic.Spotlight spot = new();
    public override void Highlight() => target.Outline(spot, Settings.Animate);
}
