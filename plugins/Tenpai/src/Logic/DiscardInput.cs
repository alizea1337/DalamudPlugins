namespace Tenpai.Logic;

/// <summary>
/// The inputs that discard a tile, the ones the Mahjong window sends when the player discards (captured from manual play by
/// another plugin's authors): [15, face] highlights the tile, which moves the turn from 6 to 30, then [7, slot] commits it.
/// The drawn tile is slot 13.
/// </summary>
internal static class DiscardInput
{
    public const int DrawnSlot = 13;

    /// <summary>The drawn tile, or null while the hand has none.</summary>
    public static Slot? Drawn(IEnumerable<Slot> hand) => hand.Where(s => s.Number == DrawnSlot).Select(s => (Slot?)s).FirstOrDefault();

    public static int[] Highlight(Slot tile) => [15, tile.Icon];
    public static int[] Commit(Slot tile) => [7, tile.Number];

    /// <summary>
    /// The call list (a riichi, a quad) can come a moment after the drawn tile, <paramref name="since"/> milliseconds into the
    /// turn: until it has had that time, no discard goes out past it. After a call there is none to wait for.
    /// </summary>
    public static bool ListMayCome(int state, int options, long since) =>
        options == 0 && state != EmjState.AfterCall && since < 800;

    /// <summary>The tile is highlighted already (the player took it): highlighting it again could lower it.</summary>
    public static bool IsHighlighted(int state, int[] raised, Slot tile) => state == EmjState.Selecting && raised.Contains(tile.Number);
}

internal enum Commit { Wait, Send, Unseen, Sent }

/// <summary>
/// A discard's two inputs on separate readings: the highlight first, then the commit once the game shows it took the
/// highlight. The tile highlighted is the one committed, even when the plan changes in between.
/// </summary>
internal sealed class DiscardSteps
{
    /// <summary>
    /// How long the commit waits for the game to show the highlight. The commit names its tile by itself, so after this it is
    /// sent anyway: one the game ignores leaves the tile where it is, and the turn goes to the player.
    /// </summary>
    public const long Acknowledge = 600;
    private (long Prompt, Slot Tile, long At)? taken;
    private long? sent;

    /// <summary>The tile highlighted in this prompt, or null.</summary>
    public Slot? Tile(long prompt) => taken is { } t && t.Prompt == prompt ? t.Tile : null;

    public void Highlighted(long prompt, Slot tile, long now) => (taken, sent) = ((prompt, tile, now), null);

    public void Committed(long now) => sent = now;

    /// <summary>The commit went out a moment ago: its tile may be on its way to the river.</summary>
    public bool Landing(long prompt, long now) => Tile(prompt) != null && now - sent < 1000;

    public void Clear() => taken = null;

    /// <summary>What a later reading of the table means for the commit; never one while the slot shows another tile.</summary>
    public Commit Next(int state, IEnumerable<Slot> hand, long now)
    {
        if (sent != null || taken is not { } t) return Commit.Sent;
        if (!hand.Any(s => s.Number == t.Tile.Number && s.Icon == t.Tile.Icon)) return Commit.Wait;
        if (state == EmjState.Selecting) return Commit.Send;
        return now - t.At >= Acknowledge ? Commit.Unseen : Commit.Wait;
    }
}

/// <summary>One input the window took that Tenpai did not give: its number, and the hand slots showing the face it names.</summary>
internal readonly record struct Heard(int Op, int[] Slots)
{
    /// <summary>What the window takes from the player: a tile discarded, a call answered, a call's variant, a tile taken.</summary>
    public const int Discards = 7, Answers = 11, Variant = 12, Takes = 15;

    /// <summary>The player's doing; the window sends others by itself.</summary>
    public static bool IsPlayers(int op) => op is Discards or Answers or Variant or Takes;
}

