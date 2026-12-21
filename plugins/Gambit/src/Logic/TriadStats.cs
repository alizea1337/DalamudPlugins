using System.Text.Json.Serialization;
using TableUI.Logic;

namespace Gambit.Logic;

/// <summary>One finished Triple Triad match as saved in the statistics file. Numbers only; null where not read.</summary>
internal sealed record TriadMatch : IRecord
{
    [JsonPropertyName("v")] public int V { get; init; } = Records.Version;
    [JsonPropertyName("c")] public ulong Character { get; init; }
    [JsonPropertyName("t")] public long At { get; init; }
    /// <summary>The Duty Finder entry (ContentFinderCondition row); 0 for a match at an NPC's table outside a duty.</summary>
    [JsonPropertyName("d")] public uint Duty { get; init; }
    /// <summary>Autoplay was on at some point during the match.</summary>
    [JsonPropertyName("a")] public bool Autoplay { get; init; }
    /// <summary>1 won, 0 drawn, -1 lost, from the last full board.</summary>
    [JsonPropertyName("o")] public int? Outcome { get; init; }
    [JsonPropertyName("n")] public int? Cards { get; init; }
    /// <summary>MGP gained between the start of the match and the end of its results.</summary>
    [JsonPropertyName("m")] public int? Mgp { get; init; }
}

/// <summary>
/// The result of the last full board seen. Under Sudden Death a drawn round is dealt again, so a later full board
/// replaces it; a flip still animating is replaced by the board it settles on. A board dealt again after a decided one
/// (or after a draw without Sudden Death) is the next match.
/// </summary>
internal sealed class FinalBoard
{
    private int? outcome;
    private int previous = -1;

    /// <summary>The result of the match a new deal ended; null until then.</summary>
    public int? Ended { get; private set; }

    public static int Outcome(int blueBoard, int blueHand, int redBoard, int redHand) =>
        Math.Sign(blueBoard + blueHand - (redBoard + redHand));

    /// <summary>
    /// Takes one look at the board. True when a new deal ends the match before it; <see cref="Ended"/> then holds its
    /// result and the board starts over. Unknown rules count a drawn board dealt again as Sudden Death.
    /// </summary>
    public bool Observe(int placed, int blueBoard, int blueHand, int redBoard, int redHand, bool? suddenDeath = null)
    {
        bool dealt = previous == 9 && placed < 9;
        previous = placed;
        if (dealt && outcome is { } last && (last != 0 || suddenDeath == false))
        {
            Ended = last;
            outcome = null;
            return true;
        }
        if (placed == 9 && blueBoard + redBoard == 9) outcome = Outcome(blueBoard, blueHand, redBoard, redHand);
        return false;
    }

    public int? Outcome() => outcome;
}

internal sealed record TriadSummary(int Matches, int Wins, int Losses, int Draws, int Autoplay, int Outside, int? Cards, int? Mgp)
{
    public int Player => Matches - Autoplay;
    public int InDuty => Matches - Outside;
    public double? WinRate => Wins + Losses + Draws > 0 ? (double)Wins / (Wins + Losses + Draws) : null;
}

internal static class TriadStats
{
    public static TriadSummary Summarise(IEnumerable<TriadMatch> matches, long now, int days)
    {
        var shown = matches.Where(m => Records.Within(m.At, now, days)).ToArray();
        int? Sum(Func<TriadMatch, int?> value) => shown.Any(m => value(m) != null) ? shown.Sum(m => value(m) ?? 0) : null;
        return new(shown.Length, shown.Count(m => m.Outcome == 1), shown.Count(m => m.Outcome == -1), shown.Count(m => m.Outcome == 0),
            shown.Count(m => m.Autoplay), shown.Count(m => m.Duty == 0), Sum(m => m.Cards), Sum(m => m.Mgp));
    }
}
