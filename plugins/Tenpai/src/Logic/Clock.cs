namespace Tenpai.Logic;

/// <summary>The game's turn timer ("Time remaining:" and the seconds beside it), read without keeping any text.</summary>
internal static class Clock
{
    /// <summary>Thinking time when the turn timer cannot be read: well inside the shortest turn (10 s in ranked Advanced).</summary>
    public const int UnreadMs = 4000;

    // The Japanese client writes a full-width colon.
    private static readonly char[] Colons = [':', '\uFF1A'];

    // How far from the label the seconds may be shown, in screen pixels.
    private const float Reach = 300;

    /// <summary>
    /// Whether <paramref name="shown"/> is the turn timer's label: the sheet's words (<paramref name="label"/>, whose number
    /// is a payload the plain text leaves out, "Time remaining: :"), then a colon and at most a time. A longer text that
    /// starts with the same words ("Time remaining until new hand: 79 minutes") is not it.
    /// </summary>
    public static bool IsLabel(string shown, string label) => Rest(shown, label) != null;

    /// <summary>Seconds from the label's own text when it carries them ("Time remaining: 0:12"); null when it does not.</summary>
    public static int? Seconds(string shown, string label) => Rest(shown, label) is { } rest ? Shown(rest) : null;

    // The part after "<words>:", or null when the text is not "<words>:" followed by digits, colons and spaces only.
    private static string? Rest(string shown, string label)
    {
        int colon = label.IndexOfAny(Colons);
        string words = (colon < 0 ? label : label[..colon]).Trim();
        if (words.Length == 0 || !shown.StartsWith(words, StringComparison.OrdinalIgnoreCase)) return null;
        var rest = shown[words.Length..].TrimStart();
        if (rest.Length == 0 || Array.IndexOf(Colons, rest[0]) < 0) return null;
        rest = rest[1..].Trim();
        return rest.All(c => char.IsAsciiDigit(c) || c == ':' || char.IsWhiteSpace(c)) ? rest : null;
    }

    /// <summary>Seconds from a shown timer value: "6", "06" or "0:12"; null for anything else (a score, a word).</summary>
    public static int? Shown(string text)
    {
        var parts = text.Trim().Split(':');
        if (parts.Length > 2 || parts.Any(p => p.Length is 0 or > 3 || !p.All(char.IsAsciiDigit))) return null;
        int seconds = parts.Length == 1 ? int.Parse(parts[0]) : int.Parse(parts[0]) * 60 + int.Parse(parts[1]);
        return seconds <= 300 ? seconds : null;
    }

    // Digits drawn one counter each sit on one row (within this many pixels) at most this far apart.
    private const float Row = 4, Step = 30;

    /// <summary>
    /// The seconds shown by the timer value nearest the label at (<paramref name="x"/>, <paramref name="y"/>), within
    /// reach of it; null when none is shown there. The game draws the timer as one counter per digit ('1' and '5' side by
    /// side for 15): single digits next to each other on one row are read as one number, placed at its first digit.
    /// </summary>
    public static int? Nearest(IEnumerable<(string Text, float X, float Y)> shown, float x, float y)
    {
        int? best = null;
        float distance = Reach * Reach;
        foreach (var (text, cx, cy) in Joined(shown))
        {
            if (Shown(text) is not { } seconds) continue;
            float d = (cx - x) * (cx - x) + (cy - y) * (cy - y);
            if (d <= distance) { distance = d; best = seconds; }
        }
        return best;
    }

    // Runs of single digits on one row, left to right and each within a step of the last, as one text; others as they are.
    private static List<(string Text, float X, float Y)> Joined(IEnumerable<(string Text, float X, float Y)> shown)
    {
        List<(string Text, float X, float Y)> result = [];
        var digits = shown.Where(s => s.Text.Length == 1 && char.IsAsciiDigit(s.Text[0])).OrderBy(s => s.Y).ThenBy(s => s.X).ToList();
        result.AddRange(shown.Where(s => !(s.Text.Length == 1 && char.IsAsciiDigit(s.Text[0]))));
        for (int i = 0; i < digits.Count;)
        {
            var (text, sx, sy) = digits[i];
            float last = sx;
            int j = i + 1;
            for (; j < digits.Count && Math.Abs(digits[j].Y - sy) <= Row && digits[j].X - last is > 0 and <= Step; j++)
            {
                text += digits[j].Text;
                last = digits[j].X;
            }
            result.Add((text, sx, sy));
            i = j;
        }
        return result;
    }

    /// <summary>
    /// Milliseconds the look-ahead may think: at most <paramref name="thinkSeconds"/>, and when the timer shows
    /// <paramref name="secondsLeft"/>, at most half of it and never the last five seconds: the gate's settling, the search's
    /// grace second and the timer's whole-second rounding still fit, and the move lands in time.
    /// </summary>
    public static long Budget(int? secondsLeft, int thinkSeconds)
    {
        long most = Math.Clamp(thinkSeconds, 0, 10) * 1000L;
        if (secondsLeft is not { } left) return Math.Min(most, UnreadMs);
        long ms = left * 1000L;
        return Math.Clamp(Math.Min(ms / 2, ms - 5000), 0, most);
    }

    // The fewest seconds a turn can open with that is still believed: every turn opens with ten seconds or more.
    private const int Playable = 6;

    /// <summary>
    /// The budget from the reading taken as a prompt opens. A turn never opens with less than <see cref="Playable"/>
    /// seconds, so a shorter reading is a misread and counts as unread (<see cref="UnreadMs"/> at most), never as no time.
    /// </summary>
    public static long Opening(int? secondsLeft, int thinkSeconds) =>
        Budget(secondsLeft is < Playable ? null : secondsLeft, thinkSeconds);
}
