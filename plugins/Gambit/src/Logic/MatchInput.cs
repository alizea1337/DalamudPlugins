namespace Gambit.Logic;

internal static class MatchInput
{
    // The addon's horizontal side names are reversed relative to TripleTriadCardResident.
    public static Card Face(int up, int right, int down, int left, int type) => new(up, left, down, right, type);

    public static uint? Placement(int slot, int cell) => slot is >= 0 and < 5 && cell is >= 0 and < 9
        ? (uint)(slot << 16 | cell) : null;

    public static int? Forced(bool[] enabled) => enabled.Count(on => on) == 1 ? Array.IndexOf(enabled, true) : null;
}

internal enum Placed { None, Waiting, Landed, Wrong, Missing, Unseen }

/// <summary>
/// Confirms a placement by the card that lands in the planned cell: the planned face is a landing; another face, seen the
/// same on two readings apart (a reused node can show an old face for a frame), is a wrong placement, and so is a cell still
/// empty after five seconds (Missing). A board that holds fewer cards than at the send (a new round) leaves it unseen.
/// Only the face is compared: the owner can flip before the next reading. Each placement gives one answer.
/// </summary>
internal sealed class PlacementCheck
{
    private const long Bound = 5000, Confirm = 150;
    private (int Cell, Card Face, int Played, long At)? sent;
    private (Card Face, long At)? odd;

    /// <summary>The face that landed instead of the planned one, for the log.</summary>
    public Card LastSeen { get; private set; }

    /// <summary>A placement was sent and its card has not been judged yet.</summary>
    public bool Pending => sent != null;

    /// <summary>The cell to watch while <see cref="Pending"/>.</summary>
    public int Cell => sent?.Cell ?? -1;

    public void Sent(int cell, Card face, int played, long now) { sent = (cell, face, played, now); odd = null; }

    public void Cancel() { sent = null; odd = null; }

    /// <param name="shown">The card in the planned cell, default when the cell is empty.</param>
    /// <param name="played">The cards on the board.</param>
    public Placed Observe(Card shown, int played, long now)
    {
        if (sent is not { } s) return Placed.None;
        if (played < s.Played) { Cancel(); return Placed.Unseen; }
        if (!shown.Empty)
        {
            if (shown == s.Face) { Cancel(); return Placed.Landed; }
            if (odd is not { } o || o.Face != shown) odd = (shown, now);
            else if (now - o.At >= Confirm) return Judged(Placed.Wrong, shown);
        }
        if (now - s.At < Bound) return Placed.Waiting;
        return shown.Empty ? Judged(Placed.Missing, default) : Judged(Placed.Wrong, shown);
    }

    private Placed Judged(Placed result, Card seen)
    {
        LastSeen = seen;
        Cancel();
        return result;
    }
}
