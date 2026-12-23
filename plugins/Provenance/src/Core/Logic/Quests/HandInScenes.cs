using System;

namespace Provenance.Core.Logic.Quests;

/// <summary>
/// The cutscenes that follow a quest's hand-in: the quest is complete by then, and the run that played it may have gone on or
/// ended. One that starts soon after the hand-in belongs to it, and so does the next one soon after that, until the player
/// turns to someone else (<see cref="HandInEvent"/>), stops the run, or the longest time is up.
/// </summary>
public sealed class HandInScenes
{
    /// <summary>A cutscene starts within this of the hand-in, of the last cutscene or of a loading screen.</summary>
    public static readonly TimeSpan StartWithin = TimeSpan.FromSeconds(15);
    /// <summary>However long the game says one plays.</summary>
    public static readonly TimeSpan AtMost = TimeSpan.FromMinutes(5);

    private readonly HandInEvent talk = new();
    private DateTime startBy, endBy;

    /// <summary>A cutscene now is the hand-in's.</summary>
    public bool Ours { get; private set; }

    /// <inheritdoc cref="HandInEvent.Begin"/>
    public void Begin(DateTime now, uint ender, uint target)
    {
        talk.Begin(ender, target);
        startBy = now + StartWithin;
        endBy = now + AtMost;
        Ours = true;
    }

    public void End() => Ours = false;

    /// <param name="target">The NPC or object targeted now (0: none, or not an NPC or object).</param>
    public void Observe(DateTime now, uint target, bool inCutscene, bool loading)
    {
        if (!Ours) return;
        talk.Observe(target);
        if (inCutscene || loading) startBy = now + StartWithin;
        Ours = talk.Ours && now < startBy && now < endBy;
    }
}
