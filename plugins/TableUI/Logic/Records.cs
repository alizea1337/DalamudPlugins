using System.Text.Json;
using System.Text.Json.Serialization;

namespace TableUI.Logic;

/// <summary>One finished match as saved: numbers only, keyed by the character's content id, at UTC unix seconds.</summary>
internal interface IRecord
{
    /// <summary>The line's format; lines of a format this build does not know are skipped.</summary>
    int V { get; }
    ulong Character { get; }
    long At { get; }
}

/// <summary>The statistics file: one JSON line per finished match, never pruned.</summary>
internal static class Records
{
    public const int Version = 1;

    /// <summary>The period switch: 7, 14 and 30 days, then all time (0).</summary>
    public static readonly int[] PeriodDays = [7, 14, 30, 0];

    private static readonly JsonSerializerOptions Options = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Whether a match at <paramref name="at"/> is within the last <paramref name="days"/> days up to now; 0 days is all time.</summary>
    public static bool Within(long at, long now, int days) => days <= 0 || at >= now - days * 86400L;

    public static string Line<T>(T record) where T : class, IRecord => JsonSerializer.Serialize(record, Options);

    /// <summary>The record on a line, or null for a corrupt, cut-off or unknown line.</summary>
    public static T? Parse<T>(string line) where T : class, IRecord
    {
        if (string.IsNullOrWhiteSpace(line) || line.TrimStart()[0] != '{') return null;
        try
        {
            var record = JsonSerializer.Deserialize<T>(line, Options);
            return record is { V: Version, Character: not 0, At: > 0 } ? record : null;
        }
        catch (JsonException) { return null; }
        catch (NotSupportedException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    /// <summary>The file's lines without this character's matches. Every other line stays as it was, unreadable ones included.</summary>
    public static IEnumerable<string> Without<T>(IEnumerable<string> lines, ulong character) where T : class, IRecord =>
        lines.Where(line => Parse<T>(line)?.Character != character);
}
