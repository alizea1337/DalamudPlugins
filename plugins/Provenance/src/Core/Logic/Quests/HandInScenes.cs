using System;

namespace Provenance.Core.Logic.Quests;

/// <summary>
/// The cutscenes that follow a quest's hand-in: the quest is complete by then, and the run that played it may have gone on or
/// ended. One belongs to the hand-in while its event still holds the character (its closing talk, a loading screen, a
/// cutscene) and for a moment after, until the player turns to someone else (<see cref="HandInEvent"/>), stops the run, or the longest time is up.
/// </summary>
public sealed class HandInScenes
{
    /// <summary>The character free this long: the hand-in's event is over.</summary>
    public static readonly TimeSpan FreeAtMost = TimeSpan.FromSeconds(5);
    /// <summary>However long the game says one plays.</summary>
    public static readonly TimeSpan AtMost = TimeSpan.FromMinutes(5);

    private readonly HandInEvent talk = new();
    private DateTime freeUntil, endBy;

    /// <summary>A cutscene now is the hand-in's.</summary>
    public bool Ours { get; private set; }

    /// <inheritdoc cref="HandInEvent.Begin"/>
    public void Begin(DateTime now, uint ender, uint target)
    {
        talk.Begin(ender, target);
        freeUntil = now + FreeAtMost;
        endBy = now + AtMost;
        Ours = true;
    }

    public void End() => Ours = false;

    /// <param name="target">The NPC or object targeted now (0: none, or not an NPC or object).</param>
    /// <param name="held">An event or a loading screen holds the character.</param>
    public void Observe(DateTime now, uint target, bool inCutscene, bool held)
    {
        if (!Ours) return;
        talk.Observe(target);
        if (inCutscene || held) freeUntil = now + FreeAtMost;
        Ours = talk.Ours && now < freeUntil && now < endBy;
    }
}
