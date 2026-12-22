namespace Tenpai.Logic;

/// <summary>Why Tenpai could not read the table or chose not to act. Shown in the window and logged once per change.</summary>
internal enum Reason
{
    None,
    Picker,
    NoHand,
    HandTile,
    HandCount,
    HandCopies,
    OwnMeld,
    NoOptions,
    UnknownOption,
    OddOptions,
    Complete,
    NoMove,
    Slow,
    LostTile,
    Raised,
    Declared,
    NotReady,
    Refused,
    Stalled,
    /// <summary>Not a failure: an opponent's turn (state 15 without the call list). Nothing to read or do.</summary>
    Waiting,
    /// <summary>The call names in the game's data are missing or repeated: no advice and no input until an update.</summary>
    GameData,
    /// <summary>The player's own panel is not the first seat the reading assumes: no advice and no input while it reads so.</summary>
    OwnSeat,
}

/// <summary>Facts copied from the Emj addon on the framework thread. Nothing here points into game memory.</summary>
internal sealed record Reading
{
    public int State { get; init; }
    /// <summary>True when a chi or kan variant picker is on screen; null when the node is missing.</summary>
    public bool? Picker { get; init; }
    /// <summary>The call list is on screen.</summary>
    public bool Popup { get; init; }
    /// <summary>Visible hand slots in screen order; an icon that does not decode is kept so its slot can be named.</summary>
    public Slot[] Slots { get; init; } = [];
    public Call[] Options { get; init; } = [];
    /// <summary>The lines read off the list on screen, before the window's own names stand in for any that can't be (<see cref="Board.OnOffer"/>).</summary>
    public Call[] Listed { get; init; } = [];
    /// <summary>Seat, then river slot, then the tiles decoded under that slot.</summary>
    public int[][][] Rivers { get; init; } = [[], [], [], []];
    /// <summary>Seat, then called set, then its visible tiles.</summary>
    public int[][][] Melds { get; init; } = [[], [], [], []];
    public bool[] Riichi { get; init; } = new bool[4];
    /// <summary>Where each seat's riichi was declared and the tiles let by since, from <see cref="Declarations"/>.</summary>
    public Declared[] Declared { get; init; } = [Logic.Declared.Unknown, Logic.Declared.Unknown, Logic.Declared.Unknown, Logic.Declared.Unknown];
    public int[] Dora { get; init; } = [];
    public int Offered { get; init; } = -1;
    public int[] Raised { get; init; } = [];
    /// <summary>How the raised slots show it (checked, or lifted by so many pixels), for the log; numbers only.</summary>
    public string Raise { get; init; } = "";
    /// <summary>0..3 from East, read from the game's own words for the winds; -1 when unread (no wind yaku, not dealer).</summary>
    public int SeatWind { get; init; } = -1;
    public int RoundWind { get; init; }
    /// <summary>Where the match stands, built by the game side from the panels; null when not known.</summary>
    public Standing? Standing { get; init; }
    /// <summary>The four scores last read whole, own seat first, for the game log: also known where the standing is not, after a match joined under way.</summary>
    public int[]? Scores { get; init; }
    /// <summary>
    /// How a seat's river tile is drawn besides its face, by seat and slot, for the game log: the game darkens one thrown right
    /// after it was drawn. Read when asked, so only good in the tick of this reading.
    /// </summary>
    public Func<int, int, string>? Look { get; init; }
    /// <summary>The win this turn offered was passed: its label can stay in the values, and the game asks for a discard.</summary>
    public bool WinPassed { get; init; }
    /// <summary>This turn's call list was read whole and offers no win (<see cref="CallAnswers.Winless"/>).</summary>
    public bool Winless { get; init; }
    /// <summary>The own turn that is on began with a call (28), so no tile was drawn for it: also once one is raised (30).</summary>
    public bool AfterCall { get; init; }
}

