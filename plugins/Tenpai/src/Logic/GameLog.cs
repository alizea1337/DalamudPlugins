using System.Globalization;

namespace Tenpai.Logic;

/// <summary>
/// Tells a match as log lines: every hand from its deal to its end, each discard, call and riichi of all four players, the
/// own draws, and how each own decision was made. It compares one reading with what it has told, so a line comes once, when
/// something changes. Players are "Player 1" (the own seat) to "Player 4" in turn order; no name is ever read or written.
/// Tiles are 1-9 with m, p, s or z (E S W N, white, green, red), a red five is 0.
/// </summary>
internal sealed class GameLog
{
    /// <summary>A reading counts once it has stood this long: tiles still moving can show an old face for a frame.</summary>
    public const long Hold = 150;

    private const string Unread = "result not read";

    private bool playing, standingTold, honbaTold, claimed;
    // This hand's deal was seen, so its first discards are known to be in order.
    private bool dealt;
    // The hand holds the drawn tile's equal: which of the two is discarded cannot be told.
    private bool paired;
    // What the game said about the end of this hand: a double ron has a result for each winner.
    private readonly HashSet<string> results = [];
    private const int MostResults = 3;
    private readonly int[] discards = new int[4];
    private readonly List<int[]>[] sets = [[], [], [], []];
    private readonly bool[] riichi = new bool[4];
    private int last = -1, bonus;
    private int? drawn;
    private int[]? scores;
    private long? key;
    private long since;
    private bool told;
    private readonly List<string> held = [];
    private RiverMarks marks = new();

    /// <summary>A new match: nothing has been told yet.</summary>
    public string[] Start()
    {
        playing = dealt = false;
        scores = null;
        key = null;
        held.Clear();
        marks = new();
        return
        [
            "Match starts. Player 1 is this client's own seat, Players 2 to 4 follow in turn order. Tiles: m characters, p circles, s bamboo, z honours (1-4 E S W N, 5 white, 6 green, 7 red), "
            + "0 a red five (only told for Player 1's hand and draws; discards, sets and dora show it as 5). Whether another player threw the tile it drew is told once the table's own marking has been recognised"
        ];
    }

    /// <summary>What is new in this reading once it has stood for <see cref="Hold"/>, then the lines given to <see cref="Add"/>.</summary>
    public string[] Watch(Reading table, long now, string? result = null)
    {
        long seen = Key(table, result);
        if (seen != key)
        {
            key = seen;
            since = now;
            told = false;
        }
        if (now - since < Hold) return [];
        if (told && held.Count == 0) return [];
        string[] lines = [.. told ? [] : Observe(table, result), .. held];
        told = true;
        held.Clear();
        return lines;
    }

    /// <summary>Lines about what the table shows now (a decision): they come after what led to them has been told.</summary>
    public void Add(IEnumerable<string> lines) => held.AddRange(lines);

    /// <summary>What this reading adds to what was told. <paramref name="result"/>: the game's words for how the hand ended.</summary>
    public string[] Observe(Reading table, string? result = null)
    {
        List<string> lines = [];
        if (table.State is EmjState.HandEnd or EmjState.Result or EmjState.ScoreTransfer)
        {
            if (!playing)
                return result != null && results.Count is > 0 and < MostResults && results.Add(result) ? [$"Also: {result}"] : [];
            Follow(table, lines);
            if (result != null || table.State == EmjState.ScoreTransfer) End(result, lines);
            return lines.ToArray();
        }
        // The next deal without an end seen: by its state, or by a table cleared of every tile.
        if (playing && (table.State == EmjState.Deal || discards.Sum() > 0 && table.Rivers.All(r => r.Length == 0) && table.Melds.All(m => m.Length == 0)))
            End(null, lines);
        dealt |= table.State == EmjState.Deal;
        if (!playing && !Begin(table, lines)) return lines.ToArray();
        if (!standingTold && table.Standing is { } late)
        {
            standingTold = true;
            honbaTold = late.HonbaRead;
            lines.Add($"Standing now read: {Where(table)}; {Scores(late.Scores)}");
        }
        else if (!honbaTold && table.Standing is { HonbaRead: true } counted)
        {
            honbaTold = true;
            lines.Add($"Honba now read: {counted.Honba}");
        }
        Follow(table, lines);
        return lines.ToArray();
    }

