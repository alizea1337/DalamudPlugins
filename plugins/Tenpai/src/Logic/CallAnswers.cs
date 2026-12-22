namespace Tenpai.Logic;

/// <summary>
/// Who has answered the call list. It can stay on screen for a moment after its answer, so it doesn't tell by itself, and a
/// second answer could take a call the player has just passed: a question they have answered is no longer Tenpai's, and Tenpai's
/// own answer goes out once more only while they have done nothing since.
/// </summary>
internal sealed class CallAnswers
{
    private long on = -1, byHand = -1;
    private (long Prompt, Call Action, int Option)? given;

    /// <summary>Every reading, before anything is sent: the inputs of the player's that the window took since the one before.</summary>
    public void Hear(long prompt, IEnumerable<(int Op, int Value)> inputs, Reading table)
    {
        // They came before this reading, so they are about the prompt that was on then; about this one when its list is up already.
        long asked = table.Popup ? prompt : on;
        foreach (var (op, _) in inputs)
        {
            if (Heard.IsPlayers(op)) given = null;
            if (op is Heard.Answers or Heard.Variant) byHand = asked;
        }
        on = prompt;
    }

    /// <summary>Tenpai has answered.</summary>
    public void Give(long prompt, Call action, int option) => given = (prompt, action, option);

    /// <summary>This is the answer Tenpai gave last, and the player has done nothing since.</summary>
    public bool Repeats(long prompt, Call action, int option) => given == (prompt, action, option);

    /// <summary>The player has answered this prompt's question themselves.</summary>
    public bool ByHand(long prompt) => prompt == byHand;
}
