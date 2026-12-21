using System.Collections.Concurrent;
using System.Diagnostics;

namespace Tenpai.Logic;

/// <summary>A move the look-ahead compares. <see cref="Kind"/> is the discarded tile, or the quad for an own kan.</summary>
internal readonly record struct Candidate(Call Action, int Kind = -1, int Low = -1);

/// <summary>
/// What the played-out hands of one candidate came to, per hand: points won or lost, how often it won or dealt in, and
/// with the standing known the expected rating change it leaves (<see cref="Standing.Utility"/>), which then decides.
/// </summary>
internal sealed record Tally(Candidate Move, int Hands, double Points, double Win, double DealIn, double? Place = null);

/// <summary>
/// How long to look. <see cref="Rounds"/> caps the dealt worlds (tests use it for exact answers); <see cref="Budget"/> is
/// wall time in milliseconds; the search stops early once the leader is clearly ahead after <see cref="MinRounds"/>.
/// </summary>
internal sealed record Limits(int Rounds = int.MaxValue, long Budget = 10_000, int MinRounds = 64, int Batch = 16, int Threads = 1);

/// <summary>The look-ahead's answer so far: the decision, the candidates by expected points, and whether it has finished.</summary>
internal sealed record Look(Decision Choice, Tally[] Tallies, int Rounds, long Elapsed, bool Done, Candidate? Pick = null);

/// <summary>
/// Monte Carlo look-ahead. Deals the tiles nobody can see (the wall and the three hidden hands) in a way that fits the
/// table, with ready hands for opponents as often as <see cref="Defence.Ready"/> says and their waits weighted by
/// <see cref="Defence.Danger"/>, then plays every candidate to the end of the hand with a fast seat policy and scores
/// the points. Every candidate is played in the same dealt worlds, so they are compared pair by pair.
/// The engine stays the prior: it names the candidates, and its choice stands unless another is clearly better.
/// </summary>
internal static class Lookahead
{
    private const int MaxDiscards = 4;
    // Checked after every batch, so a little stricter than a single test would need.
    private const double Z = 2.5;
    // A lead this small (in points per hand) is not worth more thinking time.
    private const double Even = 250;
    // The same in rating: at equal scores four hands from the end, 250 points move the expected rating about this much.
    private const double EvenRating = 0.5;

    /// <summary>The moves worth comparing, the engine's choice first. Empty when there is nothing to compare.</summary>
    public static Candidate[] Candidates(Situation turn, Decision prior)
    {
        if (prior.Action is not (Call.Discard or Call.Riichi or Call.Pass or Call.Kan or Call.Pon or Call.Chi)) return [];
        if (turn.Melds == null || turn.Opponents is not { Length: 3 }) return [];
        bool own = turn.Slots.Length % 3 == 2;
        if (own && prior.Moves.Length == 0) return [];
        var first = Of(turn, prior);
        if (first == null) return [];
        List<Candidate> list = [first.Value];
        void Add(Candidate c) { if (!list.Contains(c)) list.Add(c); }
        int KindOf(Discard m) => turn.Slots[m.Index].Tile.Kind;
        if (own)
        {
            if (Array.IndexOf(turn.Options, Call.Riichi) >= 0 && !turn.Locked)
                foreach (var m in prior.Moves.Where(m => m is { Distance: 0, Copies: > 0, Furiten: false }).Take(2))
                {
                    Add(new(Call.Riichi, KindOf(m)));
                    Add(new(Call.Discard, KindOf(m)));
                }
            foreach (var m in prior.Moves.Take(MaxDiscards)) Add(new(Call.Discard, KindOf(m)));
        }
        else
        {
            Add(new(Call.Pass));
            if (!turn.Locked)
                foreach (var c in Calls.Choices(turn.Hand(), turn.Offered, turn.Options, turn.Threats.Length > 0))
                    Add(new(c.Plan.Action, Low: c.Plan.Low));
        }
        return list.Count > 1 ? list.ToArray() : [];
    }

