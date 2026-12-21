namespace Tenpai.Logic;

/// <summary>
/// What the table shows of one opponent: their river in order, how many sets they called, and riichi. The rest is
/// optional and safe when unread: whether they deal, where their riichi tile sits in <paramref name="River"/> (-1 when
/// unknown), the tiles anyone else discarded since their riichi without a ron (furiten for them), and how many bonus
/// tiles and value-tile sets show in their calls.
/// </summary>
internal sealed record Opponent(int[] River, int Sets, bool Riichi, bool Dealer = false, int RiichiAt = -1,
    int[]? Passed = null, int Dora = 0, int ValueSets = 0)
{
    /// <summary>A tile this opponent cannot win on by ron: their own discard, or one let by since their riichi.</summary>
    public bool Furiten(int tile) =>
        Array.IndexOf(River, tile) >= 0 || Riichi && Passed != null && Array.IndexOf(Passed, tile) >= 0;

    /// <summary>The riichi was declared on their last discard, so the ippatsu round is still open.</summary>
    public bool Ippatsu => Riichi && RiichiAt >= 0 && RiichiAt == River.Length - 1;

    /// <summary>The kind of their riichi tile, -1 when unknown.</summary>
    public int RiichiTile => Riichi && RiichiAt >= 0 && RiichiAt < River.Length ? River[RiichiAt] : -1;
}

/// <summary>
/// Opponent reading and deal-in risk. <see cref="Ready"/> estimates how likely an opponent is ready from riichi,
/// called sets and the turn; <see cref="Danger"/> is the chance a tile deals in to a ready
/// opponent from genbutsu, suji, no-chance walls and copies seen. Rough first-order numbers, tuned with the simulator.
/// </summary>
internal static class Defence
{
    /// <summary>
    /// Average points lost on a deal-in: 6,000 for a riichi, ×1.3 on its ippatsu turn; an open hand 2,000 to 3,900 by its
    /// calls; 1,000 more for every bonus tile and value-tile set its calls show; the dealer pays out half again.
    /// </summary>
    public static int Loss(Opponent who)
    {
        double loss = who.Riichi ? 6000 * (who.Ippatsu ? 1.3 : 1)
            : who.Sets switch { <= 0 => 3900, 1 => 2000, 2 => 2900, _ => 3900 };
        loss += 1000 * (who.Dora + (who.Riichi ? 0 : who.ValueSets));
        return (int)Math.Round(loss * (who.Dealer ? 1.5 : 1));
    }

    /// <summary>
    /// How likely the opponent is ready: certain after riichi; by calls and turn otherwise, from Houou tenpai rates at
    /// turns 6, 9, 12 and 15 (straight lines between, from nothing at the first discard, flat after turn 15). A quiet
    /// closed hand gives too little away to read.
    /// </summary>
    public static double Ready(Opponent who)
    {
        if (who.Riichi) return 1;
        if (who.Sets <= 0) return 0;
        double[] rates = ReadyRates[Math.Min(3, who.Sets) - 1];
        double turn = who.River.Length;
        if (turn <= 6) return rates[0] * turn / 6;
        if (turn >= 15) return rates[3];
        int step = (int)((turn - 6) / 3);
        return rates[step] + (rates[step + 1] - rates[step]) * ((turn - 6 - 3 * step) / 3);
    }

    private static readonly double[][] ReadyRates = [[0.08, 0.20, 0.35, 0.45], [0.20, 0.40, 0.55, 0.65], [0.45, 0.65, 0.80, 0.85]];

    /// <summary>The largest table value before modifiers (a live middle tile against a riichi).</summary>
    public const double Typical = 0.139;

    /// <summary>
    /// The chance that <paramref name="tile"/> deals in to <paramref name="who"/> once they are ready. Averages against a
    /// riichi from riichi.wiki (suji, half-suji, non-suji by rank; honours by copies seen, the hand's own included),
    /// then the reading modifiers: no-chance walls, one-chance, sotogawa, the riichi tile's neighbours, bonus tiles
    /// and the turn. Allocation-free: the look-ahead calls it while dealing.
    /// </summary>
    public static double Danger(int tile, Opponent who, int[] seen, int[]? dora = null)
    {
        if (who.Furiten(tile)) return 0;
        int turn = who.River.Length;
        double late = 1 + LateGrowth * Math.Max(0, turn - 9);
        double bonus = dora != null && Array.IndexOf(dora, tile) >= 0 ? DoraFactor : 1;
        if (tile >= 27)
            return seen[tile] switch { >= 4 => 0, 3 => 0.003, 2 => 0.022, _ => 0.049 } * late * bonus;

        int rank = tile % 9 + 1;
        // The two-sided shapes that wait on this tile: one below (rank-2, rank-1) and one above (rank+1, rank+2).
        bool hasBelow = rank >= 4, hasAbove = rank <= 6;
        bool sujiBelow = hasBelow && who.Furiten(tile - 3), sujiAbove = hasAbove && who.Furiten(tile + 3);
        bool deadBelow = hasBelow && (seen[tile - 2] >= 4 || seen[tile - 1] >= 4);
        bool deadAbove = hasAbove && (seen[tile + 1] >= 4 || seen[tile + 2] >= 4);
        bool liveBelow = hasBelow && !sujiBelow && !deadBelow, liveAbove = hasAbove && !sujiAbove && !deadAbove;
        int sides = (hasBelow ? 1 : 0) + (hasAbove ? 1 : 0), live = (liveBelow ? 1 : 0) + (liveAbove ? 1 : 0);
        double danger;
        if (live == 0)
        {
            double suji = rank switch { 1 or 9 => 0.019, 2 or 8 => 0.040, 3 or 7 => 0.056, _ => 0.024 };
            double wall = rank switch { 1 or 9 => 0.015, 2 or 8 => 0.020, 3 or 7 => 0.025, _ => 0.030 };
            // No chance and suji do not stack: a tile covered by both is as safe as the safer of the two.
            danger = !(deadBelow || deadAbove) ? suji : sujiBelow || sujiAbove ? Math.Min(suji, wall) : wall;
        }
        else
        {
            danger = sides == 2 && live == 1 ? 0.081
                : rank switch { 1 or 9 => 0.080, 2 or 8 => 0.092, 3 or 7 => 0.101, _ => Typical };
            // One chance: every live shape needs a kind with three copies showing. Safer early, about regular late.
            bool oneBelow = liveBelow && (seen[tile - 2] >= 3 || seen[tile - 1] >= 3);
            bool oneAbove = liveAbove && (seen[tile + 1] >= 3 || seen[tile + 2] >= 3);
            if (oneBelow == liveBelow && oneAbove == liveAbove)
            {
                double fade = Math.Clamp((turn - 6) / 9.0, 0, 1);
                double early = live == 2 ? DoubleOneChance : OneChance;
                danger *= early + (1 - early) * fade;
            }
            if (Sotogawa(tile, rank, who.River)) danger *= SotogawaFactor;
        }
        int riichiTile = who.RiichiTile;
        if (riichiTile is >= 0 and < 27 && riichiTile / 9 == tile / 9 && Math.Abs(riichiTile - tile) <= 3) danger *= MatagiFactor;
        return danger * late * bonus;
    }

