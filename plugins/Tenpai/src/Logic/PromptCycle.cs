namespace Tenpai.Logic;

/// <summary>
/// Board artwork can change without a new prompt. Selecting a tile can move 6 to 30. A new called set (a quad and its
/// replacement draw stay in the same state) starts a new prompt, so the next action is not mistaken for a repeat. So does
/// another player's next discard: the state stays 15 from one to the next, and each is a question of its own.
/// </summary>
internal sealed class PromptCycle
{
    private int phase = -1, called = -1, seen;
    private long cycle;

    /// <summary>The own turn that is on began with a call (28): it stays one when a tile is raised (30).</summary>
    public bool AfterCall { get; private set; }

    /// <param name="sets">The own called sets (<see cref="Sets"/>).</param>
    /// <param name="discards">The tiles in the other players' rivers.</param>
    public long Observe(int state, int sets = 0, int discards = 0)
    {
        if (state < 0) return cycle;
        int next = EmjState.Own(state) ? EmjState.OwnTurn : state;
        AfterCall = state == EmjState.AfterCall || AfterCall && next == EmjState.OwnTurn;
        // Only the own turn restarts on a new set: a call prompt stays the one prompt until the next discard or state. A river
        // read short for a moment, and read whole again, is no new discard.
        if (phase != next || next == EmjState.OwnTurn && called != sets || next == EmjState.Others && discards > seen) cycle++;
        seen = phase == next ? Math.Max(seen, discards) : discards;
        phase = next;
        called = sets;
        return cycle;
    }

    /// <summary>
    /// The own called sets for telling prompts apart. A quad counts twice: a fourth tile put on an own triplet leaves the
    /// number of sets as it was, but brings a replacement tile and a new decision.
    /// </summary>
    public static int Sets(IEnumerable<int[]> melds) => melds.Sum(m => m.Length >= 4 ? 2 : 1);
}
