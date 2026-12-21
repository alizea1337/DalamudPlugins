namespace Gambit.Logic;

// A turn can be redrawn, but each side plays exactly one card in alternating order.
internal sealed class MatchProgress
{
    private int previous = -1;
    private long offset;
    private bool finished;
    private long? inconsistent;
    private int? held;
    public bool Manual { get; private set; }

    public long? Observe(int placed, int mine, int theirs, bool ours, long now)
    {
        if (placed == 9 && mine + theirs == 1) FinishRound();
        if (!ours)
        {
            inconsistent = null;
            Manual = false;
            return null;
        }
        var id = Turn(placed, mine, theirs);
        if (id == null)
        {
            inconsistent ??= now;
            if (now - inconsistent >= 800) held ??= placed;
        }
        else
        {
            inconsistent = null;
            if (placed > held) held = null;
        }
        Manual = held != null;
        return id;
    }

    public static bool OurTurn(int placed, int mine, int theirs) => placed is >= 0 and <= 8
        && mine == 5 - placed / 2 && theirs == 5 - (placed + 1) / 2;

    public long? Turn(int placed, int mine, int theirs)
    {
        if (!OurTurn(placed, mine, theirs)) return null;
        if (finished)
        {
            if (placed > 1) return null;
            offset += 5;
            held = null;
            finished = false;
        }
        else if (previous >= 0 && (placed < previous || (placed - previous) % 2 != 0)) return null;
        previous = placed;
        return offset + placed / 2;
    }

    public void FinishRound() => finished = previous >= 0;
}
