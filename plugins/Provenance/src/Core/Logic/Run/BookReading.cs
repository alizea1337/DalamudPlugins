using System;

namespace Provenance.Core.Logic.Run;

/// <summary>What to do about the book or tome being read now.</summary>
public enum ReadMove
{
    /// <summary>Not now: the character is busy, or the last use is still being answered.</summary>
    Wait,
    /// <summary>Use the book from the bags (<see cref="ReadDecision.Attempt"/> is which try this is).</summary>
    Use,
    /// <summary>The game counts the book as learned: on to the next.</summary>
    Learned,
    /// <summary>The book can't be read now: <see cref="ReadDecision.Failure"/> says why.</summary>
    GiveUp,
}

/// <summary>Why a book wasn't read.</summary>
public enum ReadFailure
{
    None,
    /// <summary>The character never got free to use it (a cast, an event, a scene, crafting, gathering, a loading screen).</summary>
    Busy,
    /// <summary>The game turned the use down (<see cref="ReadDecision.Status"/> holds its reason, a LogMessage id, when it gave one).</summary>
    Refused,
    /// <summary>The uses went out and nothing came of them: no cast, nothing learned.</summary>
    NoEffect,
    /// <summary>A Yes/No that isn't ours stayed up.</summary>
    OthersQuestion,
    /// <summary>The book left the bags, but the game never counted it as learned.</summary>
    UsedNotLearned,
    /// <summary>The book isn't in the bags, and isn't learned.</summary>
    NotInBags,
}

public readonly record struct ReadDecision(ReadMove Move, int Attempt = 0, ReadFailure Failure = ReadFailure.None, uint Status = 0);

/// <summary>
/// Paces the uses of one book or tome. A use only goes out once the character has been free for a moment (the last
/// book's cast and lock over, no scene running): the game drops a use sent while the character is still locked, and
/// says nothing about it. A use the game turns down is tried again after 1, 2 and 4 seconds; one that brings no cast
/// and no learning once the character has been free a while after it. Once the book has left the bags it is never
/// used again: the run only waits for the game to count it. After <see cref="MaxTries"/> tries, or
/// <see cref="Patience"/> in all, it gives up with the reason; a cast under way when the time runs out gets
/// <see cref="CastGrace"/> more. A gap of more than <see cref="HeldFor"/> between two asks was a pause (a duty, a
/// knockout, a zone change held the run): the book starts afresh.
/// </summary>
public sealed class BookReading
{
    /// <summary>The character is free this long before a use goes out.</summary>
    public static readonly TimeSpan FreeFor = TimeSpan.FromSeconds(0.5);
    /// <summary>Free this long after a use (and its cast) and still not learned: the use did nothing. Covers a slow server answer.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(2.5);
    /// <summary>After the first use the game turned down, the next try waits this long; each further refusal doubles it.</summary>
    public static readonly TimeSpan RefusedGap = TimeSpan.FromSeconds(1);
    /// <summary>One book gets this long in all.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);
    /// <summary>A book's cast (two seconds for the folklore tomes) and the lock after it: no use goes out later than this plus <see cref="Settle"/> before <see cref="Patience"/> ends.</summary>
    public static readonly TimeSpan CastAllowance = TimeSpan.FromSeconds(3);
    /// <summary>A use still being answered when <see cref="Patience"/> ends (the character still busy, or the answer not settled) gets this much longer.</summary>
    public static readonly TimeSpan CastGrace = TimeSpan.FromSeconds(10);
    /// <summary>The longest one book can take while asked without a pause: what a caller's own limit must stay above.</summary>
    public static TimeSpan Limit => Patience + CastGrace;
    /// <summary>A Yes/No that isn't ours is waited out this long.</summary>
    public static readonly TimeSpan OthersQuestion = TimeSpan.FromSeconds(12);
    /// <summary>Longer than this between two asks: the run was held meanwhile.</summary>
    public static readonly TimeSpan HeldFor = TimeSpan.FromSeconds(2);
    public const int MaxTries = 4;

