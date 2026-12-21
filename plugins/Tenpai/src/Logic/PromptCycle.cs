namespace Tenpai.Logic;

/// <summary>
/// Board artwork can change without a new prompt. Selecting a tile can move 6 to 30. A new called set (a quad and its
/// replacement draw stay in the same state) starts a new prompt, so the next action is not mistaken for a repeat.
/// </summary>
internal sealed class PromptCycle
{
    private int phase = -1, called = -1;
    private long cycle;
    public long Observe(int state, int sets = 0)
    {
        if (state < 0) return cycle;
        int next = state is 6 or 28 or 30 ? 6 : state;
        // Only the own turn restarts on a new set: a call prompt stays the one prompt until the state moves on.
        if (phase != next || next == 6 && called != sets) cycle++;
        phase = next;
        called = sets;
        return cycle;
    }
}