    /// <summary>
    /// The match is over: the final scores (Player 1 first, null unread). When they are not all read, those last seen at the
    /// table (<paramref name="atTable"/>) are told as that.
    /// </summary>
    public string[] Finish(IReadOnlyList<int?> final, int[]? atTable = null)
    {
        List<string> lines = [.. held];
        held.Clear();
        if (playing) lines.Add("Hand ends: the table closed");
        playing = false;
        bool whole = final.Count == 4 && final.All(s => s != null);
        if ((whole ? final.Select(s => s!.Value).ToArray() : atTable) is { } read)
            lines.Add($"Match ends: scores {(whole ? "" : "as last read at the table ")}{string.Join(" / ", read)} (Players 1-4)"
                + (scores == null ? "" : $", change {Change(read)} since the last hand started"));
        else lines.Add("Match ends: scores unread");
        scores = null;
        return lines.ToArray();
    }

    // The hand is only told once it can be read whole: 13 tiles less three per own set, besides a drawn one.
    private bool Begin(Reading table, List<string> lines)
    {
        if (!EmjState.Playing(table.State) || Hand(table, out _) is not { } hand) return false;
        playing = true;
        claimed = paired = false;
        results.Clear();
        drawn = null;
        last = -1;
        Array.Clear(discards);
        Array.Clear(riichi);
        foreach (var known in sets) known.Clear();
        bonus = table.Dora.Length;
        standingTold = table.Standing != null;
        honbaTold = table.Standing is { HonbaRead: true };
        var line = $"{Where(table)}; {((table.Standing?.Scores ?? table.Scores) is { } read ? Scores(read, atTable: table.Standing == null) : "scores unknown")}; dora shown {Tiles(table.Dora)}; Player 1 holds {Tiles(hand)}";
        // Tiles on the table of a hand whose deal was not seen, or more than a first round: the log joined a hand under way,
        // whose order of play is not known.
        bool joined = table.Melds.Any(m => m.Length > 0) || table.Rivers.Any(r => r.Length > (dealt ? 1 : 0));
        dealt = false;
        if (joined)
        {
            for (int seat = 0; seat < 4; seat++)
            {
                discards[seat] = table.Rivers[seat].Length;
                sets[seat].AddRange(table.Melds[seat]);
                riichi[seat] = table.Riichi[seat];
            }
            line += "; already on the table: " + string.Join("; ", Enumerable.Range(0, 4).Select(seat =>
                $"{Player(seat)} river {Tiles(Board.River(table.Rivers[seat]), sorted: false)}"
                + (table.Melds[seat].Length > 0 ? $", sets {string.Join(" ", table.Melds[seat].Select(m => Tiles(m)))}" : "")
                + (table.Riichi[seat] ? ", riichi" : "")));
        }
        lines.Add((joined ? "Hand joined under way: " : "Hand starts: ") + line);
        return true;
    }

    private void End(string? result, List<string> lines)
    {
        playing = false;
        dealt = true;
        if (result != null) results.Add(result);
        lines.Add($"Hand ends: {result ?? Unread}");
    }

