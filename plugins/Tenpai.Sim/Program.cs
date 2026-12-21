using Tenpai.Logic;
using Tenpai.Sim;

// Self-play under Doman rules (east round, riichi with ippatsu, red fives, open and closed quads, tenpai payments).
// Every seat asks a policy exactly what the plugin would be asked: the same Situation, options and slots.
int matches = args.Length > 0 && int.TryParse(args[0], out int m) ? m : 100;
int seed = args.Length > 1 && int.TryParse(args[1], out int s) ? s : 7;

// place=off plays without the standing (scores, hand, dealer, honba): the engine and look-ahead as before placement play.
bool place = !args.Contains("place=off");
IPolicy current = new Current(place: place), legacy = new Before(), plain = new Current(place: false);
if (args.Contains("search"))
{
    // The live look-ahead in seat 0 at a fixed number of dealt worlds per decision, against the engine alone.
    // budget=ms instead plays with the live limits (early stop, wall-clock budget) to measure the time per decision.
    int Arg(string name) => args.Select(a => a.StartsWith(name + "=") && int.TryParse(a[(name.Length + 1)..], out int r) ? r : 0).Max();
    int rounds = Arg("rounds") is > 0 and var given ? given : 128, budget = Arg("budget");
    var ahead = new Ahead(budget > 0 ? int.MaxValue : rounds, Math.Clamp(Environment.ProcessorCount / 2 - 1, 1, 4), budget > 0 ? budget : 600_000, place);
    if (budget == 0) Run("current, all four seats", [current, current, current, current]);
    // The three opponents never play for placement, so both arms meet the same table.
    Run(budget > 0 ? $"look-ahead ({budget} ms budget) in seat 0 against three current" : $"look-ahead ({rounds} worlds) in seat 0 against three current",
        [ahead, plain, plain, plain]);
    Console.WriteLine($"look-ahead: {ahead.Searches} searched decisions, {ahead.Changed} changed from the engine, " +
        $"{ahead.Millis / Math.Max(1, ahead.Searches):F0} ms average, {ahead.Slowest} ms slowest, {ahead.Worlds / Math.Max(1, ahead.Searches)} worlds average, {ahead.Capped} used the whole budget");
    return;
}
if (args.Contains("offence")) { var o = new Current(false, place); Run("current without defence", [o, o, o, o]); }
if (!args.Contains("h2h"))
{
    Run("current, all four seats", [current, current, current, current]);
    Run("legacy, all four seats", [legacy, legacy, legacy, legacy]);
    // The same engine with and without the standing: the only seat-0 difference is placement play.
    if (place) Run("current with the standing in seat 0 against three without", [current, plain, plain, plain]);
}
Run("current in seat 0 against three legacy", [current, legacy, legacy, legacy]);

void Run(string name, IPolicy[] seats)
{
    var stats = new Stats();
    var rng = new Random(seed);
    var clock = System.Diagnostics.Stopwatch.StartNew();
    for (int i = 0; i < matches; i++) Match.Play(seats, rng, stats, i % 4);
    Console.WriteLine($"{name}: {stats.Matches} matches, {stats.Hands} hands, seed {seed}, placement play {(place ? "on" : "off")}, {clock.Elapsed.TotalSeconds:F1}s");
    Console.WriteLine($"  draws {100.0 * stats.Draws / stats.Hands:F1}%, avg win {(stats.Wins.Sum() == 0 ? 0 : stats.WinPoints / stats.Wins.Sum())} points");
    Console.WriteLine("  seat  win%  deal-in%  riichi%  call%  avg place  ±s.e.  avg score  stuck");
    for (int seat = 0; seat < 4; seat++)
        Console.WriteLine($"  {seat,4}  {100.0 * stats.Wins[seat] / stats.Hands,4:F1}  {100.0 * stats.DealIns[seat] / stats.Hands,8:F1}  " +
            $"{100.0 * stats.Riichis[seat] / stats.Hands,7:F1}  {100.0 * stats.Calls[seat] / stats.Hands,5:F1}  " +
            $"{(double)stats.Places[seat] / stats.Matches,9:F2}  {Error(stats, seat),5:F2}  {stats.Scores[seat] / stats.Matches,9}  {stats.Manual[seat],5}");
    Console.WriteLine();
}

// The standard error of a seat's average place.
static double Error(Stats stats, int seat)
{
    double n = stats.Matches, mean = stats.Places[seat] / n;
    return n < 2 ? 0 : Math.Sqrt(Math.Max(0, stats.PlaceSquares[seat] / n - mean * mean) / (n - 1));
}

