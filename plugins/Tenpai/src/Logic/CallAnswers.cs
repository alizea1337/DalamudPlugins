namespace Tenpai.Logic;

/// <summary>
/// Who has answered the call list, and how. It can stay on screen for a moment after its answer, so it doesn't tell by itself,
/// and a second answer could take a call the player has just passed: a question they have answered is no longer Tenpai's, and
/// Tenpai's own answer goes out once more only while they have done nothing since.
/// </summary>
internal sealed class CallAnswers
{
    private long on = -1, byHand = -1, passedWin = -1, winless = -1;
    // The list as it was last on screen: by the time a click on it is heard it can be gone, and the window's values can still
    // name an older one.
    private (long Prompt, Call[] Options) list = (-1, []);
    private (long Prompt, Call Action, int Option)? given;

    /// <summary>Every reading, before anything is sent: the inputs of the player's that the window took since the one before.</summary>
    public void Hear(long prompt, IEnumerable<(int Op, int Value)> inputs, Reading table)
    {
        // They came before this reading, so they are about the prompt that was on then; about this one when its list is up already.
        long asked = table.Popup ? prompt : on;
        foreach (var (op, value) in inputs)
        {
            if (Heard.IsPlayers(op)) given = null;
            if (op is Heard.Answers or Heard.Variant) byHand = asked;
            if (op == Heard.Answers) Answered(asked, value);
        }
        on = prompt;
        if (!table.Popup) return;
        list = (prompt, table.Options);
        winless = table.Listed is [Call.Kan, Call.Pass] ? prompt : -1;
    }

    /// <summary>Tenpai has answered.</summary>
    public void Give(long prompt, Call action, int option)
    {
        given = (prompt, action, option);
        Answered(prompt, option);
    }

    private void Answered(long prompt, int option) =>
        passedWin = list.Prompt == prompt && list.Options.Contains(Call.Tsumo) && list.Options.ElementAtOrDefault(option) == Call.Pass ? prompt : -1;

    /// <summary>This is the answer Tenpai gave last, and the player has done nothing since.</summary>
    public bool Repeats(long prompt, Call action, int option) => given == (prompt, action, option);

    /// <summary>The player has answered this prompt's question themselves.</summary>
    public bool ByHand(long prompt) => prompt == byHand;

    /// <summary>
    /// The own turn's list, last on screen in this prompt, offers a quad and no win. Told from exactly these two lines, read off
    /// the list itself: one that can't be read could be the win, and a list about another player's tile, still closing, has more.
    /// </summary>
    public bool Winless(long prompt) => prompt == winless;

    /// <summary>The win this prompt offered was passed, by Tenpai or by the player.</summary>
    public bool WinPassed(long prompt) => prompt == passedWin;
}