    // Calls, discards and riichi seat by seat from the one after the last discard, then the own draw.
    private void Follow(Reading table, List<string> lines)
    {
        var fresh = Enumerable.Range(0, 4).Select(seat => Fresh(table.Melds[seat], sets[seat])).ToArray();
        // A quad comes before the bonus tile it turns up.
        bool quad = fresh.Any(sets => sets.Any(set => Meld.Classify(set) is { Kind: MeldKind.Kan }));
        if (!quad) Bonus(table, lines);
        bool OthersCall(int seat) => fresh.Where((f, other) => other != seat).Any(f => f.Count > 0);
        Missed(table, OthersCall, lines);
        // A discard already taken in the reading it first shows in comes before the call that took it.
        int start = Enumerable.Range(0, 4).Where(seat => OthersCall(seat) && table.Rivers[seat].Length > discards[seat] && table.Rivers[seat][^1].Length == 0)
            .DefaultIfEmpty(last + 1).First();
        for (int step = 0; step < 4; step++)
        {
            int seat = (start + step) % 4;
            foreach (var set in fresh[seat]) Called(seat, set, lines);
            if (table.Riichi[seat] && !riichi[seat])
            {
                riichi[seat] = true;
                lines.Add($"{Player(seat)} declares riichi");
            }
            Discarded(seat, table, OthersCall(seat), lines);
        }
        if (quad) Bonus(table, lines);
        // Another player always discards between two own draws: a hand still showing its tile after the discard draws nothing.
        if (drawn == null && !claimed && last != 0 && EmjState.Own(table.State) && Hand(table, out var tile) is { } rest && tile is { } draw)
        {
            drawn = draw.Kind;
            paired = rest.Any(t => t.Kind == draw.Kind);
            lines.Add($"Player 1 draws {draw}");
        }
    }

    private void Bonus(Reading table, List<string> lines)
    {
        if (table.Dora.Length <= bonus) return;
        bonus = table.Dora.Length;
        lines.Add($"Dora shown: {Tiles(table.Dora, sorted: false)}");
    }

    // Two new tiles in one river, or a tile taken by a call after others were discarded: a part of the hand was not seen. What
    // was discarded meanwhile is told seat by seat, without an order or the player a call took its tile from.
    private void Missed(Reading table, Func<int, bool> called, List<string> lines)
    {
        int New(int seat) => table.Rivers[seat].Length - discards[seat];
        int taken = Enumerable.Range(0, 4).FirstOrDefault(seat => New(seat) == 1 && table.Rivers[seat][^1].Length == 0 && called(seat), -1);
        // The seats whose turn came between the last discard told and the tile taken; the caller's own discard comes after it.
        bool passed = last >= 0 && taken >= 0 && Enumerable.Range(last + 1, (taken - last + 3) % 4).Any(seat => New(seat % 4) > 0 && called(seat % 4));
        if (!passed && !Enumerable.Range(0, 4).Any(seat => New(seat) > 1)) return;
        List<string> seats = [];
        for (int seat = 0; seat < 4; seat++)
        {
            var river = table.Rivers[seat];
            if (river.Length <= discards[seat]) continue;
            seats.Add($"{Player(seat)} discarded {string.Join(" ", river[discards[seat]..].Select(slot => slot.Length == 0 ? "(not read)" : $"{new Tile(slot[0])}"))}");
            discards[seat] = river.Length;
        }
        lines.Add("Play missed while the table could not be read: " + string.Join("; ", seats));
        last = -1;
        drawn = null;
        claimed = false;
    }

    // The sets not told yet, whatever order the table shows them in.
    private static List<int[]> Fresh(int[][] shown, List<int[]> known)
    {
        List<int[]> left = [.. known], fresh = [];
        foreach (var set in shown)
        {
            int same = left.FindIndex(t => t.Order().SequenceEqual(set.Order()));
            if (same >= 0) left.RemoveAt(same);
            else fresh.Add(set);
        }
        return fresh;
    }

    private void Called(int seat, int[] set, List<string> lines)
    {
        var meld = Meld.Classify(set);
        int pon = meld is { Kind: MeldKind.Kan, Open: true } quad ? sets[seat].FindIndex(t => t.Length == 3 && t.All(k => k == quad.Tile)) : -1;
        if (pon >= 0) sets[seat].RemoveAt(pon);
        sets[seat].Add(set);
        string from = last >= 0 && last != seat ? $" from {Player(last)}" : "";
        lines.Add(meld switch
        {
            null => $"{Player(seat)} calls a set that reads as {Tiles(set)}",
            { Kind: MeldKind.Kan, Open: false } => $"{Player(seat)} declares a closed kan {Tiles(meld.Value.Tiles)}",
            { Kind: MeldKind.Kan } when pon >= 0 => $"{Player(seat)} adds the fourth tile to its pon: kan {Tiles(set)}",
            { Kind: MeldKind.Kan } => $"{Player(seat)} calls kan {Tiles(set)}{from}",
            { Kind: MeldKind.Pon } => $"{Player(seat)} calls pon {Tiles(set)}{from}",
            _ => $"{Player(seat)} calls chi {Tiles(set)}{from}",
        });
        if (seat != 0) return;
        // A quad brings a replacement draw; after a pon or chi the hand discards without one.
        drawn = null;
        claimed = meld is not { Kind: MeldKind.Kan };
    }