namespace Tenpai.Sim
{
    internal sealed class Stats
    {
        public int Matches, Hands, Draws;
        public long WinPoints;
        public readonly int[] Wins = new int[4], DealIns = new int[4], Riichis = new int[4], Calls = new int[4], Places = new int[4], Manual = new int[4];
        public readonly long[] PlaceSquares = new long[4];
        public readonly long[] Scores = new long[4];
    }

    /// <summary>What one seat sees when it must decide. Slot i holds tile id Ids[i]; the drawn tile is slot 13.</summary>
    internal sealed record View(int[] Ids, bool Drawn, bool[] Enabled, int[] Visible, int[] OwnRiver, int[][] Threats,
        Opponent[] Opponents, int[] Dora, Call[] Options, bool Locked, int Offered, Meld[] Melds, int SeatWind, Standing? Standing = null)
    {
        public Slot[] Slots => Ids.Select((id, i) => new Slot(Drawn && i == Ids.Length - 1 ? 13 : i, Tiles.Icon(id), Enabled[i])).ToArray();
    }

    internal readonly record struct Choice(Call Action, int Index = -1, int Low = -1);

    internal interface IPolicy { Choice Decide(View view); }

    internal sealed class Current(bool defence = true, bool place = true) : IPolicy
    {
        public Choice Decide(View v)
        {
            var turn = new Situation(v.Slots, v.Visible, v.OwnRiver, v.Threats, v.Dora, v.Options, v.Locked, v.Offered,
                Melds: v.Melds, SeatWind: v.SeatWind, Opponents: defence ? v.Opponents : [], Standing: place ? v.Standing : null);
            var plan = Placement.Choose(turn);
            return new(plan.Action, plan.Moves.Length > 0 ? plan.Moves[0].Index : -1, plan.Low);
        }
    }

    internal sealed class Ahead(int rounds, int threads, long budget, bool place = true) : IPolicy
    {
        public int Searches, Changed, Capped;
        public long Worlds;
        public long Millis, Slowest;

        public Choice Decide(View v)
        {
            var turn = new Situation(v.Slots, v.Visible, v.OwnRiver, v.Threats, v.Dora, v.Options, v.Locked, v.Offered,
                Melds: v.Melds, SeatWind: v.SeatWind, Opponents: v.Opponents, Standing: place ? v.Standing : null);
            var prior = Placement.Choose(turn);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var look = Lookahead.Think(turn, prior, new Limits(Rounds: rounds, Threads: threads, Budget: budget));
            if (look.Rounds > 0)
            {
                Searches++;
                Millis += clock.ElapsedMilliseconds;
                Slowest = Math.Max(Slowest, clock.ElapsedMilliseconds);
                if (clock.ElapsedMilliseconds >= budget - 100) Capped++;
                if (!ReferenceEquals(look.Choice, prior)) Changed++;
                Worlds += look.Rounds;
            }
            var plan = look.Choice;
            return new(plan.Action, plan.Moves.Length > 0 ? plan.Moves[0].Index : -1, plan.Low);
        }
    }

    internal sealed class Before : IPolicy
    {
        public Choice Decide(View v)
        {
            var turn = new Tenpai.Sim.Legacy.Situation(v.Slots, v.Visible, v.OwnRiver, v.Threats, v.Dora, v.Options, v.Locked,
                v.Offered, DragonSet: v.Melds.Any(m => m.Kind != MeldKind.Chi && m.Tile >= 31));
            var plan = Tenpai.Sim.Legacy.Decision.Choose(turn);
            // The old chi took the only sequence it allowed; find it again.
            int low = -1;
            if (plan.Action == Call.Chi)
                for (int l = v.Offered - 2; l <= v.Offered; l++)
                    if (l >= 0 && l / 9 == v.Offered / 9 && (l + 2) / 9 == v.Offered / 9 && l + 2 < 27 &&
                        Enumerable.Range(l, 3).Where(t => t != v.Offered).All(t => v.Ids.Any(id => id / 4 == t))) { low = l; break; }
            return new(plan.Action, plan.Moves.Length > 0 ? plan.Moves[0].Index : -1, low);
        }
    }

    internal static class Tiles
    {
        public static int Kind(int id) => id / 4;
        public static bool Red(int id) => id % 4 == 0 && id / 4 is 4 or 13 or 22;
        public static int Icon(int id) => Red(id) ? 76075 + id / 4 / 9 : 76041 + id / 4;
    }

