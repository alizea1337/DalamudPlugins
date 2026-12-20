using System;

namespace Provenance.Core.Logic.Quests;

/// <summary>
/// After a quest's hand-in: whether the talk, cutscene or loading screen the game shows still belongs to that hand-in.
/// It does while the game's events follow one another with no quiet spell of <see cref="Gap"/> between them (the hand-in's
/// talk, its cutscene, the zone change after its question); once the game has been quiet that long, any talk or cutscene
/// after it is the player's, and stays so until the next hand-in.
/// </summary>
public sealed class HandInEvent
{
    /// <summary>A quiet spell this long ends the hand-in's events.</summary>
    public static readonly TimeSpan Gap = TimeSpan.FromSeconds(1);

    private DateTime? quietSince;

    /// <summary>A talk or cutscene now is the hand-in's.</summary>
    public bool Ours { get; private set; }

    /// <summary>The quest was just handed in.</summary>
    public void Begin()
    {
        Ours = true;
        quietSince = null;
    }

    /// <param name="inEvent">A talk, cutscene, event, question, scene task or loading screen is under way.</param>
    public void Observe(bool inEvent, DateTime now)
    {
        if (!Ours) return;
        if (inEvent)
        {
            quietSince = null;
            return;
        }
        quietSince ??= now;
        if (now - quietSince.Value >= Gap) Ours = false;
    }
}