    private void Discarded(int seat, Reading table, bool called, List<string> lines)
    {
        var river = table.Rivers[seat];
        // A claimed discard keeps its slot, so a river only gets shorter while it is read wrong: nothing is told again.
        for (; discards[seat] < river.Length; discards[seat]++)
        {
            var slot = river[discards[seat]];
            // A new slot without a face has not landed yet, unless another player's call already took its tile.
            if (slot.Length == 0 && !called && discards[seat] == river.Length - 1) return;
            string look = slot.Length == 0 ? "" : table.Look?.Invoke(seat, discards[seat]) ?? "";
            // Whether it is the tile drawn just before: known for the own seat, by the table's marking for the others.
            bool? thrown = seat != 0 ? marks.Drawn(look) : slot.Length == 0 || drawn == null && !claimed ? null : slot[0] == drawn;
            bool equal = seat == 0 && thrown == true && paired, enough = false;
            if (seat == 0)
            {
                if (thrown is { } known && !equal && look.Length > 0) enough = marks.Learn(look, known);
                drawn = null;
                claimed = false;
            }
            string how = equal ? " (drawn tile or its equal in hand)" : thrown switch { true => " (drawn tile)", false => " (from hand)", null => "" };
            lines.Add(slot.Length == 0 ? $"{Player(seat)} discards a tile that was called before it was read" : $"{Player(seat)} discards {new Tile(slot[0])}{how}");
            if (enough) lines.Add($"{marks}");
            last = seat;
        }
    }

    // The hand without the drawn tile, or null while it cannot be read whole.
    private static Tile[]? Hand(Reading table, out Tile? drawn)
    {
        drawn = null;
        int expected = 13 - 3 * table.Melds[0].Length;
        var slots = table.Slots.Where(s => s.Tile.Kind >= 0).ToArray();
        if (slots.Length == expected) return slots.Select(s => s.Tile).ToArray();
        int at = Array.FindIndex(slots, s => s.Number == DiscardInput.DrawnSlot);
        if (slots.Length != expected + 1 || at < 0) return null;
        drawn = slots[at].Tile;
        return slots.Where((_, i) => i != at).Select(s => s.Tile).ToArray();
    }

    private static string Player(int seat) => $"Player {seat + 1}";

    private static string Wind(int wind) => wind switch { 0 => "East", 1 => "South", 2 => "West", 3 => "North", _ => "?" };

    // "East 2, honba 1, sticks 0, dealer Player 2"; what is not known is said so.
    private static string Where(Reading table)
    {
        var standing = table.Standing;
        string hand = standing?.Hand is { } h ? $"{Wind(h / 4)} {h % 4 + 1}" : "round unread";
        int dealer = standing?.Dealer ?? (table.SeatWind is >= 0 and <= 3 ? (4 - table.SeatWind) % 4 : -1);
        return $"{hand}, honba {(standing is { HonbaRead: true } ? standing.Honba.ToString() : "?")}, sticks {standing?.Sticks?.ToString() ?? "?"}, dealer {(dealer < 0 ? "unknown" : Player(dealer))}";
    }

    // The scores as the hand starts, and how the last one moved them.
    private string Scores(int[] read, bool atTable = false)
    {
        var line = $"scores {string.Join(" / ", read)} (Players 1-4{(atTable ? ", as last read" : "")})" + (scores == null ? "" : $", change {Change(read)}");
        scores = [.. read];
        return line;
    }