    private DateTime started;
    private DateTime lastAsked;
    private DateTime freeSince;
    private DateTime yesNoSince;
    private DateTime usedAt;
    private bool refused;
    private int refusals;
    private uint status;
    private int tries;
    private int bagsAtStart;
    private bool usedUp;

    /// <summary>A new book, with <paramref name="inBags"/> of it in the bags: nothing used yet.</summary>
    public void Start(DateTime now, int inBags)
    {
        bagsAtStart = inBags;
        usedUp = false;
        Restart(now);
    }

    /// <summary>How many uses went out for this book (since the last pause).</summary>
    public int Tries => tries;

    /// <param name="learned">The game counts the book as learned.</param>
    /// <param name="free">The character could use an item now: not casting, no action lock, not in an event or a scene.</param>
    /// <param name="yesNoUp">A Yes/No window is up (not ours: reading asks nothing). It is left alone and nothing is used meanwhile.</param>
    /// <param name="inBags">How many of the book are in the bags now.</param>
    public ReadDecision Next(DateTime now, bool learned, bool free, bool yesNoUp, int inBags)
    {
        if (lastAsked != default && now - lastAsked > HeldFor) Restart(now);
        lastAsked = now;
        if (learned) return new ReadDecision(ReadMove.Learned);
        if (bagsAtStart <= 0) return Give(ReadFailure.NotInBags);
        if (inBags < bagsAtStart) usedUp = true;
        if (yesNoUp)
        {
            freeSince = default;
            if (yesNoSince == default) yesNoSince = now;
            return now - yesNoSince > OthersQuestion ? Give(ReadFailure.OthersQuestion) : new ReadDecision(ReadMove.Wait);
        }
        yesNoSince = default;
        if (!free) freeSince = default;
        else if (freeSince == default) freeSince = now;

        var elapsed = now - started;
        // An accepted use is being answered while its cast runs and for a moment after.
        var answering = usedAt != default && !refused && (!free || now - Later(usedAt, freeSince) < Settle);
        if (elapsed > Limit || elapsed > Patience && !answering) return Give(Ending);
        if (usedUp || !free || now - freeSince < FreeFor || answering) return new ReadDecision(ReadMove.Wait);
        if (tries >= MaxTries) return Give(Ending);
        if (refused && now - usedAt < RefusedGap * Math.Pow(2, refusals - 1)) return new ReadDecision(ReadMove.Wait);
        if (elapsed > Patience - CastAllowance - Settle) return Give(Ending);
        return new ReadDecision(ReadMove.Use, tries + 1);
    }

    /// <summary>
    /// A use went out. <paramref name="accepted"/> is what the game's use call said, <paramref name="refusal"/> the
    /// reason the game gave for not taking it (a LogMessage id; 0 when none).
    /// </summary>
    public void Used(DateTime now, bool accepted, uint refusal)
    {
        usedAt = now;
        tries++;
        refused = !accepted;
        if (refused)
        {
            refusals++;
            status = refusal;
        }
        else refusals = 0;
    }

    private void Restart(DateTime now)
    {
        started = now;
        lastAsked = default;
        freeSince = default;
        yesNoSince = default;
        usedAt = default;
        refused = false;
        refusals = 0;
        status = 0;
        tries = 0;
    }

    /// <summary>Why the book ends unread when the tries or the time run out.</summary>
    private ReadFailure Ending => usedUp ? ReadFailure.UsedNotLearned
        : tries == 0 ? ReadFailure.Busy
        : refused ? ReadFailure.Refused
        : ReadFailure.NoEffect;

    private ReadDecision Give(ReadFailure why) => new(ReadMove.GiveUp, tries, why, why == ReadFailure.Refused ? status : 0);

    private static DateTime Later(DateTime a, DateTime b) => a > b ? a : b;
}