    internal sealed class Player
    {
        public List<int> Hand = [];
        public List<Meld> Melds = [];
        public int RedInMelds;
        public List<int> River = [];      // what stays visible in front of the player
        public List<int> Discards = [];   // everything the player discarded, for furiten
        public bool Riichi, Ippatsu;
        public int RiichiAt = -1;          // index of the riichi tile in River
        public int[] Marks = [];           // every player's discard count when this player declared riichi
        public int[] Counts => Kind.Counts(Hand.Select(Tiles.Kind));
    }

    internal static class Match
    {
        public static void Play(IPolicy[] seats, Random rng, Stats stats, int rotate)
        {
            int[] scores = [25000, 25000, 25000, 25000];
            int dealer = 0, dealerships = 1, sticks = 0, hands = 0, honba = 0;
            // Policies rotate through the physical seats so no policy always deals first.
            IPolicy[] at = Enumerable.Range(0, 4).Select(i => seats[(i + rotate) % 4]).ToArray();
            int Owner(int seat) => (seat + rotate) % 4;
            while (dealerships <= 4 && hands < 16)
            {
                var result = new Deal(at, rng, dealer, scores, sticks, honba, dealerships - 1).Play();
                hands++;
                stats.Hands++;
                for (int p = 0; p < 4; p++)
                {
                    scores[p] += result.Deltas[p];
                    if (result.Riichi[p]) stats.Riichis[Owner(p)]++;
                    if (result.Called[p]) stats.Calls[Owner(p)]++;
                    stats.Manual[Owner(p)] += result.Manual[p];
                }
                sticks = result.Sticks;
                if (result.Winner < 0) stats.Draws++;
                else
                {
                    stats.Wins[Owner(result.Winner)]++;
                    stats.WinPoints += result.Points;
                    if (result.DealIn >= 0) stats.DealIns[Owner(result.DealIn)]++;
                }
                if (scores.Any(x => x < 0)) break;
                // Honba: up on a kept deal or a draw, back to zero when another player wins.
                honba = result.DealerKeeps || result.Winner < 0 ? honba + 1 : 0;
                // Agariyame: the dealer of the last hand who keeps the deal while first ends the match. Ties go to the
                // seat that dealt first, seat 0.
                if (dealerships == 4 && result.DealerKeeps &&
                    Enumerable.Range(0, 4).All(p => p == dealer || scores[p] < scores[dealer] || scores[p] == scores[dealer] && p > dealer)) break;
                if (!result.DealerKeeps) { dealer = (dealer + 1) % 4; dealerships++; }
            }
            var order = Enumerable.Range(0, 4).OrderByDescending(p => scores[p]).ToArray();
            for (int place = 0; place < 4; place++)
            {
                stats.Places[Owner(order[place])] += place + 1;
                stats.PlaceSquares[Owner(order[place])] += (place + 1) * (place + 1);
            }
            for (int p = 0; p < 4; p++) stats.Scores[Owner(p)] += scores[p];
            stats.Matches++;
        }
    }

    internal sealed record Outcome(int[] Deltas, int Winner, int DealIn, int Points, bool DealerKeeps, int Sticks, bool[] Riichi, bool[] Called, int[] Manual);

    internal sealed class Deal(IPolicy[] seats, Random rng, int dealer, int[] scores, int sticks, int honba = 0, int hand = 0)
    {
        private readonly Player[] players = [new(), new(), new(), new()];
        private readonly int[] wall = Enumerable.Range(0, 136).OrderBy(_ => rng.Next()).ToArray();
        private int next, liveEnd = 122, rinshan = 135;
        private readonly List<int> indicators = [];
        private readonly int[] deltas = new int[4];
        private readonly bool[] called = new bool[4], riichi = new bool[4];
        private readonly int[] manual = new int[4];

        private int Wind(int seat) => (seat - dealer + 4) % 4;
        private int[] Dora => indicators.Select(i => Kind.After(i / 4)).ToArray();

