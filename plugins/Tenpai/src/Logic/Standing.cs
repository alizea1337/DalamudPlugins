namespace Tenpai.Logic;

/// <summary>
/// Where the match stands for the player: the four scores (the player first, then the others in turn order), the dealer
/// as a seat from the player (0 the player, 1 the next seat), the hand within the match counted by dealer turns (0 is
/// East 1; a repeat hand keeps its number), whether the match is East-only, the honba counter and the riichi sticks on
/// the table. <see cref="Hand"/> and <see cref="EastOnly"/> are null when they could not be read.
/// Ranked play scores only the placement: the rating moves +30/+10/-10/-30, so every place is worth 20.
/// </summary>
internal sealed record Standing(int[] Scores, int Dealer, int? Hand = null, bool? EastOnly = null, int Honba = 0, int? Sticks = null,
    bool HonbaRead = true)
{
    /// <summary>The rating change for 1st..4th.</summary>
    public static readonly int[] Rating = [30, 10, -10, -30];

    /// <summary>
    /// How far one gap between two players moves per hand still to play, as one standard deviation in points. A first
    /// estimate (a hand moves one player about 4,000 to 5,000 points); not tuned yet, the simulator can.
    /// </summary>
    public const double Spread = 6000;

    /// <summary>The hands in the match: 4 East-only, 8 with the South round; null when unknown.</summary>
    public int? Total => EastOnly is { } east ? east ? 4 : 8 : null;

    /// <summary>Hand number and length are known, so the end of the match can be told.</summary>
    public bool Complete => Hand is { } hand && Total is { } total && hand >= 0 && hand < total;

    /// <summary>The last hand of the match (all-last).</summary>
    public bool AllLast => Complete && Hand == Total - 1;

    /// <summary>
    /// The order a tie is broken in: the seat that dealt first ranks first, then in turn order. Every seat ranks the same
    /// when the first dealer is unknown, and a tie then counts as half a place.
    /// </summary>
    public int Priority(int seat) => Hand is { } hand ? ((seat - (Dealer - hand)) % 4 + 8) % 4 : 0;

    private bool Ahead(int seat, int over, ReadOnlySpan<int> scores) =>
        scores[seat] > scores[over] || scores[seat] == scores[over] && Priority(seat) < Priority(over);

    /// <summary>The hands taken to be left when the hand number is unknown.</summary>
    public const int Unknown = 4;

    /// <summary>
    /// The hands still to play after this one ends with <paramref name="after"/>. The match ends when a score drops below
    /// zero (exactly zero plays on), after the last hand unless its dealer keeps the deal, and when the dealer keeps the
    /// deal of the last hand while first (agariyame, which the game applies on its own). A kept deal is played again.
    /// </summary>
    public int Left(ReadOnlySpan<int> after, bool dealerKeeps)
    {
        foreach (int score in after) if (score < 0) return 0;
        if (!Complete) return Unknown;
        int rest = Total!.Value - Hand!.Value - 1;
        if (!dealerKeeps) return rest;
        if (rest == 0 && Leads(Dealer, after)) return 0;
        return rest + 1;
    }

    private bool Leads(int seat, ReadOnlySpan<int> scores)
    {
        for (int j = 0; j < 4; j++) if (j != seat && Ahead(j, seat, scores)) return false;
        return true;
    }

    /// <summary>The player's place now, 1..4.</summary>
    public int Place => PlaceOf(Scores);

    /// <summary>The player's place with the given scores, 1..4.</summary>
    public int PlaceOf(ReadOnlySpan<int> scores)
    {
        int place = 1;
        for (int j = 1; j < 4; j++) if (Ahead(j, 0, scores)) place++;
        return place;
    }

    /// <summary>
    /// The player's expected rating change with the given scores and <paramref name="left"/> hands still to play. At the
    /// end of the match it is the rating of the place; before it each gap to an opponent moves by chance, so the
    /// expectation is 30 - 20 x the chance each opponent ends ahead (the rating is linear in the place).
    /// </summary>
    public double Utility(ReadOnlySpan<int> scores, int left)
    {
        double behind = 0;
        for (int j = 1; j < 4; j++)
        {
            if (left <= 0)
            {
                bool tie = scores[j] == scores[0] && Priority(j) == Priority(0);
                behind += tie ? 0.5 : Ahead(j, 0, scores) ? 1 : 0;
                continue;
            }
            // A tie is broken by seat: half a point of score either way stands for it.
            double gap = scores[j] - scores[0] + (Priority(j) < Priority(0) ? 0.5 : Priority(j) > Priority(0) ? -0.5 : 0);
            behind += Normal(gap / (Spread * Math.Sqrt(left)));
        }
        return Rating[0] - 20 * behind;
    }

    // The standard normal distribution function (Abramowitz and Stegun 7.1.26, error under 1.5e-7).
    private static double Normal(double x)
    {
        double z = Math.Abs(x) / Math.Sqrt(2);
        double t = 1 / (1 + 0.3275911 * z);
        double erf = 1 - ((((1.061405429 * t - 1.453152027) * t + 1.421413741) * t - 0.284496736) * t + 0.254829592) * t * Math.Exp(-z * z);
        return x >= 0 ? 0.5 * (1 + erf) : 0.5 * (1 - erf);
    }
}