/// <summary>
/// Turns a raw reading into a <see cref="Situation"/>, or names the first thing that does not add up.
/// Only the player's own tiles must be exact; opponents' tiles only feed the counts of unseen copies.
/// </summary>
internal static class Board
{
    /// <param name="doraMode">What the bonus faces show, as <see cref="Tile.Bonus"/>: the opponents' called bonus tiles count by it.</param>
    public static Situation? Read(Reading table, out Reason reason, out int detail, int doraMode = 1)
    {
        detail = 0;
        reason = Reason.None;
        if (table.Picker == true) return Fail(Reason.Picker, out reason);
        if (table.Slots.Length == 0) return Fail(Reason.NoHand, out reason);
        // State 15 is also every opponent's turn. Only the call list on screen makes it the player's prompt.
        if (table.State == EmjState.Others && !table.Popup) return Fail(Reason.Waiting, out reason);

        // Labels stay in the addon's values after a prompt closes. They only count while a prompt is up.
        var options = table.State != EmjState.AfterCall && table.Popup ? table.Options : [];
        if (table.Popup && options.Length == 0) return Fail(Reason.NoOptions, out reason);
        // A win named in the values while its prompt is not readable yet: wait rather than discard past it. A Ron can only be one
        // passed before: the player's own turn has no discard to win on. So can a Tsumo beside a whole hand that is not complete.
        bool named = options.Length == 0 && !table.AfterCall && !table.WinPassed && table.Options.Contains(Call.Tsumo);

        List<Meld> sets = [];
        var own = table.Melds.Length > 0 ? table.Melds[0] : [];
        for (int i = 0; i < own.Length; i++)
        {
            if (own[i].Length == 0) continue;
            if (Meld.Classify(own[i]) is not { } meld) { detail = i; return Fail(named ? Reason.NoOptions : Reason.OwnMeld, out reason); }
            sets.Add(meld);
        }
        int expected = (table.State == EmjState.Others ? 13 : 14) - 3 * sets.Count;
        // Slots a call or an opponent's turn left without a face are dropped, but only when the rest is exactly the hand:
        // otherwise the first unreadable slot is named.
        var slots = table.Slots;
        int unreadable = Array.FindIndex(slots, s => s.Tile.Kind < 0);
        if (unreadable >= 0)
        {
            var readable = slots.Where(s => s.Tile.Kind >= 0).ToArray();
            if (readable.Length != expected)
            {
                detail = slots[unreadable].Number;
                return Fail(named && readable.Length < expected ? Reason.NoOptions : Reason.HandTile, out reason);
            }
            slots = readable;
        }
        if (slots.Length != expected)
        {
            detail = slots.Length;
            return Fail(named && slots.Length < expected ? Reason.NoOptions : Reason.HandCount, out reason);
        }
        if (named && Shanten.OfTiles(slots.Select(s => s.Tile.Kind).ToArray()) < 0) return Fail(Reason.NoOptions, out reason);

        int[] held = new int[34];
        foreach (var slot in slots) held[slot.Tile.Kind]++;
        if (held.Any(n => n > 4)) return Fail(Reason.HandCopies, out reason);

        var rivers = Enumerable.Range(0, 4).Select(s => s < table.Rivers.Length ? River(table.Rivers[s]) : []).ToArray();
        // A misread opponent tile must not make the hand look impossible: keep at most the copies not in hand.
        int[] room = held.Select(n => 4 - n).ToArray();
        List<int> visible = [];
        // A concealed quad shows two faces; the other two are the same kind.
        var called = table.Melds.SelectMany(seat => seat).SelectMany(m => m.Length == 2 && m[0] == m[1] ? [m[0], m[0], m[0], m[0]] : m);
        foreach (int tile in rivers.SelectMany(r => r).Concat(called))
            if (tile is >= 0 and < 34 && room[tile]-- > 0) visible.Add(tile);

        var threats = Enumerable.Range(1, 3).Where(s => s < table.Riichi.Length && table.Riichi[s]).Select(s => rivers[s]).ToArray();
        int[] bonus = Tile.Bonus(table.Dora, doraMode);
        // The dealer by the seat wind; without it, by the standing's dealer.
        int dealer = table.SeatWind is >= 0 and <= 3 ? (4 - table.SeatWind) % 4 : table.Standing?.Dealer ?? -1;
        return new(slots, visible.ToArray(), rivers[0], threats, table.Dora, options,
            table.Riichi.Length > 0 && table.Riichi[0], table.State == EmjState.Others ? table.Offered : -1,
            Raised: table.Raised, Melds: sets.ToArray(), SeatWind: table.SeatWind, RoundWind: table.RoundWind,
            Opponents: Enumerable.Range(1, 3).Select(s => Seat(table, s, rivers[s], dealer, bonus)).ToArray(),
            Standing: table.Standing,
            // Every own discard keeps a slot, a claimed one without a face.
            Turn: table.Rivers.Length > 0 ? table.Rivers[0].Length : 0);
    }

    /// <summary>
    /// A self-drawn win whose call list is not up yet: the hand is complete, or the values name the win and the hand can't be
    /// read whole yet. There is no other move to make, so the list is worth waiting for. A named Ron on the own turn is only a
    /// label left from before, and after a call the options are.
    /// </summary>
    /// <param name="why">Why there is no move: from <see cref="Read"/>, or from <see cref="Decision.Choose"/>.</param>
    public static bool WinMayCome(Reading table, Reason why) =>
        table.State is EmjState.OwnTurn or EmjState.Selecting && !table.Popup &&
        (why == Reason.Complete || why == Reason.NoOptions && table.Options.Contains(Call.Tsumo));

    /// <summary>
    /// The calls on offer: what the list on screen shows. The addon's values name them too, but they can still hold those of a call
    /// passed before (a drawn win writes none there), so they only stand in for a list whose lines can't be read yet.
    /// </summary>
    public static Call[] OnOffer(Call[] named, Call[] listed) =>
        named.Length == listed.Length && listed.Contains(Call.Unknown) ? named : listed;

    private static Opponent Seat(Reading table, int seat, int[] river, int dealer, int[] bonus)
    {
        var melds = seat < table.Melds.Length ? table.Melds[seat] : [];
        bool riichi = seat < table.Riichi.Length && table.Riichi[seat];
        var declared = riichi && seat < table.Declared.Length ? table.Declared[seat] : Declared.Unknown;
        int wind = table.SeatWind is >= 0 and <= 3 ? 27 + (table.SeatWind + seat) % 4 : -1;
        int dora = 0, values = 0;
        foreach (var tiles in melds)
        {
            // A set that does not read as one is skipped: an opponent's tiles never fail the reading.
            if (Meld.Classify(tiles) is not { } meld) continue;
            foreach (int tile in meld.Tiles)
                foreach (int b in bonus)
                    if (b == tile) dora++;
            if (meld.Kind != MeldKind.Chi && (meld.Tile >= 31 || meld.Tile == 27 + table.RoundWind || meld.Tile == wind)) values++;
        }
        return new(river, melds.Length, riichi, seat == dealer, declared.At, declared.Passed, dora, values);
    }

    /// <summary>
    /// A visible slot without a face (a claimed discard) is skipped, not the end of the river: the reader already stops at
    /// the first hidden slot. A slot drawn with more than one face counts its first.
    /// </summary>
    public static int[] River(int[][] slots)
    {
        List<int> river = [];
        foreach (var slot in slots)
        {
            if (slot.Length == 0) continue;
            river.Add(slot[0]);
        }
        return river.ToArray();
    }

    private static Situation? Fail(Reason why, out Reason reason)
    {
        reason = why;
        return null;
    }
}