    // The engine's decision as a candidate.
    private static Candidate? Of(Situation turn, Decision prior)
    {
        int Lead() => prior.Moves.Length > 0 ? turn.Slots[prior.Moves[0].Index].Tile.Kind : -1;
        bool own = turn.Slots.Length % 3 == 2;
        return prior.Action switch
        {
            Call.Discard => new(Call.Discard, Lead()),
            Call.Riichi => new(Call.Riichi, Lead()),
            Call.Pass when own => new(Call.Discard, Lead()),
            Call.Pass => new(Call.Pass),
            Call.Kan when own => Quad(turn) is var k and >= 0 ? new(Call.Kan, k) : null,
            Call.Kan or Call.Pon => new(prior.Action),
            Call.Chi => new(Call.Chi, Low: prior.Low),
            _ => null,
        };
    }

    // The single quad the own turn can declare: four in hand or the fourth onto an own pon.
    private static int Quad(Situation turn)
    {
        var c = turn.Hand().Counts;
        for (int k = 0; k < 34; k++) if (c[k] == 4) return k;
        foreach (var m in turn.Sets) if (m.Kind == MeldKind.Pon && c[m.Tile] >= 1) return m.Tile;
        return -1;
    }

    /// <summary>The game decision for a candidate: the engine's own when they agree.</summary>
    public static Decision Decide(Situation turn, Decision prior, Candidate move)
    {
        if (Of(turn, prior) == move) return prior;
        int Index(Call call) => Array.IndexOf(turn.Options, call);
        Discard[] Lead(int kind) => prior.Moves.OrderBy(m => turn.Slots[m.Index].Tile.Kind == kind ? 0 : 1)
            .Select((m, i) => m with { Defensive = false }).ToArray();
        return move.Action switch
        {
            Call.Discard when turn.Options.Length > 0 => Index(Call.Pass) < 0 ? prior : new(Call.Pass, Index(Call.Pass), Lead(move.Kind)),
            Call.Discard => new(Call.Discard, -1, Lead(move.Kind)),
            Call.Riichi => new(Call.Riichi, Index(Call.Riichi), Lead(move.Kind)),
            Call.Kan when turn.Slots.Length % 3 == 2 => new(Call.Kan, Index(Call.Kan), prior.Moves),
            _ => new(move.Action, Index(move.Action), [], Low: move.Low),
        };
    }

    /// <summary>Compare the engine's candidates and decide. Returns the engine's decision at once when there is nothing to compare.</summary>
    public static Look Think(Situation turn, Decision prior, Limits limits, CancellationToken token = default, Action<Look>? progress = null)
    {
        var moves = Candidates(turn, prior);
        if (moves.Length < 2) return new(prior, [], 0, 0, true);
        var clock = Stopwatch.StartNew();
        int prior0 = 0;
        Look Report(Result r, bool done)
        {
            int leader = r.Leader;
            int pick = done && leader != prior0 && !r.Ahead(leader, prior0) ? prior0 : leader;
            var tallies = r.Tallies(moves).OrderByDescending(t => t.Place ?? t.Points).ToArray();
            return new(Decide(turn, prior, moves[pick]), tallies, r.Rounds, clock.ElapsedMilliseconds, done, moves[pick]);
        }
        var result = Run(new Known(turn), moves, limits, turn.Seed(), token, clock,
            progress == null ? null : r => progress(Report(r, false)));
        return Report(result, true);
    }

    /// <summary>Play out the given candidates and tally them, without the engine's prior. For tests and the simulator.</summary>
    public static Tally[] Evaluate(Situation turn, Candidate[] moves, Limits limits, ulong seed) =>
        Run(new Known(turn), moves, limits, seed, default, Stopwatch.StartNew(), null).Tallies(moves);

    // Points holds what decides: the rating with the standing known, raw points otherwise. Raw keeps the points for show.
    private sealed class Result(int candidates, bool placement)
    {
        public readonly List<double>[] Points = Enumerable.Range(0, candidates).Select(_ => new List<double>()).ToArray();
        public readonly double[] Raw = new double[candidates];
        public readonly int[] Wins = new int[candidates], DealIns = new int[candidates];
        private double Even => placement ? EvenRating : Lookahead.Even;
        public int Rounds => Points[0].Count;

        public double Mean(int c) => Rounds == 0 ? 0 : Points[c].Average();
        public int Leader => Enumerable.Range(0, Points.Length).MaxBy(Mean);