        public Outcome Play()
        {
            indicators.Add(wall[130]);
            for (int n = 0; n < 13; n++) for (int k = 0; k < 4; k++) players[(dealer + k) % 4].Hand.Add(wall[next++]);
            int turn = dealer;
            int? pending = null; // a tile drawn by the current seat; null after a call
            pending = wall[next++];
            bool rinshanDraw = false;
            while (true)
            {
                var p = players[turn];
                int discard;
                if (pending is { } drawn)
                {
                    p.Hand.Add(drawn);
                    var own = OwnTurn(turn, drawn, rinshanDraw);
                    rinshanDraw = false;
                    if (own.Win is { } w) return w;
                    if (own.Quad) { pending = DrawReplacement(); rinshanDraw = true; continue; }
                    discard = own.Discard;
                }
                else discard = AfterCall(turn);

                p.Hand.Remove(discard);
                p.River.Add(discard / 4);
                p.Discards.Add(discard / 4);
                // Ron, then pon or open quad from anyone, then chi from the next seat.
                var answer = Answers(turn, discard);
                if (answer.Win is { } ron) return ron;
                if (answer.Caller >= 0)
                {
                    foreach (var pl in players) pl.Ippatsu = false;
                    p.River.RemoveAt(p.River.Count - 1);
                    if (p.RiichiAt == p.River.Count) p.RiichiAt = -1;
                    var c = players[answer.Caller];
                    called[answer.Caller] = true;
                    int kind = discard / 4;
                    int[] used = answer.Call == Call.Chi
                        ? Enumerable.Range(answer.Low, 3).Where(t => t != kind).ToArray()
                        : Enumerable.Repeat(kind, answer.Call == Call.Kan ? 3 : 2).ToArray();
                    foreach (int t in used)
                    {
                        int id = c.Hand.Where(x => x / 4 == t).OrderBy(Tiles.Red).First();
                        c.Hand.Remove(id);
                        if (Tiles.Red(id)) c.RedInMelds++;
                    }
                    if (Tiles.Red(discard)) c.RedInMelds++;
                    c.Melds.Add(answer.Call switch
                    {
                        Call.Chi => new(MeldKind.Chi, answer.Low),
                        Call.Pon => new(MeldKind.Pon, kind),
                        _ => new(MeldKind.Kan, kind),
                    });
                    turn = answer.Caller;
                    if (answer.Call == Call.Kan) { pending = DrawReplacement(); rinshanDraw = true; }
                    else pending = null;
                    continue;
                }
                if (next >= liveEnd) return Exhausted();
                turn = (turn + 1) % 4;
                pending = wall[next++];
            }
        }

        private int DrawReplacement()
        {
            liveEnd--;
            indicators.Add(wall[130 - 2 * indicators.Count]);
            return wall[rinshan--];
        }

        private View ViewFor(int seat, int[] ids, bool drawn, Call[] options, int offered, bool[]? enabled = null)
        {
            var p = players[seat];
            List<int> visible = [.. indicators.Select(i => i / 4)];
            foreach (var pl in players)
            {
                visible.AddRange(pl.River);
                foreach (var meld in pl.Melds) visible.AddRange(meld.Tiles);
            }
            var others = Enumerable.Range(1, 3).Select(k => players[(seat + k) % 4]).ToArray();
            return new View(ids, drawn, enabled ?? ids.Select(_ => true).ToArray(), visible.ToArray(), p.Discards.ToArray(),
                others.Where(o => o.Riichi).Select(o => o.River.ToArray()).ToArray(),
                Enumerable.Range(1, 3).Select(k => (Seat: (seat + k) % 4, P: players[(seat + k) % 4])).Select(o => new Opponent(o.P.River.ToArray(), o.P.Melds.Count, o.P.Riichi,
                    o.Seat == dealer, o.P.RiichiAt, o.P.Riichi ? players.Where(x => x != o.P).SelectMany(x => x.Discards.Skip(o.P.Marks[Array.IndexOf(players, x)])).ToArray() : null,
                    o.P.Melds.Sum(m => m.Tiles.Count(Dora.Contains)), o.P.Melds.Count(m => m.Kind != MeldKind.Chi && (m.Tile >= 31 || m.Tile == 27 || m.Tile == 27 + Wind(o.Seat))))).ToArray(),
                Dora, options, p.Riichi, offered, p.Melds.ToArray(), Wind(seat), StandingFor(seat));
        }

        // The match as the seat sees it: its own score first, then the others in turn order, riichi sticks paid this hand
        // already taken off.
        private Standing StandingFor(int seat) => new(Enumerable.Range(0, 4).Select(k => scores[(seat + k) % 4] + deltas[(seat + k) % 4]).ToArray(),
            (dealer - seat + 4) % 4, hand, EastOnly: true, Honba: honba, Sticks: sticks);