/// <summary>
/// Placement rules on top of the engine's decision, for where the match stands. Without a standing the engine's decision
/// stands unchanged. Call <see cref="Choose"/> wherever <see cref="Decision.Choose"/> would be called.
/// </summary>
internal static class Placement
{
    /// <summary>Below this many points a riichi stick leaves too little to pay with: the hand stays quiet.</summary>
    public const int RiichiFloor = 2000;
    /// <summary>Below this many points a deal-in can end the match below zero: fold earlier.</summary>
    public const int Shallow = 8000;

    public static Decision Choose(Situation turn) => Adjust(turn, Decision.Choose(turn));

    /// <summary>
    /// The engine's decision, changed where the standing says so:
    /// in the last hand a non-dealer outside riichi declines a win that leaves it last (taking it ends the match last);
    /// first with a lead in the last hand keeps a hand that wins without riichi quiet, and like a player close to zero
    /// folds to a tile every riichi player has discarded while not ready; below <see cref="RiichiFloor"/> points the
    /// hand stays quiet unless it is already last in the last hand.
    /// </summary>
    public static Decision Adjust(Situation turn, Decision plan)
    {
        if (turn.Standing is not { Scores.Length: 4 } standing) return plan;
        // After a passed self-drawn win the game asks for the discard with the complete hand: the drawn tile goes.
        if (plan is { Action: Call.Manual, Why: Reason.Complete } && turn.Options.Length == 0 &&
            DeclinesWin(turn, standing, Call.Tsumo) && Array.FindIndex(turn.Slots, s => s.Number == 13) is var drawn and >= 0)
            return new(Call.Discard, -1, [Tsumogiri(drawn)]);
        if (plan.Action == Call.Manual) return plan;
        if (plan.Action is Call.Tsumo or Call.Ron) return Passes(turn, standing, plan.Action) ? Without(turn, plan.Action) : plan;
        bool leads = standing.AllLast && standing.Place == 1;
        if (plan.Action == Call.Riichi && Index(turn, Call.Pass) is var pass and >= 0)
        {
            bool low = standing.Scores[0] < RiichiFloor && !(standing.AllLast && standing.Place == 4);
            if (low || leads && WinsQuiet(turn, plan)) return new(Call.Pass, pass, plan.Moves);
        }
        bool careful = leads || standing.Scores[0] < Shallow && standing.Place < 4;
        if (careful && turn.Threats.Length > 0 && plan.Moves is [{ Distance: >= 1 }, ..] &&
            plan.Action is Call.Discard or Call.Pass or Call.Riichi)
        {
            int safe = Array.FindIndex(plan.Moves, m => turn.Threats.All(r => r.Contains(turn.Slots[m.Index].Tile.Kind)));
            if (safe > 0)
            {
                var moves = plan.Moves.Where((_, i) => i != safe).Prepend(plan.Moves[safe] with { Defensive = true }).ToArray();
                return plan with { Moves = moves };
            }
        }
        return plan;
    }

    /// <summary>A self-drawn win is on offer, and it is not one the standing has the hand decline.</summary>
    public static bool TakesWin(Situation turn) =>
        Index(turn, Call.Tsumo) >= 0 && !(turn.Standing is { Scores.Length: 4 } standing && Passes(turn, standing, Call.Tsumo));

