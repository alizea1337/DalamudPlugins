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

    // The hand's end (32), its result (29) and the scores moving (27); 2 is the next deal.
    private const int Ended = 32, Result = 29, Transfer = 27, Deal = 2;
    private const string Unread = "result not read";

    private bool playing, standingTold, claimed;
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

    /// <summary>A new match: nothing has been told yet.</summary>
    public string[] Start()
    {
        playing = false;
        scores = null;
        key = null;
        held.Clear();
        return ["Match starts. Player 1 is this client's own seat, Players 2 to 4 follow in turn order. Tiles: m characters, p circles, s bamboo, z honours (1-4 E S W N, 5 white, 6 green, 7 red), 0 a red five"];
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
        if (table.State is Ended or Result or Transfer)
        {
            if (!playing) return [];
            Follow(table, lines);
            if (result != null || table.State == Transfer) End(result, lines);
            return lines.ToArray();
        }
        // The next deal without an end seen: by its state, or by a table cleared of every tile.
        if (playing && (table.State == Deal || discards.Sum() > 0 && table.Rivers.All(r => r.Length == 0) && table.Melds.All(m => m.Length == 0)))
            End(null, lines);
        if (!playing && !Begin(table, lines)) return lines.ToArray();
        if (!standingTold && table.Standing is { } late)
        {
            standingTold = true;
            lines.Add($"Standing now read: {Where(table)}; {Scores(late)}");
        }
        Follow(table, lines);
        return lines.ToArray();
    }

    /// <summary>The match is over: the final scores (Player 1 first, null unread).</summary>
    public string[] Finish(IReadOnlyList<int?> final)
    {
        List<string> lines = [.. held];
        held.Clear();
        playing = false;
        if (final.Count == 4 && final.All(s => s != null))
        {
            int[] read = final.Select(s => s!.Value).ToArray();
            lines.Add($"Match ends: scores {string.Join(" / ", read)} (Players 1-4)" + (scores == null ? "" : $", change {Change(read)} since the last hand started"));
        }
        else lines.Add("Match ends: scores unread");
        scores = null;
        return lines.ToArray();
    }

    // The hand is only told once it can be read whole: 13 tiles less three per own set, besides a drawn one.
    private bool Begin(Reading table, List<string> lines)
    {
        if (table.State is not (6 or 15 or 28 or 30) || Hand(table, out _) is not { } hand) return false;
        playing = true;
        claimed = false;
        drawn = null;
        last = -1;
        Array.Clear(discards);
        Array.Clear(riichi);
        foreach (var told in sets) told.Clear();
        bonus = table.Dora.Length;
        standingTold = table.Standing != null;
        var line = $"{Where(table)}; {(table.Standing is { } standing ? Scores(standing) : "scores unknown")}; dora shown {Tiles(table.Dora)}; Player 1 holds {Tiles(hand)}";
        // More than a first round on the table: the log joined a hand under way, whose order of play is not known.
        bool joined = table.Melds.Any(m => m.Length > 0) || table.Rivers.Any(r => r.Length > 1);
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
        lines.Add($"Hand ends: {result ?? Unread}");
    }

    // Calls, discards and riichi seat by seat from the one after the last discard, then the own draw.
    private void Follow(Reading table, List<string> lines)
    {
        if (table.Dora.Length > bonus) lines.Add($"Dora shown: {Tiles(table.Dora, sorted: false)}");
        bonus = Math.Max(bonus, table.Dora.Length);
        var fresh = Enumerable.Range(0, 4).Select(seat => Fresh(table.Melds[seat], sets[seat])).ToArray();
        bool OthersCall(int seat) => fresh.Where((f, other) => other != seat).Any(f => f.Count > 0);
        // A discard already taken in the reading it first shows in comes before the call that took it.
        int start = Enumerable.Range(0, 4).Where(seat => OthersCall(seat) && table.Rivers[seat].Length > discards[seat] && table.Rivers[seat][^1].Length == 0)
            .DefaultIfEmpty(last + 1).First();
        for (int step = 0; step < 4; step++)
        {
            int seat = (start + step) % 4;
            foreach (var set in fresh[seat]) Called(seat, set, lines);
            Discarded(seat, table.Rivers[seat], OthersCall(seat), lines);
            if (table.Riichi[seat] && !riichi[seat])
            {
                riichi[seat] = true;
                lines.Add($"{Player(seat)} declares riichi");
            }
        }
        // Another player always discards between two own draws: a hand still showing its tile after the discard draws nothing.
        if (drawn == null && !claimed && last != 0 && (table.State is 6 or 28 or 30) && Hand(table, out var tile) != null && tile is { } draw)
        {
            drawn = draw.Kind;
            lines.Add($"Player 1 draws {draw}");
        }
    }

    // The sets not told yet, whatever order the table shows them in.
    private static List<int[]> Fresh(int[][] shown, List<int[]> told)
    {
        List<int[]> left = [.. told], fresh = [];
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

    private void Discarded(int seat, int[][] river, bool called, List<string> lines)
    {
        // A river that got shorter is told again from there; what was told stays told.
        discards[seat] = Math.Min(discards[seat], river.Length);
        for (; discards[seat] < river.Length; discards[seat]++)
        {
            var slot = river[discards[seat]];
            // A new slot without a face has not landed yet, unless another player's call already took its tile.
            if (slot.Length == 0 && !called && discards[seat] == river.Length - 1) return;
            string how = "";
            if (seat == 0)
            {
                how = slot.Length == 0 || drawn == null && !claimed ? "" : slot[0] == drawn ? " (drawn tile)" : " (from hand)";
                drawn = null;
                claimed = false;
            }
            lines.Add(slot.Length == 0 ? $"{Player(seat)} discards a tile that was called before it was read" : $"{Player(seat)} discards {new Tile(slot[0])}{how}");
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

    // "East 2, honba 1, sticks 0, dealer Player 2"; a question mark for what is not known.
    private static string Where(Reading table)
    {
        var standing = table.Standing;
        string hand = standing?.Hand is { } h ? $"{Wind(h / 4)} {h % 4 + 1}" : $"{Wind(table.RoundWind)} ?";
        int dealer = standing?.Dealer ?? (table.SeatWind is >= 0 and <= 3 ? (4 - table.SeatWind) % 4 : -1);
        return $"{hand}, honba {standing?.Honba.ToString() ?? "?"}, sticks {standing?.Sticks?.ToString() ?? "?"}, dealer {(dealer < 0 ? "unknown" : Player(dealer))}";
    }

    // The scores as the hand starts, and how the last one moved them.
    private string Scores(Standing standing)
    {
        var line = $"scores {string.Join(" / ", standing.Scores)} (Players 1-4)" + (scores == null ? "" : $", change {Change(standing.Scores)}");
        scores = [.. standing.Scores];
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
        hash.Add(table.Standing == null);
        return hash.ToHashCode();
    }

    /// <summary>
    /// How an own decision was made: the hand, the engine's best four with their distance, useful copies, value and deal-in
    /// risk, what the look-ahead's played-out hands came to, and the choice with its reason.
    /// </summary>
    /// <param name="engine">Why the engine's choice stands without a look-ahead; null when the look-ahead compared the moves.</param>
    /// <param name="took">Milliseconds from the prompt's first reading to the decision.</param>
    /// <param name="input">Whether autoplay will act on it, for the reader of the log.</param>
    public static string[] Decision(Situation turn, Decision plan, Look? look, string? engine, long took, string input)
    {
        List<string> lines = [];
        bool own = turn.Slots.Length % 3 == 2;
        var drawn = turn.Slots.Where(s => own && s.Number == DiscardInput.DrawnSlot).Select(s => s.Tile).ToArray();
        string offered = turn.Options.Length > 0 ? $", offered {string.Join("/", turn.Options)}" : "";
        lines.Add($"Player 1 decides ({(own ? "own turn" : $"answering {(turn.Offered >= 0 ? new Tile(turn.Offered) : "an unread tile")}")}, {turn.Turns} discards so far{offered}): "
            + Tiles(turn.Slots.Where(s => !own || s.Number != DiscardInput.DrawnSlot).Select(s => s.Tile))
            + (drawn.Length > 0 ? $" + {drawn[0]} drawn" : "")
            + (turn.Sets.Length > 0 ? $", sets {string.Join(" ", turn.Sets.Select(m => Tiles(m.Tiles)))}" : "") + $"; {input}");
        if (plan.Moves.Length > 0)
        {
            int[] seen = turn.Hand().Seen;
            lines.Add("  engine: " + string.Join("; ", plan.Moves.Take(4).Select(m =>
            {
                var tile = turn.Slots[m.Index].Tile;
                double risk = Defence.Risk(tile.Kind, turn.Opponents ?? [], seen, turn.Bonus);
                return string.Create(CultureInfo.InvariantCulture,
                    $"{tile} {(m.Distance == 0 ? "ready" : $"{m.Distance} away")}, accepts {m.Copies}{(m.Furiten ? " (furiten)" : "")}, value {m.Value:#,0}, risk {Percent(risk)}");
            })));
        }
        if (look is { Tallies.Length: > 1 })
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"  look-ahead ({look.Rounds} hands, {look.Elapsed} ms): ")
                + string.Join("; ", look.Tallies.Take(4).Select(t => string.Create(CultureInfo.InvariantCulture,
                    $"{Move(t.Move)} win {Percent(t.Win)} deal-in {Percent(t.DealIn)} {t.Points:+#,0;-#,0;0}{(t.Place is { } place ? $", rating {place:+0.0;-0.0;0.0}" : "")}"))));
        string why = engine != null ? $"the engine's choice, {engine}"
            : look is not { Tallies.Length: > 1 } ? "the engine's choice, nothing to compare"
            : look.Pick == look.Tallies[0].Move ? "the look-ahead's best"
            : "the engine's choice, the look-ahead saw nothing clearly better";
        bool safe = plan.Moves.Length > 0 && plan.Moves[0].Defensive;
        lines.Add($"  chooses {Choice(turn, plan)}: {why}{(safe ? ", favouring safety" : "")}; decided in {took} ms");
        return lines.ToArray();
    }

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