        private WinContext Context(int seat, int win, bool tsumo, bool rinshanWin, int extraRed) => new()
        {
            WinTile = win,
            Tsumo = tsumo,
            Riichi = players[seat].Riichi,
            Ippatsu = players[seat].Ippatsu,
            LastTile = next >= liveEnd && !rinshanWin,
            Rinshan = rinshanWin,
            SeatWind = Wind(seat),
            RoundWind = 0,
            Red = players[seat].Hand.Count(Tiles.Red) + players[seat].RedInMelds + extraRed,
            Dora = Dora,
        };

        private (Outcome? Win, bool Quad, int Discard) OwnTurn(int seat, int drawn, bool rinshanDraw)
        {
            var p = players[seat];
            var counts = p.Counts;
            List<Call> options = [];
            var win = Yakus.Score(counts, p.Melds, Context(seat, drawn / 4, true, rinshanDraw, 0));
            bool closed = p.Melds.All(m => !m.Open);
            bool canRiichi = !p.Riichi && closed && scores[seat] >= 1000 && liveEnd - next >= 4 &&
                Enumerable.Range(0, 34).Any(k => counts[k] > 0 && ReadyWithout(counts, k, p.Melds.Count));
            bool quad = liveEnd - next > 0 && indicators.Count < 5 &&
                (counts.Any(n => n == 4) || p.Melds.Any(m => m.Kind == MeldKind.Pon && counts[m.Tile] >= 1));
            if (canRiichi) options.Add(Call.Riichi);
            if (quad) options.Add(Call.Kan);
            if (win is { Valid: true }) options.Add(Call.Tsumo);
            if (options.Count > 0) options.Add(Call.Pass);

            var ids = p.Hand.Where(id => id != drawn).OrderBy(id => id).Append(drawn).ToArray();
            var choice = seats[seat].Decide(ViewFor(seat, ids, true, options.ToArray(), -1));
            if (choice.Action == Call.Tsumo && win is { Valid: true }) return (Tsumo(seat, win), false, 0);
            if (choice.Action == Call.Kan && quad && TakeQuad(p)) return (null, true, 0);
            if (choice.Action == Call.Manual) manual[seat]++;
            if (choice.Action == Call.Riichi && canRiichi)
            {
                int cut = choice.Index >= 0 ? ids[choice.Index] : drawn;
                var after = (int[])counts.Clone();
                after[cut / 4]--;
                if (Shanten.Of(after, p.Melds.Count) == 0)
                {
                    p.Riichi = p.Ippatsu = riichi[seat] = true;
                    (p.RiichiAt, p.Marks) = (p.River.Count, players.Select(x => x.Discards.Count).ToArray());
                    deltas[seat] -= 1000;
                    sticks++;
                    return (null, false, cut);
                }
            }
            else if (p.Ippatsu) p.Ippatsu = false;
            if (p.Riichi) return (null, false, drawn);
            return (null, false, choice.Index >= 0 && choice.Action != Call.Manual ? ids[choice.Index] : drawn);
        }

        private static bool ReadyWithout(int[] counts, int kind, int melds)
        {
            counts[kind]--;
            bool ready = Shanten.Of(counts, melds) <= 0;
            counts[kind]++;
            return ready;
        }

        private bool TakeQuad(Player p)
        {
            var counts = p.Counts;
            int closedKind = Array.FindIndex(counts, n => n == 4);
            if (closedKind >= 0)
            {
                foreach (var id in p.Hand.Where(x => x / 4 == closedKind).ToArray()) { p.Hand.Remove(id); if (Tiles.Red(id)) p.RedInMelds++; }
                p.Melds.Add(new(MeldKind.Kan, closedKind, false));
                return true;
            }
            int index = p.Melds.FindIndex(m => m.Kind == MeldKind.Pon && counts[m.Tile] >= 1);
            if (index < 0) return false;
            int added = p.Hand.First(x => x / 4 == p.Melds[index].Tile);
            p.Hand.Remove(added);
            if (Tiles.Red(added)) p.RedInMelds++;
            p.Melds[index] = p.Melds[index] with { Kind = MeldKind.Kan };
            return true;
        }

