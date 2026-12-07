using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Crafting;

/// <summary>What the worker does next while Raphael is asked again after a refusal.</summary>
public enum RefusalStep
{
    /// <summary>No answer yet: nothing from the old rest of the rotation is sent.</summary>
    Wait,
    /// <summary>Raphael's answer replaces the rest of the rotation.</summary>
    Replace,
    /// <summary>The guarded fallback: stop following the craft and go on without the refused action, as before.</summary>
    Skip,
}

/// <param name="Actions">The new rest of the rotation (empty unless <see cref="RefusalStep.Replace"/>).</param>
/// <param name="Quality">The quality it reaches by the simulator's count (-1 when not taken).</param>
/// <param name="Why">Why it wasn't taken (empty when it was, or still waiting).</param>
public sealed record RefusalOutcome(RefusalStep Step, IReadOnlyList<uint> Actions, int Quality, string Why);

/// <summary>
/// The game refused a nonessential action of a Cosmic craft's rotation. When the worker can tell what the refusal rules
/// out (Heart and Soul or Quick Innovation: both specialist actions; Trained Perfection: itself), Raphael is asked again
/// at once from the live state without it, and nothing of the old rest is sent until the answer is settled. The answer
/// and the old rest (without the refused action) are judged from that state, so an old rest that still needs a ruled-out
/// action can't win, and any replacement that finishes is taken then.
/// </summary>
public static class Refusal
{
    /// <summary>The state with the refused action and what it rules out no longer available; null when that isn't known.</summary>
    public static SimState? RuledOut(SimState st, SimAction refused)
    {
        switch (refused)
        {
            case SimAction.HeartAndSoul or SimAction.QuickInnovation:
                st.HeartAndSoulAvailable = false;
                st.QuickInnovationAvailable = false;
                return st;
            case SimAction.TrainedPerfection:
                st.TrainedPerfectionAvailable = false;
                return st;
            default:
                return null;
        }
    }

    /// <summary>Whether the refusal asks Raphael again (otherwise the guarded fallback of any craft takes it).</summary>
    public static bool Replans(bool cosmic, bool watching, bool essential, bool modelled, bool solverReady)
        => cosmic && watching && !essential && modelled && solverReady;

    /// <param name="adjusted">The state with the refusal applied (<see cref="RuledOut"/>).</param>
    /// <param name="oldTail">The old rest of the rotation after the refused action.</param>
    /// <param name="answer">Raphael's answer, null while there is none.</param>
    /// <param name="expired"><see cref="Replanning.Wait"/> has passed.</param>
    public static RefusalOutcome Settle(SimSettings s, SimState adjusted, IReadOnlyList<uint> oldTail, ServeAnswer? answer, bool expired, CraftCondition c)
    {
        if (answer == null)
            return expired ? Skipped($"no answer within {Replanning.Wait.TotalSeconds:0} seconds") : new(RefusalStep.Wait, Array.Empty<uint>(), -1, "");
        if (answer.Outcome != ServeOutcome.Solved)
            return Skipped(answer.Outcome == ServeOutcome.NoSolution ? "Raphael found no rotation from here" : "Raphael failed: " + answer.Error);
        if (RaphaelSim.FromIds(answer.Actions) is not { } actions) return Skipped("it has an action the simulator doesn't know");
        // An old rest with an action the simulator doesn't know can't be judged: the answer is measured against nothing.
        var old = RaphaelSim.FromIds(oldTail) ?? new List<SimAction>();
        var quality = Replanning.Accept(s, adjusted, old, actions, c, null, out _);
        if (quality >= 0) return new(RefusalStep.Replace, answer.Actions.ToList(), quality, "");
        return Skipped(Replanning.Quality(s, adjusted, actions, c) < 0
            ? "the simulator says it doesn't finish"
            : "the simulator says the rest without the refused action does as well, in as few actions");
    }

    private static RefusalOutcome Skipped(string why) => new(RefusalStep.Skip, Array.Empty<uint>(), -1, why);
}