    private string Change(int[] now) => string.Join(" / ", now.Select((s, i) => (s - scores![i]).ToString("+0;-0;0", CultureInfo.InvariantCulture)));

    /// <summary>"123m 456p 1122z": the tiles of each suit together, in order; or as they lie, each on its own.</summary>
    public static string Tiles(IEnumerable<Tile> tiles, bool sorted = true)
    {
        var all = tiles.ToArray();
        if (all.Length == 0) return "none";
        if (!sorted) return string.Join(" ", all);
        return string.Join(" ", all.OrderBy(t => t.Kind).ThenBy(t => t.Red).GroupBy(t => t.Kind / 9)
            .Select(suit => string.Concat(suit.Select(t => t.ToString()[0])) + suit.First().ToString()[1]));
    }

    public static string Tiles(IEnumerable<int> kinds, bool sorted = true) => Tiles(kinds.Select(k => new Tile(k)), sorted);

    // Only what Observe tells by: a cursor, a gem or a clock never makes a reading new.
    private static long Key(Reading table, string? result)
    {
        var hash = new HashCode();
        hash.Add(table.State);
        hash.Add(result);
        foreach (var slot in table.Slots) { hash.Add(slot.Number); hash.Add(slot.Icon); }
        foreach (var seat in table.Rivers.Concat(table.Melds))
        {
            hash.Add(seat.Length);
            foreach (var tiles in seat)
            {
                hash.Add(tiles.Length);
                foreach (int kind in tiles) hash.Add(kind);
            }
        }
        foreach (bool on in table.Riichi) hash.Add(on);
        hash.Add(table.Dora.Length);
        hash.Add(table.Standing?.HonbaRead);
        return hash.ToHashCode();
    }

    /// <summary>Whether autoplay will act on a decision, and what keeps it from it: <paramref name="gate"/> is what stops an input now.</summary>
    public static string Input(bool play, bool autoplay, bool manual, bool settling, string? gate) =>
        play ? "autoplay on" : !autoplay ? "autoplay off" : manual ? "autoplay on, the turn is the player's"
        : settling ? "autoplay starts once the table has been open for six seconds" : $"autoplay on, but {gate ?? "paused"}";

