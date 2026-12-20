using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Levequests.Logic;

/// <summary>Small decisions of the levequest run that need no game.</summary>
internal static class LeveRules
{
    /// <summary>How long after the character is in its journal counts as read.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(3);

    /// <summary>
    /// The journal counts as read: logged in, the quest manager there, and the character in for <see cref="Settle"/>. The
    /// count of accepted leves against the listed entries isn't proven to agree, so it is only logged when it differs.
    /// </summary>
    public static bool JournalReady(bool loggedIn, bool questManager, TimeSpan sinceLogin)
        => loggedIn && questManager && sinceLogin >= Settle;

    /// <summary>The most leves the game's journal holds at once; a counter refuses another one past it.</summary>
    public const int JournalCap = 16;

    /// <summary>The journal can't take another leve: <paramref name="listed"/> at the cap, a finished leve still listed not counted.</summary>
    public static bool JournalFull(int listed, bool finishedStillListed) => listed - (finishedStillListed ? 1 : 0) >= JournalCap;

    /// <summary>
    /// The game's "hand over high quality?" question is answered Yes only when the run picked high quality for the set and
    /// every high-quality item picked goes into a slot the window asked high quality for, or the player allows high quality
    /// for normal slots. With nothing high quality picked the question is about an item the run didn't choose: never Yes.
    /// </summary>
    public static bool QualityYes(IReadOnlyList<bool> pickedHq, IReadOnlyList<bool> askedHq, bool hqForNormal)
        => pickedHq.Any(hq => hq) && (hqForNormal || pickedHq.Select((hq, i) => !hq || i < askedHq.Count && askedHq[i]).All(ok => ok));
}