/// <summary>
/// Tells the player choosing a tile from the game's own raise and from Tenpai's, by two witnesses. A tile taken goes through the
/// window as an input that names its face: one that Tenpai didn't give is a choice at once, for as long as the game doesn't
/// show it put down. What the table shows counts beside it, heard or not. The game can show a tile raised from the
/// start of the turn (the drawn tile, or the one under a resting cursor), so the raise the prompt first shows is no choice
/// until the game goes on to its selecting state without Tenpai's doing. Nor is what is up as the call list comes, which can
/// take the game on by itself. A raise that moves to another tile is one once it stays there for <see cref="Hold"/>, or never
/// comes to rest for <see cref="Restless"/>. Autoplay then leaves the turn to the player unless that tile is the one it
/// planned; a tile the player puts down again gives the turn back.
/// </summary>
internal sealed class RaiseWatch
{
    public const long Hold = 300, Restless = 2000;
    /// <summary>
    /// How long a tile the player let go of, or any input of theirs, keeps the turn: a tile just discarded comes down before the
    /// table shows it.
    /// </summary>
    public const long Release = 1000;
    // The game may go on to selecting by itself as a turn opens; later than this only an input does it.
    private const long Opening = 1000;
    // No turn's time is up before ten seconds: one that ended well before that was played, whether that was heard or not.
    private const long Whole = 8000;
    // opened starts anew with the call list and Tenpai's answers; began is the turn's real start.
    private long prompt = long.MinValue, opened, last;
    private (long Prompt, long At) began = (long.MinValue, 0);
    private int[] first = [];
    private int firstState;
    private long? selecting, moving, released, listed, answered, highlighted;
    private bool restarted, deaf;
    // lifts: the highlight Tenpai gave after a call (called) took the game on to selecting. The player's, the same input, does
    // so too, and a tile raised before that is only hovered.
    private bool afterCall, called, lifts;
    private (int Selected, long Since)? moved;
    // The slots Tenpai's own input can raise: its tile and those with the same face.
    private int[]? own;
    private int[] up = [];
    // The tile the player's input took: every slot with its face, as the input doesn't tell them apart. early: it came as the
    // turn opened, and nothing else of the player's since. selected: the game has been selecting with it.
    // Up: it was up already on the reading before; the drawn tile, which is up by itself, only
    // with nothing up beside it but Tenpai's own tile.
    private (int[] Slots, long At, bool Up)? picked;
    private bool? early;
    private bool selected;
    private long? input;
    // The game takes the tile under a cursor by itself as a turn opens: such early ones say nothing.
    private bool resting;
    // One stood untouched for Whole in this own turn (null while it is no own turn), and in the own turn before it.
    private bool? stood;
    private bool stoodBefore;

    /// <summary>The slot the player took, -2 for a raise that doesn't come to rest, or -1 while there is none.</summary>
    public int Choice => Judged != -1 || picked is not { } p ? Judged : p.Slots.Where(up.Contains).Append(p.Slots[0]).First();

    // By what the table shows alone.
    private int Judged => moved is not { } m ? -1 : last - m.Since >= Hold ? m.Selected : last - moving >= Restless ? -2 : -1;

    /// <summary>One reading of the slots the game shows raised in game state <paramref name="state"/> during <paramref name="prompt"/>.</summary>
    /// <param name="list">The call list is on screen.</param>
    /// <param name="deaf">The window's inputs can't be heard: what the table shows is all there is.</param>
    public void Observe(long prompt, int state, int[] raised, long now, bool list = false, bool deaf = false)
    {
        Turn(prompt, now);
        if (EmjState.Own(state)) stood ??= false;
        last = now;
        up = raised;
        this.deaf = deaf;
        afterCall = state == EmjState.AfterCall;
        bool anew = prompt != this.prompt || restarted;
        if (prompt != this.prompt) (listed, answered, highlighted, called) = (null, null, null, false);
        // Once in a prompt: a list that can't be read for a moment is no new one.
        bool comes = list && listed == null;
        if (comes) listed = now;
        if (anew) (own, released) = (null, null);
        // A tile taken before the list stays taken. The turn's own tile gone on to selecting only now is the list's doing.
        if (anew || comes && (moved == null || Judged == -1 && raised.All(first.Contains)))
        {
            (this.prompt, opened, first, firstState) = (prompt, now, raised, restarted || comes && !deaf ? EmjState.Selecting : state);
            restarted = false;
            selecting = moving = null;
            moved = null;
        }
        // The drawn tile can lift a reading later than the turn's first one; before any tile is highlighted that is the game's doing.
        if (state == EmjState.OwnTurn && raised.Contains(DiscardInput.DrawnSlot) && !first.Contains(DiscardInput.DrawnSlot))
            first = [.. first, DiscardInput.DrawnSlot];
        // Counted anew each time the game goes on to it: a tile let go of and taken again later is an input.
        selecting = state == EmjState.Selecting ? selecting ?? now : null;
        lifts |= called && state == EmjState.Selecting;
        Keep(state, raised, now);
        int taken = Taken(state, raised);
        if (taken == -1)
        {
            if (Judged != -1) released = now;
            moved = null;
            moving = null;
            return;
        }
        moving ??= now;
        if (moved?.Selected != taken) moved = (taken, now);
    }

