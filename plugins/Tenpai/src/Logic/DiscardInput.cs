namespace Tenpai.Logic;

/// <summary>
/// The one input that discards a tile, the same the Mahjong window sends when the player discards: [7, slot] for a slot
/// of the hand, [8] (the game's own move when the turn runs out) for the drawn tile.
/// </summary>
internal static class DiscardInput
{
    public const int DrawnSlot = 13;

    public static int[] For(Slot tile) => tile.Number == DrawnSlot ? [8] : [7, tile.Number];

    /// <summary>Another tile, or more than one, is raised: the player is choosing, so the turn is theirs.</summary>
    public static bool Blocked(int selected, Slot tile) => selected != -1 && selected != tile.Number;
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