    // Sotogawa: a 2-4 (6-8) among the first six discards makes the tiles up to two outside it safer; an early 5 does not.
    private static bool Sotogawa(int tile, int rank, int[] river)
    {
        for (int i = 0; i < Math.Min(6, river.Length); i++)
        {
            int d = river[i];
            if (d >= 27 || d / 9 != tile / 9) continue;
            int r = d % 9 + 1, gap = r - rank;
            if (rank <= 3 && r is >= 2 and <= 4 && gap is 1 or 2) return true;
            if (rank >= 7 && r is >= 6 and <= 8 && gap is -1 or -2) return true;
        }
        return false;
    }

    private const double LateGrowth = 0.03, DoraFactor = 1.5, OneChance = 0.7, DoubleOneChance = 0.5,
        SotogawaFactor = 0.6, MatagiFactor = 1.3;

    /// <summary>The chance that discarding <paramref name="tile"/> deals in to anyone.</summary>
    public static double Risk(int tile, IEnumerable<Opponent> opponents, int[] seen, int[]? dora = null)
    {
        double safe = 1;
        foreach (var who in opponents) safe *= 1 - Ready(who) * Danger(tile, who, seen, dora);
        return 1 - safe;
    }

    /// <summary>The points discarding <paramref name="tile"/> is expected to cost in deal-ins.</summary>
    public static double Cost(int tile, IEnumerable<Opponent> opponents, int[] seen, int[]? dora = null) =>
        opponents.Sum(who => Ready(who) * Danger(tile, who, seen, dora) * Loss(who));

    /// <summary>An opponent this likely to be ready is played against with the push/fold rules.</summary>
    public const double ThreatLevel = 0.5;

    /// <summary>Below this an opponent leaves the hand's own order alone (tuned in self-play: lower costs wins and draws).</summary>
    public const double WatchLevel = 0.2;

    /// <summary>Suji-level danger: below this a tile counts as safe enough to fold with or to go round with.</summary>
    public const double SafeLevel = 0.05;

    /// <summary>
    /// Whether to play on with <paramref name="option"/> whose discard deals in with chance <paramref name="risk"/> to a
    /// ready table (Riichi Notes, riichi.wiki): two or more away folds; one away pushes tiles under 10% only with good
    /// acceptance and mangan-like value (<paramref name="han"/> 3+), otherwise only suji-level tiles; ready with a
    /// good or big wait pushes under 32% (20% against the dealer) on the last turn, less earlier; a poor wait half that.
    /// </summary>
    public static bool Push(Option option, double risk, int han, bool dealer, int turn)
    {
        if (option.Distance >= 2) return false;
        if (option.Distance == 1)
            return risk <= (option.Shanten == 1 && option.Copies >= GoodAcceptance && han >= BigHan ? 0.10 : SafeLevel);
        double limit = (dealer ? 0.20 : 0.32) * (0.6 + 0.4 * Math.Clamp((turn - 6) / 12.0, 0, 1));
        bool good = option.Copies >= 6 && !option.Furiten || option.Value / Math.Max(1, option.Copies) >= 7700;
        return risk < (good ? limit : limit / 2);
    }

    private const int GoodAcceptance = 16, BigHan = 3;

    /// <summary>
    /// What a discard is worth to the attack: a rough chance to win from that distance and its useful copies, times
    /// what the hand pays (exact at ready, an average hand further away).
    /// </summary>
    public static double Attack(Option option)
    {
        int u = option.Copies;
        if (option.Shanten == 0)
            return option.Yakuless || u == 0 ? 0 : Math.Min(0.6, 0.06 * u) * option.Value / u;
        return option.Shanten switch
        {
            1 => Math.Min(0.4, 0.012 * u),
            2 => Math.Min(0.2, 0.004 * u),
            _ => 0.03 / (option.Shanten - 2),
        } * 3000;
    }
}