        // The paired difference a - b: its mean and standard error.
        public (double Mean, double Error) Diff(int a, int b)
        {
            int n = Rounds;
            if (n < 2) return (0, double.PositiveInfinity);
            double sum = 0, squares = 0;
            for (int i = 0; i < n; i++) { double d = Points[a][i] - Points[b][i]; sum += d; squares += d * d; }
            double mean = sum / n, variance = Math.Max(0, (squares - n * mean * mean) / (n - 1));
            return (mean, Math.Sqrt(variance / n));
        }

        public bool Ahead(int a, int b) { var (m, e) = Diff(a, b); return m - Z * e > 0; }

        // Every other candidate is clearly behind, or so close that more time would not matter.
        public bool Settled(int minimum)
        {
            if (Rounds < minimum) return false;
            int leader = Leader;
            for (int c = 0; c < Points.Length; c++)
            {
                if (c == leader) continue;
                var (m, e) = Diff(leader, c);
                if (m - Z * e <= 0 && m + Z * e >= Even) return false;
            }
            return true;
        }

        public Tally[] Tallies(Candidate[] moves) => moves.Select((m, c) => new Tally(m, Rounds, Rounds == 0 ? 0 : Raw[c] / Rounds,
            Rounds == 0 ? 0 : (double)Wins[c] / Rounds, Rounds == 0 ? 0 : (double)DealIns[c] / Rounds,
            placement ? Mean(c) : null)).ToArray();
    }

    private static Result Run(Known position, Candidate[] moves, Limits limits, ulong seed, CancellationToken token,
        Stopwatch clock, Action<Result>? progress)
    {
        var result = new Result(moves.Length, position.Standing != null);
        var pool = new ConcurrentBag<Playout>();
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, limits.Threads) };
        bool Over() => token.IsCancellationRequested || clock.ElapsedMilliseconds >= limits.Budget;
        while (result.Rounds < limits.Rounds && !Over())
        {
            int start = result.Rounds, size = Math.Min(Math.Max(1, limits.Batch), limits.Rounds - start);
            var points = new double[moves.Length, size];
            var raw = new double[moves.Length, size];
            var wins = new bool[moves.Length, size];
            var dealIns = new bool[moves.Length, size];
            bool cut = false;
            Parallel.For(0, size, parallel, (i, loop) =>
            {
                if (Over()) { cut = true; loop.Stop(); return; }
                var playout = pool.TryTake(out var p) ? p : new Playout(position);
                playout.Deal(Mix(seed, start + i));
                for (int c = 0; c < moves.Length; c++)
                {
                    raw[c, i] = playout.Play(moves[c], out wins[c, i], out dealIns[c, i]);
                    points[c, i] = position.Standing is { } standing ? playout.Rating(standing) : raw[c, i];
                }
                pool.Add(playout);
            });
            // A batch cut short is dropped whole, so a result depends only on how many batches finished.
            if (cut) break;
            for (int i = 0; i < size; i++)
                for (int c = 0; c < moves.Length; c++)
                {
                    result.Points[c].Add(points[c, i]);
                    result.Raw[c] += raw[c, i];
                    if (wins[c, i]) result.Wins[c]++;
                    if (dealIns[c, i]) result.DealIns[c]++;
                }
            progress?.Invoke(result);
            if (result.Settled(limits.MinRounds)) break;
        }
        return result;
    }

    private static ulong Mix(ulong seed, int round)
    {
        ulong z = seed + 0x9E3779B97F4A7C15UL * (ulong)(round + 1);
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }
}

/// <summary>What the look-ahead knows from the table, from the player's seat (0) with opponents 1..3 in turn order.</summary>
internal sealed class Known
{
    public readonly int[] Own = new int[34];
    public readonly bool[] Red = new bool[34];
    public readonly Meld[] Melds;
    public readonly int[] Unseen = new int[34], Seen = new int[34];
    public readonly int[] Sets = new int[4];
    public readonly bool[] Riichi = new bool[4];
    public readonly bool[][] Discarded = [new bool[34], new bool[34], new bool[34], new bool[34]];
    public readonly Opponent[] Others;
    public readonly int SeatWind, RoundWind, Dealer;
    public readonly int[] Dora;
    public readonly bool OwnTurn;
    public readonly int Offered, From, Wall;
    /// <summary>Where the match stands, when known (four scores); then each world is scored by the rating it leaves.</summary>
    public readonly Standing? Standing;
    /// <summary>Riichi sticks on the table before this decision, and the honba counter, for the winner's payment.</summary>
    public readonly int TableSticks, Honba;

