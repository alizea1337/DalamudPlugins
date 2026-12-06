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
    /// <summary>The character never got free to use it (a cast, an event, a scene).</summary>
    Busy,
    /// <summary>The game turned the use down (<see cref="ReadDecision.Status"/> holds its reason, a LogMessage id, when it gave one).</summary>
    Refused,
    /// <summary>The uses went out and nothing came of them: no cast, nothing learned.</summary>
    NoEffect,
    /// <summary>A Yes/No that isn't ours stayed up.</summary>
    OthersQuestion,
}

public readonly record struct ReadDecision(ReadMove Move, int Attempt = 0, ReadFailure Failure = ReadFailure.None, uint Status = 0);

/// <summary>
/// Paces the uses of one book or tome. A use only goes out once the character has been free for a moment (the last
/// book's cast and lock over, no scene running): the game drops a use sent while the character is still locked, and
/// says nothing about it. A use the game turns down is tried again after a moment, one that brings no cast and no
/// learning once the character has been free a while after it; after <see cref="MaxTries"/> tries, or
/// <see cref="Patience"/> in all, it gives up with the reason.
/// </summary>
public sealed class BookReading
{
    /// <summary>The character is free this long before a use goes out.</summary>
    public static readonly TimeSpan FreeFor = TimeSpan.FromSeconds(0.5);
    /// <summary>Free this long after a use (and its cast) and still not learned: the use did nothing. Covers a slow server answer.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(2.5);
    /// <summary>After a use the game turned down, the next try waits this long.</summary>
    public static readonly TimeSpan RefusedGap = TimeSpan.FromSeconds(1);
    /// <summary>One book gets this long in all (three tries of a two-second cast fit well within it).</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);
    /// <summary>A Yes/No that isn't ours is waited out this long.</summary>
    public static readonly TimeSpan OthersQuestion = TimeSpan.FromSeconds(12);
    public const int MaxTries = 3;

    private DateTime started;
    private DateTime freeSince;
    private DateTime yesNoSince;
    private DateTime usedAt;
    private bool refused;
    private uint status;
    private int tries;

    /// <summary>A new book: nothing used yet.</summary>
    public void Start(DateTime now)
    {
        started = now;
        freeSince = default;
        yesNoSince = default;
        usedAt = default;
        refused = false;
        status = 0;
        tries = 0;
    }

    /// <summary>How many uses went out for this book.</summary>
    public int Tries => tries;

    /// <param name="learned">The game counts the book as learned.</param>
    /// <param name="free">The character could use an item now: not casting, no action lock, not in an event or a scene.</param>
    /// <param name="yesNoUp">A Yes/No window is up (not ours: reading asks nothing). It is left alone and nothing is used meanwhile.</param>
    public ReadDecision Next(DateTime now, bool learned, bool free, bool yesNoUp)
    {
        if (learned) return new ReadDecision(ReadMove.Learned);
        if (yesNoUp)
        {
            freeSince = default;
            if (yesNoSince == default) yesNoSince = now;
            return now - yesNoSince > OthersQuestion ? Give(ReadFailure.OthersQuestion) : new ReadDecision(ReadMove.Wait);
        }
        yesNoSince = default;
        if (now - started > Patience) return Give(tries == 0 ? ReadFailure.Busy : LastTry);
        if (!free)
        {
            freeSince = default;
            return new ReadDecision(ReadMove.Wait);
        }
        if (freeSince == default) freeSince = now;
        if (now - freeSince < FreeFor) return new ReadDecision(ReadMove.Wait);
        if (usedAt != default && (refused ? now - usedAt < RefusedGap : now - Later(usedAt, freeSince) < Settle))
            return new ReadDecision(ReadMove.Wait);
        if (tries >= MaxTries) return Give(LastTry);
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
        if (refused) status = refusal;
    }

    private ReadFailure LastTry => refused ? ReadFailure.Refused : ReadFailure.NoEffect;

    private ReadDecision Give(ReadFailure why) => new(ReadMove.GiveUp, tries, why, why == ReadFailure.Refused ? status : 0);

    private static DateTime Later(DateTime a, DateTime b) => a > b ? a : b;
}