    /// <summary>
    /// How an own decision was made: the hand, the engine's best four with their distance, useful copies, value and deal-in
    /// risk, what the look-ahead's played-out hands came to, and the choice with its reason.
    /// </summary>
    /// <param name="prior">The engine's own decision, whose order and choice the look-ahead may have changed in <paramref name="plan"/>.</param>
    /// <param name="engine">Why the engine's choice stands without a look-ahead; null when the look-ahead compared the moves.</param>
    /// <param name="took">Milliseconds from the prompt's first reading to the decision.</param>
    /// <param name="input">Whether autoplay will act on it (<see cref="Input"/>).</param>
    public static string[] Decision(Situation turn, Decision prior, Decision plan, Look? look, string? engine, long took, string input)
    {
        List<string> lines = [];
        bool own = turn.Slots.Length % 3 == 2;
        var drawn = turn.Slots.Where(s => own && s.Number == DiscardInput.DrawnSlot).Select(s => s.Tile).ToArray();
        string offered = turn.Options.Length > 0 ? $", offered {string.Join("/", turn.Options)}" : "";
        lines.Add($"Player 1 decides ({(own ? "own turn" : $"answering {(turn.Offered >= 0 ? new Tile(turn.Offered) : "an unread tile")}")}, {turn.Turns} discards so far{offered}): "
            + Tiles(turn.Slots.Where(s => !own || s.Number != DiscardInput.DrawnSlot).Select(s => s.Tile))
            + (drawn.Length > 0 ? $" + {drawn[0]} drawn" : "")
            + (turn.Sets.Length > 0 ? $", sets {string.Join(" ", turn.Sets.Select(m => Tiles(m.Tiles)))}" : "") + (turn.NoWin ? "; complete, but no win can come" : "") + $"; {input}");
        string engines = Choice(turn, prior), chosen = Choice(turn, plan);
        if (prior.Moves.Length == 0) lines.Add($"  engine: {engines}");
        else
        {
            int[] seen = turn.Hand().Seen;
            lines.Add("  engine: " + (prior.Action == Call.Discard ? "" : $"{engines}; ") + string.Join("; ", prior.Moves.Take(4).Select(m =>
            {
                var tile = turn.Slots[m.Index].Tile;
                double risk = Defence.Risk(tile.Kind, turn.Opponents ?? [], seen, turn.Bonus);
                return string.Create(CultureInfo.InvariantCulture,
                    $"{tile} {Away(m.Distance)}, accepts {m.Copies}{(m.Furiten ? " (furiten)" : "")}, value {m.Value:#,0}, risk {Percent(risk)}");
            })));
        }
        if (prior.Weighed is { } weighed && look is not { Tallies.Length: > 1 })
            lines.Add("  calls weighed: " + (turn.Offered < 0 ? "none, the tile on offer was not read"
                : turn.Threats.Length > 0 ? "none, a riichi is on the table"
                : weighed.Count == 0 ? "none is worth more than a pass"
                : string.Join("; ", weighed.Select(w => string.Create(CultureInfo.InvariantCulture,
                    $"{Move(new(w.Plan.Action, turn.Offered, w.Plan.Low))} {Away(w.Distance)}, value {w.Value:#,0}")))));
        bool compared = look is { Tallies.Length: > 1, Rounds: > 0 };
        if (look != null && compared)
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"  look-ahead ({look.Rounds} hands, {look.Elapsed} ms): ")
                + string.Join("; ", look.Tallies.Take(4).Select(t => string.Create(CultureInfo.InvariantCulture,
                    $"{Move(t.Move)} win {Percent(t.Win)} deal-in {Percent(t.DealIn)} {t.Points:+#,0;-#,0;0}{(t.Place is { } place ? $", rating {place:+0.0;-0.0;0.0}" : "")}"))));
        string why = engine != null ? $"the engine's choice, {engine}"
            : look is not { Tallies.Length: > 1 } ? "the engine's choice, nothing to compare"
            : !compared ? "the engine's choice, the look-ahead had no time"
            : chosen != engines ? $"the look-ahead's best, over the engine's {engines}"
            : look.Pick == look.Tallies[0].Move ? "the look-ahead's best"
            : "the engine's choice, the look-ahead saw nothing clearly better";
        bool safe = plan.Moves.Length > 0 && plan.Moves[0].Defensive;
        lines.Add($"  chooses {chosen}: {why}{(safe ? ", favouring safety" : "")}; decided in {took} ms");
        return lines.ToArray();
    }

    private static string Away(int distance) => distance == 0 ? "ready" : $"{distance} away";

    private static string Percent(double share) => (share * 100).ToString("0", CultureInfo.InvariantCulture) + "%";

    private static string Move(Candidate move) => move.Action switch
    {
        Call.Discard => new Tile(move.Kind).ToString(),
        Call.Riichi => $"riichi {new Tile(move.Kind)}",
        Call.Kan when move.Kind >= 0 => $"kan {new Tile(move.Kind)}",
        Call.Chi => $"chi {Tiles([move.Low, move.Low + 1, move.Low + 2])}",
        _ => move.Action.ToString().ToLowerInvariant(),
    };

    private static string Choice(Situation turn, Decision plan)
    {
        string lead = plan.Moves.Length > 0 ? turn.Slots[plan.Moves[0].Index].Tile.ToString() : "";
        return plan.Action switch
        {
            Call.Discard => $"discard {lead}",
            Call.Riichi => $"riichi with {lead}",
            Call.Pass when lead.Length > 0 => $"pass, then discard {lead}",
            Call.Chi => $"chi {Tiles([plan.Low, plan.Low + 1, plan.Low + 2])}",
            _ => plan.Action.ToString().ToLowerInvariant(),
        };
    }
}
