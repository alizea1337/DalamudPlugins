using System.Text.Json.Serialization;
using TableUI.Logic;

namespace Tenpai.Logic;

/// <summary>
/// One finished Doman Mahjong match as saved in the statistics file. Numbers only; null where the value could not be read.
/// The hand values stay null until Tenpai can read them reliably.
/// </summary>
internal sealed record MahjongMatch : IRecord
{
    [JsonPropertyName("v")] public int V { get; init; } = Records.Version;
    [JsonPropertyName("c")] public ulong Character { get; init; }
    [JsonPropertyName("t")] public long At { get; init; }
    /// <summary>The Duty Finder entry (ContentFinderCondition row) the match was in; 0 when unknown.</summary>
    [JsonPropertyName("d")] public uint Duty { get; init; }
    [JsonPropertyName("r")] public bool Ranked { get; init; }
    /// <summary>Autoplay was on at some point during the match.</summary>
    [JsonPropertyName("a")] public bool Autoplay { get; init; }
    /// <summary>How the end was seen: 1 the results screen, 2 the table closed after a hand's result.</summary>
    [JsonPropertyName("e")] public int End { get; init; }
    [JsonPropertyName("p")] public int? Placement { get; init; }
    [JsonPropertyName("s")] public int? Points { get; init; }
    [JsonPropertyName("rb")] public int? RatingBefore { get; init; }
    [JsonPropertyName("ra")] public int? RatingAfter { get; init; }
    [JsonPropertyName("h")] public int? Hands { get; init; }
    [JsonPropertyName("hr")] public int? Ron { get; init; }
    [JsonPropertyName("ht")] public int? Tsumo { get; init; }
    [JsonPropertyName("hd")] public int? DealIns { get; init; }
    [JsonPropertyName("hi")] public int? Riichi { get; init; }
    [JsonPropertyName("cp")] public int? Pon { get; init; }
    [JsonPropertyName("cc")] public int? Chi { get; init; }
    [JsonPropertyName("ck")] public int? Kan { get; init; }
}
