using System.Collections.Generic;

namespace Provenance.Core.Logic.Nav.Links;

/// <summary>
/// Links whose menu entry wasn't found, counted for the session (and the character): the first time isn't held against
/// the link (the menu may have been another one's), the <see cref="MostMisses"/>th makes it one of the session's bad
/// links, so a link whose entry is never found isn't planned and failed on every trip.
/// </summary>
public sealed class MenuMisses
{
    public const int MostMisses = 2;

    private readonly Dictionary<uint, int> counts = new();

    /// <summary>One more miss of the link's entry: true once it has been missed <see cref="MostMisses"/> times.</summary>
    public bool Missed(uint link)
    {
        var count = counts.GetValueOrDefault(link) + 1;
        counts[link] = count;
        return count >= MostMisses;
    }

    /// <summary>The link was taken since: what went wrong before passed, and its count starts afresh.</summary>
    public void Forget(uint link) => counts.Remove(link);

    /// <summary>A new session or character: every count starts afresh.</summary>
    public void Clear() => counts.Clear();
}
