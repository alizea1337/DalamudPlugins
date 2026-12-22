using TableUI.Logic;

namespace Tenpai.Logic;

/// <summary>The rating over a period: first and last reading, the change, the change per match between them, and the points of the trend line.</summary>
internal sealed record RatingSpan(int Start, int End, int Change, double? PerMatch, int[] Trend);

/// <summary>Hand values summed over the matches where they were read.</summary>
internal sealed record HandValues(int Hands, int Ron, int Tsumo, int DealIns, int Riichi, int Pon, int Chi, int Kan)
{
    public double WinRate => (double)(Ron + Tsumo) / Hands;
    public double DealInRate => (double)DealIns / Hands;
    public double RiichiRate => (double)Riichi / Hands;
}

internal sealed record MahjongSummary(int Matches, int Ranked, int Autoplay, int[] Places, double? AveragePlace, double? AveragePoints,
    RatingSpan? Rating, HandValues? Hands)
{
    public int Unranked => Matches - Ranked;
    public int Player => Matches - Autoplay;
}

internal static class MahjongStats
{
    /// <summary>The Novice and Advanced Duty Finder entries are the ranked ones.</summary>
    public static bool IsRanked(uint duty) => Modes.Tenpai.Rows.Any(r => r.Condition == duty && r.Kind is 0 or 1);

    /// <summary>1 plus the number of players who scored more; null when a score ties with ours or one is missing.</summary>
    public static int? Placement(int mine, IReadOnlyList<int> others) =>
        others.Count != 3 || others.Contains(mine) ? null : 1 + others.Count(o => o > mine);

    /// <summary>
    /// The match is over once the game's final result windows show. The score transfer after every hand (state 27) and a
    /// hand's result (29, 32) are not the end.
    /// </summary>
    public static bool MatchOver(IReadOnlyCollection<string> windows) =>
        windows.Contains("EmjRankResult") || windows.Contains("EmjTotalResult");

    /// <summary>A table that closed in one of these states had just finished a hand, so the standings it showed are final.</summary>
    public static bool EndedAfterHand(int lastState) => lastState is EmjState.ScoreTransfer or EmjState.Result or EmjState.HandEnd;

    /// <summary>
    /// Which of the player panels (screen places) is the player's own: the one alone at the bottom, in the right-hand
    /// column. Null when not exactly four panels are given or no panel is clearly so.
    /// </summary>
    public static int? OwnPanel(IReadOnlyList<(float X, float Y)> panels)
    {
        if (panels.Count != 4) return null;
        int bottom = 0;
        for (int i = 1; i < 4; i++) if (panels[i].Y > panels[bottom].Y) bottom = i;
        bool alone = Enumerable.Range(0, 4).All(i => i == bottom || panels[i].Y < panels[bottom].Y - 4);
        // The right-hand half of the table: panel roots in one column need not line up to the pixel.
        bool right = panels[bottom].X > (panels.Min(p => p.X) + panels.Max(p => p.X)) / 2;
        return alone && right ? bottom : null;
    }

    public static MahjongSummary Summarise(IEnumerable<MahjongMatch> matches, long now, int days)
    {
        var shown = matches.Where(m => Records.Within(m.At, now, days)).OrderBy(m => m.At).ToArray();
        var places = new int[4];
        foreach (var m in shown) if (m.Placement is >= 1 and <= 4) places[m.Placement.Value - 1]++;
        var placed = shown.Where(m => m.Placement is >= 1 and <= 4).Select(m => (double)m.Placement!.Value).ToArray();
        var points = shown.Where(m => m.Points != null).Select(m => (double)m.Points!.Value).ToArray();
        var read = shown.Where(m => m.Hands is > 0).ToArray();
        HandValues? hands = read.Length == 0 ? null : new(read.Sum(m => m.Hands!.Value), read.Sum(m => m.Ron ?? 0), read.Sum(m => m.Tsumo ?? 0),
            read.Sum(m => m.DealIns ?? 0), read.Sum(m => m.Riichi ?? 0), read.Sum(m => m.Pon ?? 0), read.Sum(m => m.Chi ?? 0), read.Sum(m => m.Kan ?? 0));
        return new(shown.Length, shown.Count(m => m.Ranked), shown.Count(m => m.Autoplay), places,
            placed.Length > 0 ? placed.Average() : null, points.Length > 0 ? points.Average() : null,
            Rating(shown.Where(m => m.Ranked).ToArray()), hands);
    }

    // Each ranked match gives a reading before it (position 2i) and after it (2i + 1). The change between two readings
    // covers the matches whose before and after both lie between them.
    private static RatingSpan? Rating(MahjongMatch[] ranked)
    {
        List<(int Value, int Position)> series = [];
        for (int i = 0; i < ranked.Length; i++)
        {
            if (ranked[i].RatingBefore is { } before) series.Add((before, 2 * i));
            if (ranked[i].RatingAfter is { } after) series.Add((after, 2 * i + 1));
        }
        if (series.Count == 0) return null;
        var (first, last) = (series[0], series[^1]);
        int matches = (last.Position + 1) / 2 - (first.Position + 1) / 2;
        int change = last.Value - first.Value;
        return new(first.Value, last.Value, change, matches > 0 ? (double)change / matches : null,
            series.Count >= 2 ? series.Select(s => s.Value).ToArray() : []);
    }
}