    public Known(Situation turn)
    {
        foreach (var slot in turn.Slots)
        {
            Own[slot.Tile.Kind]++;
            if (slot.Tile.Red) Red[slot.Tile.Kind] = true;
        }
        Melds = turn.Sets;
        var seen = turn.Hand().Seen;
        for (int k = 0; k < 34; k++) { Seen[k] = Math.Min(4, seen[k]); Unseen[k] = 4 - Seen[k]; }
        Others = turn.Opponents ?? [];
        Sets[0] = Melds.Length;
        Riichi[0] = turn.Locked;
        foreach (int k in turn.OwnRiver) Discarded[0][k] = true;
        for (int j = 0; j < Others.Length && j < 3; j++)
        {
            Sets[j + 1] = Others[j].Sets;
            Riichi[j + 1] = Others[j].Riichi;
            foreach (int k in Others[j].River) Discarded[j + 1][k] = true;
        }
        SeatWind = turn.SeatWind;
        RoundWind = turn.RoundWind;
        Dealer = SeatWind is >= 0 and <= 3 ? (4 - SeatWind) % 4 : -1;
        Dora = turn.Bonus;
        if (turn.Standing is { Scores.Length: 4 } standing)
        {
            Standing = standing;
            Honba = Math.Max(0, standing.Honba);
            TableSticks = standing.Sticks ?? Riichi.Count(r => r);
        }
        OwnTurn = turn.Slots.Length % 3 == 2;
        Offered = turn.Offered;
        int[] lengths = [turn.OwnRiver.Length, .. Others.Select(o => o.River.Length)];
        // Chi is only offered on the left seat's discard. Otherwise the offered tile should be the last in its
        // discarder's river; failing that, guess by river length.
        var shown = Enumerable.Range(1, 3).Where(s => s - 1 < Others.Length && Others[s - 1].River is { Length: > 0 } r && r[^1] == Offered).ToArray();
        From = Array.IndexOf(turn.Options, Call.Chi) >= 0 ? 3 : shown.Length == 1 ? shown[0] : Dealer < 0 ? 3 : Discarder(lengths);
        // Live tiles left: 70 after the deal, one per discard (a claimed discard leaves the river, as its draw left the wall).
        int hidden = Unseen.Sum() - Enumerable.Range(1, 3).Sum(s => Math.Max(1, 13 - 3 * Sets[s]));
        Wall = Math.Clamp(Math.Min(70 - lengths.Sum() - (OwnTurn ? 1 : 0), hidden - 14 + Dora.Length), 0, 70);
    }

    // The seat whose discard is on offer: the last one, in turn order from the dealer, with the longest river.
    private int Discarder(int[] lengths)
    {
        int most = lengths.Skip(1).Max(), from = 3;
        for (int i = 0; i < 4; i++)
        {
            int seat = (Dealer + i) % 4;
            if (seat != 0 && lengths[seat] == most) from = seat;
        }
        return from;
    }

    public int Wind(int seat) => SeatWind is >= 0 and <= 3 ? (SeatWind + seat) % 4 : -1;
}

/// <summary>One worker's dealt world and the play-out of one candidate in it. Reused, so a play-out allocates almost nothing.</summary>
internal sealed class Playout(Known p)
{
    private readonly int[][] dealt = [new int[34], new int[34], new int[34], new int[34]];
    private readonly int[] wall = new int[136], pool = new int[34], temp = new int[34];
    private int wallCount;
    private ulong state;

    private readonly int[][] hands = [new int[34], new int[34], new int[34], new int[34]];
    private readonly bool[][] gone = [new bool[34], new bool[34], new bool[34], new bool[34]];
    private readonly bool[] riichi = new bool[4];
    private readonly int[] sets = new int[4];
    // Each seat's distance from ready between turns, kept up to date so most turns need one distance count.
    private readonly int[] distance = new int[4];
    private readonly List<Meld> melds = [];
    private int next, end, rinshan, sticks;
    private double delta;
    // Every seat's points won or lost in this hand, riichi sticks and honba included, for the standing; and whether
    // the dealer keeps the deal.
    private readonly int[] gains = new int[4], after = new int[4];
    private bool keeps;
    private bool won, dealtIn;
    // A ready hand kept quiet on purpose: the player does not declare later in this play-out.
    private bool quiet;

