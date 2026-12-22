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
    /// <param name="scale">The size the player gave the window: distances are measured at its normal one.</param>
    public static int? Nearest(IEnumerable<(string Text, float X, float Y)> shown, float x, float y, float scale = 1)
    {
        int? best = null;
        float distance = Reach * Reach;
        foreach (var (text, dx, dy) in Joined(shown.Select(s => (s.Text, (s.X - x) / scale, (s.Y - y) / scale))))
        {
            if (Shown(text) is not { } seconds) continue;
            float d = dx * dx + dy * dy;
            if (d <= distance) { distance = d; best = seconds; }
        }
        return best;
    }

    // Runs of single digits on one row, left to right and each within a step of the last, as one text; others as they are.
    // Two digits of one number can stand a fraction of a pixel apart in height.
    private static List<(string Text, float X, float Y)> Joined(IEnumerable<(string Text, float X, float Y)> shown)
    {
        List<(string Text, float X, float Y)> result = [], digits = [];
        foreach (var s in shown) (s.Text.Length == 1 && char.IsAsciiDigit(s.Text[0]) ? digits : result).Add(s);
        digits.Sort((a, b) => a.X.CompareTo(b.X));
        while (digits.Count > 0)
        {
            var (text, sx, sy) = digits[0];
            digits.RemoveAt(0);
            float last = sx;
            for (int i; (i = digits.FindIndex(d => Math.Abs(d.Y - sy) <= Row && d.X - last is > 0 and <= Step)) >= 0;)
            {
                text += digits[i].Text;
                last = digits[i].X;
                digits.RemoveAt(i);
            }
            result.Add((text, sx, sy));
        }
        return result;
    }

    /// <summary>
    /// Milliseconds the look-ahead may think: at most <paramref name="thinkSeconds"/>, and when the timer shows
    /// <paramref name="secondsLeft"/>, at most half of it and never the last five and a half seconds: the search's grace
    /// second, both inputs of a discard with the gate's settling before each, and the timer's whole-second rounding still
    /// fit, and the move lands before the turn would be handed over (<see cref="TurnClock.Late"/>).
    /// </summary>
    /// <param name="calls">The own turn has a call list: a riichi is one more input, which may have to be given twice, and needs two seconds more.</param>
    public static long Budget(int? secondsLeft, int thinkSeconds, bool calls = false)
    {
        long most = Math.Clamp(thinkSeconds, 0, 10) * 1000L, more = calls ? 2000 : 0;
        if (secondsLeft is not { } left) return Math.Min(most, UnreadMs - more);
        long ms = left * 1000L;
        return Math.Clamp(Math.Min(ms / 2, ms - 5500 - more), 0, most);
    }
}

/// <summary>
/// The time one prompt gives: until when the look-ahead may think, and when a turn autoplay has not finished goes to the
/// player. It takes every reading of the game's timer and tells a misread from a real one: no turn is shorter than
/// <see cref="Playable"/> seconds, so a reading that would make this one shorter, the time already gone by included, counts
/// as unread; and after the first one, two readings a second apart must agree on when the turn ends. Those also correct a
/// first one that was wrong, such as the last turn's value still on screen.
/// </summary>
internal sealed class TurnClock
{
    /// <summary>How long past its deadline a search may still answer.</summary>
    public const long Grace = 1000;
    // The fewest seconds a turn can open with that is still believed: every turn opens with ten seconds or more.
    private const int Playable = 6;
    // The shortest turn there is, for one whose timer can't be read.
    private const long Shortest = 10_000;
    // The time the player needs to pick a tile and confirm it themselves.
    private const long HandOver = 2500;

    private long prompt = long.MinValue, opened, end;
    private int think;
    private bool known, calls;
    // When the turn ends by an earlier reading, and when that was read.
    private (long Ends, long At)? seen;

    /// <summary>Milliseconds the look-ahead got as the prompt opened.</summary>
    public long Budget { get; private set; }
    /// <summary>When the look-ahead must have an answer.</summary>
    public long Deadline { get; private set; }

    public bool Opened(long prompt) => this.prompt == prompt;

    /// <param name="since">When the prompt began: a turn whose timer can't be read is counted from there.</param>
    /// <param name="calls">The own turn has a call list (<see cref="Clock.Budget"/>).</param>
    public void Open(long prompt, int? seconds, int thinkSeconds, long now, long since, bool calls = false)
    {
        (this.prompt, opened, think, this.calls) = (prompt, now, thinkSeconds, calls);
        known = seconds >= Playable;
        end = known ? now + seconds!.Value * 1000L : since + Shortest;
        seen = known ? (end, now) : null;
        Budget = Clock.Budget(known ? seconds : null, think, calls);
        if (!known) Budget = Math.Max(0, Budget - (now - since));
        Deadline = now + Budget;
    }

    /// <summary>A later reading in the same prompt. It only ever shortens the search; two that agree also correct the turn's end.</summary>
    public void Read(int? seconds, long now)
    {
        if (seconds is not { } left || now - opened + left * 1000L < Playable * 1000L) return;
        // One digit of two caught ("10" read as "1") shows the same for as long as it lasts; a real timer counts on.
        long ends = now + left * 1000L;
        if (seen is not { } before || Math.Abs(ends - before.Ends) >= 1000) { seen = (ends, now); return; }
        if (now - before.At < 1000) return;
        Deadline = Math.Min(Deadline, now + Clock.Budget(left, think, calls));
        if (left < Playable) return;
        // Whole seconds put the end up to a second late, so only a turn that is off by more is corrected.
        ends = Math.Min(ends, before.Ends);
        if (known && (Math.Abs(end - ends) < 2000 || LostTens(end - ends))) return;
        known = true;
        end = ends;
    }

    // Ten or twenty seconds shorter than believed: the tens digit went missing, and the ones digit counts on by itself.
    private static bool LostTens(long shorter) => Math.Abs(shorter - 10_000) <= 1500 || Math.Abs(shorter - 20_000) <= 1500;

    /// <summary>
    /// The own turn's call list has come after the clock was opened: the search gives up the time a riichi's inputs need. It
    /// stays so when the list closes, as those inputs are still to come.
    /// </summary>
    public void Calls(long now)
    {
        if (calls) return;
        calls = true;
        Deadline = Math.Min(Deadline, now + Clock.Budget((int)((end - now) / 1000), think, true));
    }

    /// <summary>The last moment at which a discard's two inputs still fit before the turn goes to the player (<see cref="Late"/>).</summary>
    public bool Closing(long prompt, long now) => this.prompt == prompt && end - now <= HandOver + 2000;

    /// <summary>So little of this prompt's time is left that the player must have the turn now to play it themselves.</summary>
    public bool Late(long prompt, long now) => this.prompt == prompt && end - now <= HandOver;
}
