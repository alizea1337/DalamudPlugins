namespace Tenpai.Logic;

/// <summary>
/// The inputs that discard a tile, the ones the Mahjong window sends when the player discards (captured from manual play by
/// another plugin's authors): [15, face] highlights the tile, which moves the turn from 6 to 30, then [7, slot] commits it.
/// The drawn tile is slot 13.
/// </summary>
internal static class DiscardInput
{
    public const int DrawnSlot = 13;
    /// <summary>The game's state while a tile is highlighted for discarding.</summary>
    public const int Selecting = 30;

    public static int[][] For(Slot tile) => [[15, tile.Icon], [7, tile.Number]];

    /// <summary>Another tile, or more than one, is raised: the player is choosing, so the turn is theirs.</summary>
    public static bool Blocked(int selected, Slot tile) => selected != -1 && selected != tile.Number;
}

/// <summary>
/// Tells the player choosing a tile from the game's own raise. The game can show a tile raised from the start of the
/// turn (the drawn tile, or the one under a resting cursor), so the raise the prompt first shows is never a choice; only
/// a raise that moves to another tile and stays there for <see cref="Hold"/> while the game is in its selecting state
/// (<see cref="DiscardInput.Selecting"/>, which a highlight moves it to) is. Autoplay then leaves the turn to the player
/// unless that tile is the one it planned.
/// </summary>
internal sealed class RaiseWatch
{
    public const long Hold = 300;
    private long prompt = long.MinValue;
    private int first = -1;
    private (int Selected, long Since)? moved;
    private long last;

    /// <summary>The raise the player moved to and held, or -1 while there is none.</summary>
    public int Choice => moved is { } m && last - m.Since >= Hold ? m.Selected : -1;

    /// <summary>One reading of the raised slot (-1 none, -2 more than one) in game state <paramref name="state"/> during <paramref name="prompt"/>.</summary>
    public void Observe(long prompt, int state, int selected, long now)
    {
        last = now;
        if (prompt != this.prompt)
        {
            this.prompt = prompt;
            first = selected;
            moved = null;
            return;
        }
        if (state != DiscardInput.Selecting || selected == -1 || selected == first) moved = null;
        else if (moved is not { } m || m.Selected != selected) moved = (selected, now);
    }

    public bool Blocked(Slot tile) => Choice != -1 && DiscardInput.Blocked(Choice, tile);

    /// <summary>A raise has moved to another tile and is not yet held long enough to tell: wait before sending.</summary>
    public bool Unsettled => moved != null && Choice == -1;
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
