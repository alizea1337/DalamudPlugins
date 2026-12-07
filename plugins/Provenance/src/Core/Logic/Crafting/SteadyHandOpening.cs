namespace Provenance.Core.Logic.Crafting;

/// <summary>What happens right before Synthesize on a Cosmic craft whose mission lends Stellar Steady Hand.</summary>
public enum OpeningStep
{
    /// <summary>Click Synthesize with the rotation in hand.</summary>
    Proceed,
    /// <summary>Work the rotation out again for the balance now.</summary>
    SolveForBalance,
    /// <summary>Work it out once more with no charges at all.</summary>
    SolveWithout,
    /// <summary>No valid rotation: stop before Synthesize (nothing is used up).</summary>
    Stop,
}

/// <summary>
/// A rotation that uses Steady Hand can't be re-planned mid-craft (the live re-planner knows no Steady Hand), so the charges
/// it was solved for are checked against the shared balance right before the synthesis starts. A change gets one fresh solve
/// for the new balance; when that fails or the balance changes again, one solve with no charges; an explicitly chosen
/// no-charge rotation may start though the balance is higher. Anything else stops before Synthesize.
/// </summary>
public static class SteadyHandOpening
{
    /// <param name="plannedWith">The charges the rotation in hand was solved for; -1 when there is none (its solve failed).</param>
    /// <param name="balance">The charges the craft may plan with now.</param>
    /// <param name="resolves">Fresh solves this check already asked for (this craft).</param>
    /// <param name="zeroChosen">The rotation in hand is the no-charge fallback.</param>
    public static OpeningStep Decide(int plannedWith, int balance, int resolves, bool zeroChosen)
    {
        if (plannedWith >= 0 && (plannedWith == balance || zeroChosen && plannedWith == 0)) return OpeningStep.Proceed;
        return resolves switch
        {
            0 => OpeningStep.SolveForBalance,
            1 => OpeningStep.SolveWithout,
            _ => OpeningStep.Stop,
        };
    }
}
