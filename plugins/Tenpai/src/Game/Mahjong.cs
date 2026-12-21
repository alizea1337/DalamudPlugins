using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;
using TableUI;
using TableUI.Logic;
using Tenpai.Logic;

namespace Tenpai.Game;

internal sealed partial class Mahjong(IGameGui gui, IDataManager data, ITextureProvider textures, Journal log, Journal game,
    RecordFile<MahjongMatch> records, IPlayerState player, IDutyState duty) : Table(gui, "Emj")
{
    private readonly EmjReader reader = new(data);
    private readonly Analysis<Decision> solver = new();
    // The discard sent this turn, until its tile is seen landing in the own river.
    private readonly DiscardCheck landing = new();
    private int landingKind = -1;
    private long? disabledSince;
    private long handedLogged = -1, playedPrompt = -1, pickedPrompt = -1;
    private Situation? turn;
    private Decision? plan;
    private Target target;
    private long? entered;
    private (long Hand, int Slot)? declared;
    private readonly PromptCycle cycle = new();
    // Tells the player raising a tile from the game's own raise; fed from every reading of a readable turn.
    private readonly RaiseWatch raise = new();
    // What kept autoplay from sending on its turn, logged once per prompt and gate.
    private (long Prompt, string Gate) waited;
    private ((long, string) Key, long Prompt, int Count) raiseLogged;
    private long? unclear;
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
    private long thinkPrompt = -1, deadline, budget;
    // The prompt on which the engine's choice was used because the look-ahead ran late: it stays for that prompt.
    private long fellBack = -1;
    private string? failureNoted;
    // Why the engine's choice stands without a look-ahead, for the game log; null when the look-ahead decided.
    private string? unlooked;
    // The game told line by line: every player's moves and how each own decision was made.
    private readonly GameLog story = new();
    private string? ended;
    private long promptSince;
    private (long Prompt, Call Action, int Kind, int Low, int Count) decided = (-1, default, -1, -1, 0);
    // A quiet ready hand chosen at the riichi prompt, carried past the Pass to its discard.
    private (long Prompt, Candidate Move)? follow;

    public override string Name => "Tenpai";
    public override Mode Mode => Modes.Tenpai;
    public override Dalamud.Game.Text.SeIconChar Mark => Dalamud.Game.Text.SeIconChar.BoxedLetterT;

    protected override void Clear()
    {
        turn = null;
        plan = null;
        target = default;
        entered = unclear = null;
        declared = null;
        chi = null;
        sets = 0;
        why = Reason.None;
        detail = 0;
        landing.Cancel();
        disabledSince = null;
        solver.Invalidate();
        reader.Reset();
        search.Invalidate();
        look = null;
        thinkPrompt = -1;
        fellBack = -1;
        follow = null;
    }

    // The look-ahead's budget at the start of a prompt, from a fresh reading of the turn timer. A reading too short for a
    // turn to open with counts as unread. The reading and the digits it came from are logged when they change.
    private string clockLogged = "";
    private unsafe long Budget(AtkUnitBase* addon, long now)
    {
        int? left = reader.TimeLeft(addon, now, fresh: true);
        if (reader.TakeClockLayout() is { } layout) log.Information("Tenpai turn timer nodes: {Layout}", layout);
        long budget = Clock.Opening(left, Settings.ThinkSeconds);
        var key = $"{left?.ToString() ?? "unread"} ({reader.ClockDigits})";
        if (key != clockLogged)
        {
            clockLogged = key;
            log.Information("Tenpai turn clock opens at {Clock} s, look-ahead budget {Budget} ms of the {Setting} s setting", key, budget, Settings.ThinkSeconds);
        }
        return budget;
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
        if (prompt != thinkPrompt)
        {
            thinkPrompt = prompt;
            budget = Budget(addon, now);
            deadline = now + budget;
        }
        // The timer can show after the prompt began: its reading only ever shortens the deadline.
        else if (budget > 0 && reader.TimeLeft(addon, now) is { } left)
            deadline = Math.Min(deadline, now + Clock.Budget(left, Settings.ThinkSeconds));
        if (budget < 300 || fellBack == prompt)
        {
            if (fellBack != prompt) unlooked = Settings.ThinkSeconds <= 0 ? "the look-ahead is off" : $"the turn clock left {budget} ms to look ahead";
            search.Invalidate();
            look = null;
            return (prior, true);
        }
        // Finding the candidates runs in the search too: a call prompt's options are costly to judge on the framework thread.
        long remaining = Math.Max(0, deadline - now);
        var current = search.Get(key, (token, progress) =>
            Lookahead.Think(snapshot, prior, new Limits(Budget: remaining, Threads: Threads), token, progress));
        if (now >= deadline) search.Finish();
        // Act the moment the budget ends: a search that has not answered a second later is dropped for the engine's
        // choice, which then stands for the rest of the prompt.
        if (search.Failure is { } failure && failure != failureNoted)
        {
            failureNoted = failure;
            log.Warning("Tenpai look-ahead failed ({Error}); the engine's choice stands", failure);
        }
        if (search.Failed || current?.Done != true && now >= deadline + 1000)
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
        long prompt = Play(addon, now, auto, out int state);
        // After a hand-over a tile in the river is the player's: it no longer tells whether Tenpai's input landed.
        if (Manual) landing.Cancel();
        // Every hand-over of a turn autoplay was playing is logged once per prompt with its reason (ids and numbers only).
        if (Manual && prompt == playedPrompt && prompt != handedLogged)
        {
            handedLogged = prompt;
            log.Information("Tenpai handed the turn to the player: {Reason} {Detail} (state {State})",
                why == Reason.None ? Reason.Stalled : why, detail, state);
        }
    }

    private unsafe long Play(AtkUnitBase* addon, long now, bool auto, out int state)
    {
        entered ??= now;
        state = EmjReader.State(addon);
        if (reader.Broken)
        {
            Track(addon, state, now);
            Refuse(Reason.GameData, 0);
            return -1;
        }
        if (state == 2) sets = 0;
        var table = reader.Gather(addon, state, now);
        Track(addon, state, now);
        // The reading takes seat 0 as the player's own (melds, river, riichi); a panel found elsewhere would play another seat's tiles.
        // For as long as it reads so: one reading while the panels slide in must not cost the whole match.
        if (own is int seat && seat != 0) { Refuse(Reason.OwnSeat, seat); return -1; }
        table = table with { Standing = Stand(addon, table, state) };
        risks = Faces.Risks(addon);
        Tell(addon, table, now);
        Land(table, now);
        sets = Math.Max(sets, table.Melds[0].Length);
        // Gate stages per prompt: +0 a call, a pass or Next; +1 the chi sequence or the riichi tile; +2 the discard.
        long prompt = cycle.Observe(state, sets) * 4;
        bool mine = BeginTurn(prompt);
        // A wrong discard seen this tick has switched autoplay off already.
        bool play = auto && Settings.Autoplay && now - entered >= 6000 && mine;
        if (play) playedPrompt = prompt;
        turn = null;
        plan = null;
        target = default;
        if (prompt != shownPrompt) { shownPrompt = prompt; promptSince = now; why = Reason.None; detail = 0; unclear = null; disabledSince = null; }
        if (state is not (6 or 15 or 28 or 30)) unclear = null;
        if (state is 29 or 32)
        {
            plan = new(Call.Next, -1, []);
            if (MayAct(prompt, now, play) && !Logged(reader.NextButton(addon), "next")) Stop(Reason.NotReady);
            return prompt;
        }

        // New deals (state 2) advance on their own. Never acknowledge one twice.
        if (state == 2) { reader.Reset(); declared = null; }
        if (chi is { } pick && table.Picker == true)
        {
            if (MayAct(prompt + 1, now, play) && !Logged(reader.PickSequence(addon, pick.Low, pick.Offered), "chi pick")) Stop(Reason.Picker);
            return prompt;
        }
        if (state != 15) chi = null;
        if (state is not (6 or 15 or 28 or 30))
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
            // An opponent's turn: nothing failed and nothing is handed over.
            unclear = null;
            Note(Reason.None, 0, state, table);
            return prompt;
        }
        if (snapshot == null)
        {
            Note(reason, info, state, table);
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
        turn = snapshot;
        raise.Observe(prompt, state, snapshot.Selected, now);
        // What the game shows raised on the own turn, on change and at most four times a prompt: it tells a hover, the drawn
        // tile's own place and a real highlight apart.
        if (mine && (prompt, table.Raise) != raiseLogged.Key && (raiseLogged.Prompt != prompt || raiseLogged.Count < 4))
        {
            raiseLogged = ((prompt, table.Raise), prompt, raiseLogged.Prompt == prompt ? raiseLogged.Count + 1 : 1);
            log.Information("Tenpai raise on the own turn: {Raise} (state {State}, read as {Selected})", table.Raise, state, snapshot.Selected);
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
            if (mine) Stop(plan.Why);
            return prompt;
        }
        (plan, bool final) = Think(addon, snapshot, plan, key, prompt, now);
        if (final) Decided(snapshot, plan, prompt, now, play);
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
        if (plan.Action != Call.Discard)
        {
            if (MayAct(prompt, now, play, key))
            {
                if (!reader.ActionReady(addon, snapshot, plan)) Stop(Reason.NotReady);
                else if (!Send(addon, 11, plan.Option)) Stop(Reason.Refused);
                else if (plan.Action == Call.Riichi)
                    declared = ((snapshot with { Options = [] }).ActionKey(), snapshot.Slots[plan.Moves[0].Index].Number);
                else if (plan.Action == Call.Chi) chi = (plan.Low, snapshot.Offered);
            }
            return prompt;
        }
        var slot = snapshot.Slots[plan.Moves[0].Index];
        if (!play || state == 15) return prompt;
        if (!slot.Enabled)
        {
            // The game greys out the planned slot: give the reading a moment to catch up, then the turn is the player's.
            disabledSince ??= now;
            if (now - disabledSince >= 1500) Stop(Reason.NotReady, slot.Number);
            return prompt;
        }
        disabledSince = null;
        if (raise.Blocked(slot)) { Stop(Reason.Raised, raise.Choice); return prompt; }
        if (raise.Unsettled) { Wait(prompt, $"a raise moved to slot {snapshot.Selected}; waiting to see if it stays"); return prompt; }
        // After Tenpai's own Riichi the game first takes the tile to declare with ([12, slot], 13 for the drawn tile, as
        // another plugin sends it), then the discard. If the pick already discarded, the state moves on and no discard follows.
        if (snapshot.DeclaredSlot >= 0 && pickedPrompt != prompt)
        {
            if (MayAct(prompt + 1, now, true, key))
            {
                if (Send(addon, [12, slot.Number])) pickedPrompt = prompt;
                else Stop(Reason.Refused);
            }
            return prompt;
        }
        // One input discards, as the window sends it for the player's own discard: no raise first. A discard the game
        // does not take leaves the gate waiting, and the turn goes to the player after its bound. While the last discard
        // has not landed, a flickering state that starts a new prompt must not send it twice.
        if (landing.Pending) { Wait(prompt, "the last discard has not landed yet"); return prompt; }
        if (MayAct(prompt + 2, now, true, key))
        {
            if (!Send(addon, DiscardInput.For(slot))) Stop(Reason.Refused);
            else
            {
                landingKind = slot.Tile.Kind;
                landing.Sent(landingKind, table.Rivers.Length > 0 ? table.Rivers[0].Length : 0, now);
            }
        }
        return prompt;
    }

    // The game log: what the table shows new, once it stands still. A hand's result is told when the game has shown all of it
    // (29), or at the score transfer when Next was pressed before that.
    private unsafe void Tell(AtkUnitBase* addon, Reading table, long now)
    {
        if (untold || span.Phase != MatchPhase.Playing) return;
        try
        {
            if (table.State is 32 or 29) ended = reader.Result(addon) ?? ended;
            else if (table.State != ScoreTransfer) ended = null;
            foreach (var line in story.Watch(table, now, table.State == 32 ? null : ended)) game.Debug("{Line}", line);
        }
        catch (Exception e) { Untold(e); }
    }

    // A log that fails must not cost the turn: it goes quiet, and advice and autoplay carry on.
    private bool untold;
    private void Untold(Exception e)
    {
        untold = true;
        log.Warning("Tenpai's game log stopped after an error ({Error})", e.GetType().Name);
    }

    // How a decision was made, once per prompt and again when the table changes it, at most three times.
    private void Decided(Situation snapshot, Decision choice, long prompt, long now, bool play)
    {
        if (untold) return;
        int lead = choice.Moves.Length > 0 ? snapshot.Slots[choice.Moves[0].Index].Tile.Kind : -1;
        bool again = decided.Prompt == prompt;
        if (again && (decided.Count >= 3 || (decided.Action, decided.Kind, decided.Low) == (choice.Action, lead, choice.Low))) return;
        decided = (prompt, choice.Action, lead, choice.Low, again ? decided.Count + 1 : 1);
        try
        {
            story.Add(GameLog.Decision(snapshot, choice, look, unlooked, now - promptSince,
                play ? "autoplay on" : Settings.Autoplay ? "autoplay on, the turn is the player's" : "autoplay off"));
        }
        catch (Exception e) { Untold(e); }
    }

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

    private unsafe bool Send(AtkUnitBase* addon, int code, int argument) => Send(addon, [code, argument]);

    // Inputs the window sends together, in one tick and in order; the first one refused stops the rest.
    private unsafe bool Send(AtkUnitBase* addon, int[][] inputs)
    {
        foreach (var input in inputs)
            if (!Send(addon, input)) return false;
        return true;
    }

    // A gate that kept autoplay from sending this prompt, logged once per prompt and gate.
    private void Wait(long prompt, string gate)
    {
        if (waited == (prompt, gate)) return;
        waited = (prompt, gate);
        log.Information("Tenpai autoplay waits: {Gate}", gate);
    }

    private unsafe bool Send(AtkUnitBase* addon, int[] input)
    {
        AtkValue* values = stackalloc AtkValue[2];
        values[0] = values[1] = default;
        bool sent = input.Length is 1 or 2 && SceneClear() && addon->NumBlockingAddons == 0 && addon->IsVisible && addon->IsReady;
        if (sent)
        {
            for (int i = 0; i < input.Length; i++) values[i].SetInt(input[i]);
            sent = addon->FireCallback((uint)input.Length, values, true);
        }
        // Every input Tenpai gives is logged with the autoplay setting, so input can always be told from the game's own.
        log.Information("Tenpai input {Input} {Result} (autoplay {Autoplay})", string.Join(" ", input), sent ? "sent" : "refused", Settings.Autoplay);
        return sent;
    }

    private bool Logged(bool clicked, string what)
    {
        log.Information("Tenpai clicked {What}: {Clicked} (autoplay {Autoplay})", what, clicked, Settings.Autoplay);
        return clicked;
    }

    private readonly TableUI.Logic.Spotlight spot = new();
    public override void Highlight() => target.Outline(spot, Settings.Animate);
}