    /// <summary>For the bug report: what the match has shown about how the game takes a tile.</summary>
    public string Habits => $"a resting cursor takes a tile {(resting ? "by itself" : "not seen")}, a tile taken after a call goes on to selecting {(lifts ? "yes" : "not seen")}";

    /// <summary>The inputs the window took from the player since the last time, in the prompt that is on now.</summary>
    public void Hear(long prompt, IEnumerable<Heard> inputs, long now)
    {
        foreach (var heard in inputs)
        {
            if (!Heard.IsPlayers(heard.Op)) continue;
            input = now;
            if (heard.Op != Heard.Takes) { early = false; continue; }
            Turn(prompt, now);
            if (heard.Slots.Length == 0) continue;
            // Taken again, the tile may be put down: that the game was selecting with it still counts.
            selected = selected && picked is { } p && p.Slots.SequenceEqual(heard.Slots);
            (picked, early) = ((heard.Slots, now, heard.Slots.Any(s => up.Contains(s) && (s != DiscardInput.DrawnSlot || up.All(u => u == s || own?.Contains(u) == true)))), null);
        }
        // Only now: a discard heard with the next turn already on is about the last one.
        Turn(prompt, now);
    }

    // Another turn is on: a tile taken in the last one as it opened, with nothing done about it until its time was up, was only
    // the cursor resting there. So was one left alone for long in two own turns running, even if the player then played them:
    // they may only have taken over a turn that was held back for it. Once can be a player thinking.
    private void Turn(long prompt, long now)
    {
        if (prompt == began.Prompt) return;
        resting |= picked != null && early == true && own == null && last - began.At >= Whole || stood == true && stoodBefore;
        stoodBefore = stood ?? stoodBefore;
        (picked, stood) = (null, null);
        began = (prompt, now);
    }

    // It stands until the game goes back from selecting, or no longer shows it up; one never shown at all for no longer than Restless.
    // The drawn tile is up by itself.
    private void Keep(int state, int[] raised, long now)
    {
        if (picked is not { } p) return;
        if (early == null)
        {
            early = p.At - began.At < Opening;
            if (resting && early == true) { picked = null; return; }
            if (p.Up && Itself(p.At))
            {
                // It may have gone up only after the turn's first reading: staying up says nothing either.
                first = [.. first, .. p.Slots];
                picked = null;
                return;
            }
        }
        if (stood == false && early == true && own == null && now - p.At >= Whole) stood = true;
        selected |= state == EmjState.Selecting;
        if (state == EmjState.Selecting || !selected && (now - p.At < Restless || raised.Any(s => s != DiscardInput.DrawnSlot && p.Slots.Contains(s)))) return;
        picked = null;
        released = now;
    }

    // With the call list, after Tenpai's answer to it and with Tenpai's own highlight, the game can go on to selecting by itself too,
    // and take a tile that was up already. Nobody answers within Hold; a cursor known to rest there gets as long after Tenpai's answer
    // as when a turn opens, and only for one does a take with the list or the highlight say nothing.
    private bool Itself(long at) => at - answered < (resting ? Opening : Hold)
        || resting && (at - listed is >= 0 and < Hold || at - highlighted is >= 0 and < Hold);

    // The raised slot that is the player's doing: -1 none, -2 more than one.
    private int Taken(int state, int[] raised)
    {
        if (raised.Length == 0 || state != EmjState.Selecting && (state != EmjState.AfterCall || lifts)) return -1;
        // The tile the turn opened with can stay up beside the one taken, and so can Tenpai's own.
        var others = raised.Where(s => !first.Contains(s) && own?.Contains(s) != true).ToArray();
        if (others.Length > 0) return others.Length == 1 ? others[0] : -2;
        // The drawn tile up alone after Tenpai's own input stays unread: the game may have lowered Tenpai's tile by itself, and
        // taking that for a pick would hold back every discard.
        // Where the inputs can't be heard, a tile taken with the list up shows here alone, and nobody takes one within Hold.
        long byItself = deaf && opened == listed && selecting - began.At >= Opening ? Hold : Opening;
        bool chosen = own == null && state == EmjState.Selecting && firstState != EmjState.Selecting && selecting - opened >= byItself;
        return !chosen ? -1 : raised.Length == 1 ? raised[0] : -2;
    }

    /// <summary>
    /// Tenpai has answered the turn's call list (a riichi, a pass): the game may go on to its tile selection by itself, so
    /// what it shows next is what the rest of the turn opens with.
    /// </summary>
    public void Restart() => (restarted, answered) = (true, last);