    private ulong Next()
    {
        ulong z = state += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    private int Below(int n) => (int)((Next() >> 33) % (ulong)n);
    private double Chance() => (Next() >> 11) * (1.0 / (1UL << 53));

    /// <summary>Deal the unseen tiles: the opponents' hands first, ready ones by the reading model, then the wall.</summary>
    public void Deal(ulong seed)
    {
        state = seed;
        Array.Copy(p.Unseen, pool, 34);
        // Riichi players first: their hands are the most constrained.
        Span<int> order = stackalloc int[3];
        int n = 0;
        for (int s = 1; s <= 3; s++) if (p.Riichi[s]) order[n++] = s;
        for (int s = 1; s <= 3; s++) if (!p.Riichi[s]) order[n++] = s;
        foreach (int seat in order)
        {
            Array.Clear(dealt[seat]);
            int size = Math.Max(1, 13 - 3 * p.Sets[seat]);
            var who = seat - 1 < p.Others.Length ? p.Others[seat - 1] : new Opponent([], 0, false);
            bool ready = Chance() < Defence.Ready(who);
            if (!(ready && Ready(seat, who, size))) Draw(dealt[seat], size);
        }
        wallCount = 0;
        for (int k = 0; k < 34; k++) for (int c = 0; c < pool[k]; c++) wall[wallCount++] = k;
        for (int i = wallCount - 1; i > 0; i--)
        {
            int j = Below(i + 1);
            (wall[i], wall[j]) = (wall[j], wall[i]);
        }
    }

    private void Draw(int[] hand, int size)
    {
        int total = 0;
        foreach (int c in pool) total += c;
        for (int i = 0; i < size && total > 0; i++, total--)
        {
            int r = Below(total), k = 0;
            while (r >= pool[k]) r -= pool[k++];
            pool[k]--;
            hand[k]++;
        }
    }

    // A ready hand built from sets and a pair, less one tile. Waits in the player's own river are rejected
    // (no riichi into furiten), and safer waits are kept less often, as the danger model rates them.
    private bool Ready(int seat, Opponent who, int size)
    {
        int groups = (size - 1) / 3;
        for (int attempt = 0; attempt < 24; attempt++)
        {
            Array.Clear(temp);
            bool ok = true;
            for (int g = 0; g < groups && ok; g++)
            {
                ok = false;
                for (int t = 0; t < 12 && !ok; t++)
                {
                    if (Below(100) < 65)
                    {
                        int a = Below(3) * 9 + Below(7);
                        if (pool[a] > temp[a] && pool[a + 1] > temp[a + 1] && pool[a + 2] > temp[a + 2])
                        { temp[a]++; temp[a + 1]++; temp[a + 2]++; ok = true; }
                    }
                    else
                    {
                        int k = Below(34);
                        if (pool[k] - temp[k] >= 3) { temp[k] += 3; ok = true; }
                    }
                }
            }
            if (!ok) continue;
            ok = false;
            for (int t = 0; t < 20 && !ok; t++)
            {
                int k = Below(34);
                if (pool[k] - temp[k] >= 2) { temp[k] += 2; ok = true; }
            }
            if (!ok) continue;
            int r = Below(size + 1), drop = 0;
            while (r >= temp[drop]) r -= temp[drop++];
            temp[drop]--;
            double danger = 0;
            bool furiten = false;
            for (int w = 0; w < 34 && !furiten; w++)
            {
                if (temp[w] >= 4) continue;
                temp[w]++;
                if (Shanten.Of(temp, p.Sets[seat]) == Shanten.Complete)
                {
                    if (p.Discarded[seat][w]) furiten = true;
                    else danger = Math.Max(danger, Defence.Danger(w, who, p.Seen, p.Dora));
                }
                temp[w]--;
            }
            if (furiten || danger <= 0 || Chance() >= danger / Defence.Typical) continue;
            for (int k = 0; k < 34; k++) { pool[k] -= temp[k]; dealt[seat][k] = temp[k]; }
            return true;
        }
        return false;
    }

    /// <summary>Play the hand to its end after <paramref name="move"/>. Returns the player's points won or lost.</summary>
    public double Play(Candidate move, out bool win, out bool dealIn)
    {
        Array.Copy(p.Own, hands[0], 34);
        for (int s = 1; s <= 3; s++) Array.Copy(dealt[s], hands[s], 34);
        for (int s = 0; s < 4; s++) { Array.Copy(p.Discarded[s], gone[s], 34); riichi[s] = p.Riichi[s]; sets[s] = p.Sets[s]; }
        melds.Clear();
        melds.AddRange(p.Melds);
        next = 0;
        end = Math.Min(p.Wall, wallCount);
        rinshan = wallCount - 1;
        sticks = 0;
        delta = 0;
        Array.Clear(gains);
        keeps = false;
        won = dealtIn = quiet = false;
        for (int s = 0; s < 4; s++) distance[s] = Shanten.Of(hands[s], sets[s]);
        bool over = Open(move, out int seat);
        while (!over)
        {
            if (next >= end) { Exhaust(); break; }
            over = Turn(seat, wall[next++], false);
            seat = (seat + 1) % 4;
        }
        win = won;
        dealIn = dealtIn;
        return delta;
    }

    // The candidate itself. Returns true when the hand already ended; seat is who draws next.
    private bool Open(Candidate move, out int seat)
    {
        seat = 1;
        int o = p.Offered;
        if (p.OwnTurn)
        {
            if (move.Action == Call.Kan && move.Kind >= 0)
            {
                Quad(move.Kind);
                return Replacement();
            }
            if (move.Kind < 0 || hands[0][move.Kind] == 0) return Discard(0, Choose(0, -1, -1, -1, int.MinValue));
            if (move.Action == Call.Riichi) Declare(0);
            hands[0][move.Kind]--;
            distance[0] = Shanten.Of(hands[0], Count(0));
            hands[0][move.Kind]++;
            quiet = move.Action == Call.Discard && distance[0] == 0;
            return Discard(0, move.Kind);
        }
        switch (move.Action)
        {
            case Call.Pon when o >= 0 && hands[0][o] >= 2:
                hands[0][o] -= 2;
                melds.Add(new(MeldKind.Pon, o));
                sets[0]++;
                return Discard(0, Choose(0, -1, o, -1, int.MinValue));
            case Call.Chi when o >= 0 && move.Low >= 0:
                for (int t = move.Low; t < move.Low + 3; t++) if (t != o) hands[0][t]--;
                melds.Add(new(MeldKind.Chi, move.Low));
                sets[0]++;
                int far = move.Low == o ? o + 3 : move.Low + 2 == o ? o - 3 : -1;
                if (far >= 0 && far / 9 != o / 9) far = -1;
                return Discard(0, Choose(0, -1, o, far, int.MinValue));
            case Call.Kan when o >= 0 && hands[0][o] >= 3:
                hands[0][o] -= 3;
                melds.Add(new(MeldKind.Kan, o));
                sets[0]++;
                return Replacement();
            default:
                seat = (p.From + 1) % 4;
                return false;
        }
    }

    private void Quad(int kind)
    {
        if (hands[0][kind] == 4)
        {
            hands[0][kind] = 0;
            melds.Add(new(MeldKind.Kan, kind, false));
            sets[0]++;
            return;
        }
        hands[0][kind]--;
        int i = melds.FindIndex(m => m.Kind == MeldKind.Pon && m.Tile == kind);
        if (i >= 0) melds[i] = melds[i] with { Kind = MeldKind.Kan };
    }

    // The replacement draw after the player's quad; the live wall gives up a tile to the dead wall.
    private bool Replacement()
    {
        end--;
        if (rinshan < end || rinshan < 0) { Exhaust(); return true; }
        return Turn(0, wall[rinshan--], true);
    }

    private int Count(int seat) => seat == 0 ? melds.Count : sets[seat];
    private bool Closed(int seat) => seat == 0 ? melds.TrueForAll(m => !m.Open) : sets[seat] == 0;

    private void Declare(int seat)
    {
        riichi[seat] = true;
        sticks++;
        if (seat == 0) delta -= 1000;
        gains[seat] -= 1000;
    }

    /// <summary>The expected rating change the last play-out leaves, from the standing before it.</summary>
    public double Rating(Standing standing)
    {
        for (int s = 0; s < 4; s++) after[s] = standing.Scores[s] + gains[s];
        return standing.Utility(after, standing.Left(after, keeps));
    }

    private int Pot => (p.TableSticks + sticks) * 1000;

    private bool Turn(int seat, int drawn, bool replacement)
    {
        var hand = hands[seat];
        hand[drawn]++;
        int whole = Shanten.Of(hand, Count(seat));
        if (whole == Shanten.Complete && Score(seat, drawn, true, replacement) is var points and > 0)
        {
            Tsumo(seat, points);
            return true;
        }
        return Discard(seat, Choose(seat, drawn, -1, -1, whole));
    }

    private bool Discard(int seat, int kind)
    {
        hands[seat][kind]--;
        gone[seat][kind] = true;
        for (int k = 1; k < 4; k++)
        {
            int other = (seat + k) % 4;
            var hand = hands[other];
            if (distance[other] != 0 || hand[kind] >= 4) continue;
            hand[kind]++;
            int points = Shanten.Of(hand, Count(other)) == Shanten.Complete && !Furiten(other, kind)
                ? Score(other, kind, false, false) : 0;
            hand[kind]--;
            if (points > 0) { Ron(other, seat, points); return true; }
        }
        return false;
    }

    // Any wait already in the seat's own river: the hand holds the winning tile when this is asked.
    private bool Furiten(int seat, int win)
    {
        var hand = hands[seat];
        bool dead = false;
        hand[win]--;
        for (int w = 0; w < 34 && !dead; w++)
        {
            if (!gone[seat][w] || hand[w] >= 4) continue;
            hand[w]++;
            dead = Shanten.Of(hand, Count(seat)) == Shanten.Complete;
            hand[w]--;
        }
        hand[win]++;
        return dead;
    }

    // What a complete hand pays, or 0 without a yaku. The player's own hand is scored exactly; an opponent's
    // called sets are not known, so an open hand pays an average amount for its sets.
    private int Score(int seat, int win, bool tsumo, bool replacement)
    {
        bool dealer = seat == p.Dealer;
        if (seat != 0 && sets[seat] > 0)
        {
            int open = 2000 + 1000 * sets[seat];
            return dealer ? open * 3 / 2 : open;
        }
        int red = 0;
        if (seat == 0)
            for (int k = 0; k < 34; k++) if (p.Red[k] && hands[0][k] > 0) red++;
        var result = Yakus.Score(hands[seat], seat == 0 ? melds : Array.Empty<Meld>(), new WinContext
        {
            WinTile = win,
            Tsumo = tsumo,
            Riichi = riichi[seat],
            LastTile = next >= end && !replacement,
            Rinshan = replacement,
            SeatWind = p.Wind(seat),
            RoundWind = p.RoundWind,
            Red = red,
            Dora = p.Dora,
        });
        return Scoring.Points(result, dealer);
    }

    private void Tsumo(int seat, int points)
    {
        keeps = seat == p.Dealer;
        for (int o = 0; o < 4; o++)
        {
            if (o == seat) continue;
            int share = ((seat == p.Dealer ? points / 3 : o == p.Dealer ? points / 2 : points / 4) + 99) / 100 * 100 + 100 * p.Honba;
            gains[o] -= share;
            gains[seat] += share;
        }
        gains[seat] += Pot;
        if (seat == 0) { delta += points + sticks * 1000; won = true; return; }
        delta -= seat == p.Dealer ? points / 3 : p.Dealer == 0 ? points / 2 : points / 4;
    }

    private void Ron(int winner, int from, int points)
    {
        keeps = winner == p.Dealer;
        gains[winner] += points + 300 * p.Honba + Pot;
        gains[from] -= points + 300 * p.Honba;
        if (winner == 0) { delta += points + sticks * 1000; won = true; }
        else if (from == 0) { delta -= points; dealtIn = true; }
    }

    private void Exhaust()
    {
        int ready = 0;
        bool own = false;
        for (int s = 0; s < 4; s++)
            if (distance[s] <= 0) { ready++; own |= s == 0; }
        if (ready is > 0 and < 4) delta += own ? 3000.0 / ready : -3000.0 / (4 - ready);
        if (ready is > 0 and < 4)
            for (int s = 0; s < 4; s++) gains[s] += distance[s] <= 0 ? 3000 / ready : -3000 / (4 - ready);
        keeps = p.Dealer >= 0 && distance[p.Dealer] <= 0;
    }

    /// <summary>
    /// The fast seat policy: after riichi the drawn tile goes; facing a riichi far from ready, the safest tile goes;
    /// otherwise the tile that keeps the hand closest, the least connected first. A closed ready hand declares riichi.
    /// Opponents keep the drawn tile only when it brings them closer (<paramref name="whole"/> is the distance with it).
    /// </summary>
    private int Choose(int seat, int drawn, int ban, int ban2, int whole)
    {
        var hand = hands[seat];
        if (riichi[seat] && drawn >= 0) return drawn;
        int count = Count(seat);
        bool threat = false;
        for (int s = 0; s < 4; s++) threat |= s != seat && riichi[s];
        if (threat && distance[seat] >= 2)
        {
            int pick = -1, safest = int.MaxValue;
            for (int k = 0; k < 34; k++)
            {
                if (hand[k] == 0 || k == ban || k == ban2) continue;
                int risk = 0;
                for (int s = 0; s < 4; s++)
                    if (s != seat && riichi[s] && !gone[s][k]) risk += Danger(k);
                int score = risk * 8 + (k == drawn ? 0 : 1);
                if (score < safest) { safest = score; pick = k; }
            }
            if (pick >= 0)
            {
                hand[pick]--;
                distance[seat] = Shanten.Of(hand, count);
                hand[pick]++;
                return pick;
            }
        }
        if (seat != 0 && drawn >= 0 && ban < 0 && whole >= distance[seat]) return Ready(seat, drawn, distance[seat]);
        Span<int> after = stackalloc int[34];
        int best = int.MaxValue;
        for (int k = 0; k < 34; k++)
        {
            after[k] = int.MaxValue;
            if (hand[k] == 0 || k == ban || k == ban2) continue;
            hand[k]--;
            after[k] = Shanten.Of(hand, count);
            hand[k]++;
            best = Math.Min(best, after[k]);
        }
        if (best == int.MaxValue)
        {
            // Every tile is banned: any tile at all.
            for (int k = 0; k < 34; k++)
                if (hand[k] > 0) { hand[k]--; distance[seat] = Shanten.Of(hand, count); hand[k]++; return k; }
        }
        int choice = -1, least = int.MaxValue;
        for (int k = 0; k < 34; k++)
        {
            if (after[k] != best) continue;
            int keep = Keep(seat, k);
            if (keep < least) { least = keep; choice = k; }
        }
        return Ready(seat, choice, best);
    }

    // Records the distance after the discard, and declares riichi on a closed ready hand while the wall allows.
    private int Ready(int seat, int discard, int after)
    {
        distance[seat] = after;
        if (!riichi[seat] && after == 0 && Closed(seat) && end - next >= 4 && !(seat == 0 && quiet)) Declare(seat);
        return discard;
    }

    private static int Danger(int k)
    {
        if (k >= 27) return 1;
        return (k % 9) switch { 0 or 8 => 2, 1 or 7 => 3, 2 or 6 => 4, _ => 5 };
    }

    // How much a tile holds the hand together: copies and neighbours, and bonus value for the player.
    private int Keep(int seat, int k)
    {
        var h = hands[seat];
        int keep = (h[k] - 1) * 4;
        if (k < 27)
        {
            int r = k % 9;
            if (r > 0) keep += h[k - 1] * 2;
            if (r < 8) keep += h[k + 1] * 2;
            if (r > 1) keep += h[k - 2];
            if (r < 7) keep += h[k + 2];
            if (r is not (0 or 8)) keep++;
        }
        if (seat == 0)
        {
            if (Array.IndexOf(p.Dora, k) >= 0) keep += 3;
            if (p.Red[k] && h[k] == 1) keep += 3;
        }
        return keep;
    }
}
