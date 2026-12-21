using System.Collections.Generic;

namespace Provenance.Modules.Deliveries.Logic;

/// <summary>
/// Per client: whether the requests worked out match what the game's delivery window showed. A note holds for one
/// character, week and client level, since the requests depend on all three.
/// </summary>
internal sealed class DeliveryMatches
{
    private readonly Dictionary<uint, (ulong Character, long Week, int Rank, bool Match)> noted = new();
    /// <summary>The window open now: its client, and their level when it opened.</summary>
    private (uint Client, int Rank)? opened;

    /// <summary>True when the game showed the same items, false when not, null when not seen.</summary>
    public bool? For(uint client, ulong character, long week, int rank)
        => noted.TryGetValue(client, out var n) && n.Character == character && n.Week == week && n.Rank == rank ? n.Match : null;

    /// <summary>
    /// Every frame, with the client whose window is open (null: none): whether it's to be compared now. A window open since
    /// before a level-up can still hold the old requests, so the new level waits for the next one.
    /// </summary>
    public bool Due(uint? client, ulong character, long week, int rank)
    {
        if (client is not { } id)
        {
            opened = null;
            return false;
        }
        if (opened is not { } window || window.Client != id) opened = window = (id, rank);
        return character != 0 && window.Rank == rank && For(id, character, week, rank) == null;
    }

    public void Note(uint client, ulong character, long week, int rank, bool match) => noted[client] = (character, week, rank, match);
}