    private static bool Passes(Situation turn, Standing standing, Call win) => Index(turn, Call.Pass) >= 0 && DeclinesWin(turn, standing, win);

    private static int Index(Situation turn, Call call) => Array.IndexOf(turn.Options, call);

    // The engine's choice without the win on offer, its option counted in the list the game shows.
    private static Decision Without(Situation turn, Call win)
    {
        var plan = Decision.Choose(turn with { Options = turn.Options.Where(o => o != win).ToArray() });
        // The engine has no move for a complete hand: the drawn tile goes, and the hand waits on as it was.
        if (plan.Action == Call.Manual && win == Call.Tsumo &&
            Array.FindIndex(turn.Slots, s => s.Number == 13) is var drawn and >= 0)
            return new(Call.Pass, Index(turn, Call.Pass), [Tsumogiri(drawn)]);
        if (plan.Action == Call.Manual) return plan;
        return plan with { Option = plan.Option < 0 ? -1 : Index(turn, plan.Action) };
    }

    private static Discard Tsumogiri(int slot) => new(slot, 0, 0, [], true);

    // The win leaves the player last in the last hand as a non-dealer outside riichi, even scored one han higher (a red
    // five on the winning tile, reds in called sets or a last-tile han are not counted here).
    private static bool DeclinesWin(Situation turn, Standing standing, Call win)
    {
        if (!standing.AllLast || standing.Dealer == 0 || turn.Locked) return false;
        if (Win(turn, win == Call.Tsumo) is not { Valid: true } scored) return false;
        int points = Scoring.Points(scored.Han + 1, turn.SeatWind == 0, scored.Yakuman);
        Span<int> after = stackalloc int[4];
        standing.Scores.CopyTo(after);
        int pot = (standing.Sticks ?? turn.Opponents?.Count(o => o.Riichi) ?? 0) * 1000;
        if (win == Call.Tsumo)
        {
            for (int o = 1; o < 4; o++)
            {
                int share = ((o == standing.Dealer ? points / 2 : points / 4) + 99) / 100 * 100 + 100 * standing.Honba;
                after[o] -= share;
                after[0] += share;
            }
        }
        else
        {
            int from = new Known(turn).From;
            after[from] -= points + 300 * standing.Honba;
            after[0] += points + 300 * standing.Honba;
        }
        after[0] += pot;
        return standing.PlaceOf(after) == 4;
    }

    // This many tiles left by the count of the discards can be none: a quad anywhere puts the count up to four too high, a river
    // read short a few more.
    private const int LastTiles = 8;

    /// <summary>
    /// No win can come any more for this complete hand on the own turn, so it is discarded from like any other. Its win was
    /// passed, or after a pon or a chi nothing was drawn to win on. An open hand without a yaku is played on only once the turn is
    /// <paramref name="closing"/> or its call list offers no win, and never while it may hold a yaku that can't be told here: the
    /// tile drawn after a quad, the last tile of the wall, a set of winds for a seat or a round that was not read. A closed hand
    /// wins on any own draw.
    /// </summary>
    public static bool NoWin(Situation turn, Reading table, bool closing)
    {
        if (Shanten.OfTiles(turn.Slots.Select(s => s.Tile.Kind).ToArray()) >= 0) return false;
        if (table.WinPassed) return true;
        if (turn.Sets.Any(m => m.Kind == MeldKind.Kan)) return false;
        if (table.AfterCall) return DiscardInput.Drawn(turn.Slots) == null;
        if (!closing && !table.Winless || !turn.Sets.Any(m => m.Open) || new Known(turn).Wall <= LastTiles) return false;
        int[] held = Kind.Counts(turn.Slots.Select(s => s.Tile.Kind).Concat(turn.Sets.SelectMany(m => m.Tiles)));
        return !Enumerable.Range(27, 4).Any(wind => held[wind] >= 3) && Win(turn, tsumo: true) is { Valid: false };
    }