    /// <summary>Tenpai is about to raise <paramref name="tile"/> itself; the same face elsewhere in the hand may be shown instead.</summary>
    /// <param name="sent">Its highlight went out; false where the tile was up already.</param>
    public void Own(Slot tile, IEnumerable<Slot> hand, bool sent = true)
    {
        called |= afterCall;
        if (sent) highlighted = last;
        own = hand.Where(s => s.Icon == tile.Icon).Select(s => s.Number).Append(tile.Number).ToArray();
        moved = null;
        moving = null;
    }

    /// <summary>
    /// The slot to discard for the planned <paramref name="tile"/>: its twin when the player's input took that one, which the
    /// game then shows up in its place. Asking for the face again could lower it.
    /// </summary>
    public Slot Twin(Slot tile, IEnumerable<Slot> hand) =>
        selecting == null || up.Contains(tile.Number) || picked is not { } p || !p.Slots.Contains(tile.Number) ? tile
            : hand.Where(s => s.Icon == tile.Icon && up.Contains(s.Number)).FirstOrDefault(tile);

    /// <summary>The player has chosen a tile other than the planned one, or any tile when none is planned (a win, a quad).</summary>
    /// <param name="win">
    /// A win on offer: only a tile taken after its list came up answers it, and nobody does that within <see cref="Hold"/>. For one
    /// taken as the turn opened, which the game may have done by itself, what the table shows decides alone.
    /// </param>
    public bool Blocked(Slot? tile, bool win = false)
    {
        // A twin of the planned tile is as good.
        int[] planned = tile is not { } t ? [] : picked is { } twins && twins.Slots.Contains(t.Number) ? twins.Slots : [t.Number];
        bool Against(int slot, long since) => !planned.Contains(slot) && !(win && since - listed < Hold);
        return picked is { } p && !(win && early == true) && Against(p.Slots[0], p.At) || Judged != -1 && moved is { } m && Against(Judged, m.Since);
    }

    /// <summary>The player did something only now, or a raise is not yet held long enough to tell: wait before sending.</summary>
    public bool Unsettled => last - input < Release || moved != null && Judged == -1 || moved == null && picked == null && last - released < Release;
}

internal enum Landing { None, Waiting, Landed, Wrong, Unseen }

/// <summary>
/// Confirms a discard by the tile that lands in the own river: the planned kind is a landing; another kind, seen the same
/// on two readings apart (a reused slot can show an old face for a frame), is a wrong discard. A river that shrinks (a new
/// deal), jumps by more than one tile, or does not grow within five seconds leaves it unseen. Each discard gives one answer.
/// </summary>
internal sealed class DiscardCheck
{
    private const long Bound = 5000, Confirm = 150;
    private (int Kind, int Slots, long At)? sent;
    private (int Face, long At)? odd;

    /// <summary>The kind that landed instead of the planned one, for the log.</summary>
    public int LastSeen { get; private set; } = -1;

    /// <summary>A discard was sent and its tile has not been judged yet.</summary>
    public bool Pending => sent != null;

    public void Sent(int kind, int riverSlots, long now) { sent = (kind, riverSlots, now); odd = null; }

    public void Cancel() { sent = null; odd = null; }

    /// <summary><paramref name="river"/>: the own river's visible slots in order, each with the kinds drawn on it.</summary>
    public Landing Observe(IReadOnlyList<int[]> river, long now)
    {
        if (sent is not { } s) return Landing.None;
        if (river.Count == s.Slots + 1)
        {
            var faces = river[s.Slots];
            // A claimed discard leaves its slot without a face: nothing to compare, and nothing wrong seen.
            if (faces.Length == 0 || faces[0] == s.Kind) { Cancel(); return Landing.Landed; }
            if (odd is not { } o || o.Face != faces[0]) odd = (faces[0], now);
            else if (now - o.At >= Confirm)
            {
                LastSeen = faces[0];
                Cancel();
                return Landing.Wrong;
            }
        }
        else if (river.Count != s.Slots) { Cancel(); return Landing.Unseen; }
        if (now - s.At >= Bound) { Cancel(); return Landing.Unseen; }
        return Landing.Waiting;
    }
}

internal enum Aim { None, Tile, Option }

internal static class Aiming
{
    /// <summary>
    /// What the outline marks for a plan: a call, a win, a pass and a riichi are pressed on their line in the game's call
    /// list while it shows; a discard, and the riichi's tile once the list is gone, on the hand.
    /// </summary>
    public static Aim Of(Call action, int options) => action switch
    {
        Call.Discard => Aim.Tile,
        Call.Riichi => options > 0 ? Aim.Option : Aim.Tile,
        _ => options > 0 ? Aim.Option : Aim.None,
    };
}