        private int AfterCall(int seat)
        {
            var p = players[seat];
            var ids = p.Hand.OrderBy(id => id).ToArray();
            var last = p.Melds[^1];
            // The game forbids discarding the called kind straight away.
            var enabled = ids.Select(id => last.Kind == MeldKind.Chi ? true : id / 4 != last.Tile).ToArray();
            if (!enabled.Any(e => e)) enabled = ids.Select(_ => true).ToArray();
            var choice = seats[seat].Decide(ViewFor(seat, ids, false, [], -1, enabled));
            if (choice.Action == Call.Manual) manual[seat]++;
            int index = choice.Index >= 0 && enabled[choice.Index] ? choice.Index : Array.IndexOf(enabled, true);
            return ids[index];
        }

        private (Outcome? Win, int Caller, Call Call, int Low) Answers(int from, int discard)
        {
            int kind = discard / 4;
            (int Seat, Call Call, int Low)? best = null;
            for (int k = 1; k < 4; k++)
            {
                int seat = (from + k) % 4;
                var p = players[seat];
                var counts = p.Counts;
                counts[kind]++;
                var win = Yakus.Score(counts, p.Melds, Context(seat, kind, false, false, Tiles.Red(discard) ? 1 : 0));
                counts[kind]--;
                bool furiten = Calls.Waits(new Tenpai.Logic.Hand(counts, p.Melds.ToArray(), counts)).Intersect(p.Discards).Any();
                List<Call> options = [];
                bool live = liveEnd - next > 0;
                if (!p.Riichi && live)
                {
                    if (counts[kind] >= 2) options.Add(Call.Pon);
                    if (k == 1 && kind < 27 && Enumerable.Range(kind - 2, 3).Any(l => l >= 0 && l / 9 == kind / 9 && (l + 2) / 9 == kind / 9 &&
                        l + 2 < 27 && Enumerable.Range(l, 3).Where(t => t != kind).All(t => counts[t] > 0))) options.Add(Call.Chi);
                    if (counts[kind] >= 3 && indicators.Count < 5) options.Add(Call.Kan);
                }
                // The game offers only a valid ron; furiten rons are never offered.
                if (win is { Valid: true } && !furiten) options.Add(Call.Ron);
                if (options.Count == 0) continue;
                options.Add(Call.Pass);
                var ordered = options.OrderBy(c => c switch { Call.Pon => 1, Call.Chi => 2, Call.Kan => 3, Call.Ron => 5, _ => 9 }).ToArray();
                var ids = p.Hand.OrderBy(id => id).ToArray();
                var choice = seats[seat].Decide(ViewFor(seat, ids, false, ordered, kind));
                if (choice.Action == Call.Manual) manual[seat]++;
                if (choice.Action == Call.Ron && win is { Valid: true }) return (Ron(seat, from, win), -1, Call.Pass, -1);
                if (best == null && choice.Action is Call.Pon or Call.Kan && ordered.Contains(choice.Action)) best = (seat, choice.Action, -1);
                if (choice.Action == Call.Chi && k == 1 && ordered.Contains(Call.Chi) && choice.Low >= 0) best ??= (seat, Call.Chi, choice.Low);
            }
            return best is { } b ? (null, b.Seat, b.Call, b.Low) : (null, -1, Call.Pass, -1);
        }

        private Outcome Tsumo(int seat, Win win)
        {
            int points = Scoring.Points(win, seat == dealer);
            for (int o = 0; o < 4; o++)
            {
                if (o == seat) continue;
                int share = (seat == dealer ? Up(points / 3) : o == dealer ? Up(points / 2) : Up(points / 4)) + 100 * honba;
                deltas[o] -= share;
                deltas[seat] += share;
            }
            deltas[seat] += sticks * 1000;
            return new(deltas, seat, -1, points, seat == dealer, 0, riichi, called, manual);
        }

        private Outcome Ron(int seat, int from, Win win)
        {
            int points = Scoring.Points(win, seat == dealer);
            deltas[seat] += points + 300 * honba + sticks * 1000;
            deltas[from] -= points + 300 * honba;
            return new(deltas, seat, from, points, seat == dealer, 0, riichi, called, manual);
        }

        private Outcome Exhausted()
        {
            var ready = players.Select(pl => Shanten.Of(pl.Counts, pl.Melds.Count) <= 0).ToArray();
            int count = ready.Count(r => r);
            if (count is > 0 and < 4)
                for (int o = 0; o < 4; o++) deltas[o] += ready[o] ? 3000 / count : -3000 / (4 - count);
            return new(deltas, -1, -1, 0, ready[dealer], sticks, riichi, called, manual);
        }

        private static int Up(int points) => (points + 99) / 100 * 100;
    }
}