    // The player's win on offer, from the hand and the winning tile; null when it cannot be scored.
    private static Win? Win(Situation turn, bool tsumo)
    {
        int[] counts = Kind.Counts(turn.Slots.Select(s => s.Tile.Kind));
        int tile = tsumo ? turn.Slots.FirstOrDefault(s => s.Number == 13, new Slot(-1, 0)).Tile.Kind : turn.Offered;
        if (tile is < 0 or >= 34) return null;
        if (!tsumo) counts[tile]++;
        return Yakus.Score(counts, turn.Sets, Context(turn, tile, tsumo));
    }

    private static WinContext Context(Situation turn, int tile, bool tsumo) => new()
    {
        WinTile = tile,
        Tsumo = tsumo,
        Riichi = turn.Locked,
        SeatWind = turn.SeatWind,
        RoundWind = turn.RoundWind,
        Red = turn.Slots.Count(s => s.Tile.Red),
        Dora = turn.Bonus,
    };

    // The hand after the riichi discard wins on some wait without riichi: a yaku of its own.
    private static bool WinsQuiet(Situation turn, Decision plan)
    {
        if (plan.Moves.Length == 0) return false;
        int[] counts = Kind.Counts(turn.Slots.Select(s => s.Tile.Kind));
        counts[turn.Slots[plan.Moves[0].Index].Tile.Kind]--;
        for (int w = 0; w < 34; w++)
        {
            if (counts[w] >= 4) continue;
            counts[w]++;
            var win = Yakus.Score(counts, turn.Sets, Context(turn, w, false) with { Riichi = false });
            counts[w]--;
            if (win is { Valid: true }) return true;
        }
        return false;
    }
}

/// <summary>
/// Builds the <see cref="Standing"/> from what the table shows, fed on the framework thread with plain numbers.
/// The hand number is counted from the player's seat wind: every time the deal moves on, the player's wind steps back
/// one (South to East). It is only known when the match was seen from its start (all four at 25,000 before any move).
/// Scores are taken only when they add up: multiples of 100 whose shortfall from 100,000 is whole riichi sticks.
/// </summary>
internal sealed class MatchTrack
{
    private const int Start0 = 25000, Total = 4 * Start0;
    private bool? eastOnly;
    private int? wind, honba;
    private int turns, state = -1;
    private bool? known;
    private int[]? scores;

    /// <summary>A new match: nothing is known yet.</summary>
    public void Start(bool? eastOnly)
    {
        this.eastOnly = eastOnly;
        wind = honba = null;
        turns = 0;
        state = -1;
        known = null;
        scores = null;
    }

    /// <summary>The match length, once the Duty Finder entry is read.</summary>
    public void Length(bool? eastOnly) => this.eastOnly ??= eastOnly;

    /// <summary>The scores last read whole at the table, own panel first; null before the first such reading.</summary>
    public int[]? Scores => scores;

    /// <summary>The honba counter from the banner shown when a hand is dealt.</summary>
    public void Banner(int count) { if (count >= 0) honba = count; }

    /// <summary>One reading: the Emj state, the player's seat wind (-1 unread) and the four panels' scores (null unread).</summary>
    public void Observe(int state, int seatWind, IReadOnlyList<int?> shown)
    {
        if (state == EmjState.Deal && this.state != EmjState.Deal) honba = null;
        this.state = state;
        if (seatWind is >= 0 and <= 3)
        {
            if (wind is { } last && last != seatWind) turns += (last - seatWind + 4) % 4;
            wind = seatWind;
        }
        if (Valid(shown) is not { } read) return;
        known ??= turns == 0 && read.All(s => s == Start0);
        scores = read;
    }

    private static int[]? Valid(IReadOnlyList<int?> shown)
    {
        if (shown.Count != 4 || shown.Any(s => s is not { } v || v % 100 != 0)) return null;
        int[] read = shown.Select(s => s!.Value).ToArray();
        int missing = Total - read.Sum();
        return missing >= 0 && missing % 1000 == 0 ? read : null;
    }

    /// <summary>Where the match stands, or null while the scores, the seat wind, the hand number or the length are not known.</summary>
    public Standing? Standing()
    {
        if (scores == null || wind is not { } w || known != true || eastOnly == null) return null;
        return new((int[])scores.Clone(), (4 - w) % 4, turns, eastOnly, honba ?? 0, (Total - scores.Sum()) / 1000, honba != null);
    }
}
