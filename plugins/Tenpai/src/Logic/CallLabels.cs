namespace Tenpai.Logic;

/// <summary>
/// The call list's button names from the EmjAddon sheet, in the game's language, mapped to the calls they make. The seven
/// call names (Riichi, Pon, Chi, Kan, Tsumo, Ron, Pass, in that order) must each be there and differ; an extra name may be
/// missing, but must not take one of the seven for another call. Otherwise a patch changed the sheet: no labels.
/// shortcut: rows that shift but stay seven distinct names pass, and the calls then map wrongly; check rows 16-22 in game after a patch, and compare with known texts if one ever shifts them.
/// </summary>
internal static class CallLabels
{
    private static readonly Call[] Calls = [Call.Riichi, Call.Pon, Call.Chi, Call.Kan, Call.Tsumo, Call.Ron, Call.Pass];

    public static Dictionary<string, Call>? Build(IReadOnlyList<string> seven, IEnumerable<(string Label, Call Call)> extras)
    {
        if (seven.Count != Calls.Length) return null;
        var labels = new Dictionary<string, Call>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < Calls.Length; i++)
            if (seven[i].Length == 0 || !labels.TryAdd(seven[i], Calls[i])) return null;
        foreach (var (label, call) in extras)
        {
            if (label.Length == 0) continue;
            if (labels.TryGetValue(label, out var had) && had != call) return null;
            labels[label] = call;
        }
        return labels;
    }
}
