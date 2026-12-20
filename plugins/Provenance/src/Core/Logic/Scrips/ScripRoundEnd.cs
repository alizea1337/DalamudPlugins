using System;

namespace Provenance.Core.Logic.Scrips;

/// <summary>What the run does after a turn-in at the appraiser.</summary>
public enum ScripRoundStep
{
    /// <summary>The appraiser took none of the round's collectables: another round would end the same way.</summary>
    StopNoneTaken,
    /// <summary>Three rounds without buying anything with the scrips: the run stops and says what's missing.</summary>
    StopNoProgress,
    /// <summary>The scrips at hand buy something now: buy it before the next round.</summary>
    BookStop,
    /// <summary>Still short: another round of collectables.</summary>
    AnotherRound,
    /// <summary>Enough scrips: on to the order.</summary>
    OnToOrder,
}

/// <summary>After a turn-in: stop, buy, earn more or go on with the order. Pure, so it is tested without the game.</summary>
public static class ScripRoundEnd
{
    /// <summary>Recount before a visit for leftover collectables. A settings replan outside
    /// a book stop has no purchase to credit and keeps the existing round count.</summary>
    public static int AfterPurchases(int rounds, int? before, Action refresh, Func<int> remaining)
    {
        // A materials-only exchange may finish before the next periodic inventory update.
        refresh();
        return before is { } ordered && remaining() < ordered ? 0 : rounds;
    }

    /// <summary>The next step and the rounds counted so far.</summary>
    /// <param name="turnedInAny">The appraiser took at least one collectable.</param>
    /// <param name="leftover">
    /// A one-off turn-in of a dropped round's collectables (the run planned again on resuming): none taken is no
    /// reason to stop, and it isn't a round of its own.
    /// </param>
    /// <param name="stillShort">The plan, rebuilt after the turn-in, still earns scrips first.</param>
    /// <param name="rounds">Rounds without buying anything so far.</param>
    /// <param name="buysNow">The scrips at hand buy some books or materials now.</param>
    /// <param name="cutShort">
    /// The round ended because the bags were nearly full of collectables (they don't stack). It earned scrips, so it is
    /// progress: a big batch with little bag room takes many such rounds before anything can be bought.
    /// </param>
    public static (ScripRoundStep Step, int Rounds) After(bool turnedInAny, bool leftover, bool stillShort, int rounds, bool buysNow,
        bool cutShort = false)
    {
        if (!turnedInAny && !leftover) return (ScripRoundStep.StopNoneTaken, rounds);
        if (!stillShort) return (ScripRoundStep.OnToOrder, rounds);
        if (cutShort && turnedInAny) rounds = 0;
        else if (!leftover && ++rounds >= 3) return (ScripRoundStep.StopNoProgress, rounds);
        return (buysNow ? ScripRoundStep.BookStop : ScripRoundStep.AnotherRound, rounds);
    }
}
