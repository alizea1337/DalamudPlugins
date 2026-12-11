using System;
using System.Collections.Generic;

namespace Provenance.Modules.Tribes;

/// <summary>Allied societies (Expeditions, Tribes): what the day's dailies aim for, which societies, and how.</summary>
[Serializable]
public sealed class TribeSettings
{
    /// <summary>The goal picked; null: "Rank up" while any ticked society is below its top rank, otherwise "Currency".</summary>
    public Logic.TribeGoal? Goal { get; set; }
    /// <summary>Societies left out (BeastTribe rows); every other unlocked society takes part, battle societies included.</summary>
    public HashSet<uint> LeftOut { get; set; } = new();
    /// <summary>Pause the run for quest cutscenes, so they can be watched; otherwise the run skips them.</summary>
    public bool PauseForCutscenes { get; set; }
    /// <summary>
    /// Leave out dailies that say a phrase in /say (public chat). Otherwise the run says only the quest's own phrase, once
    /// per step and never again: if the game misses it, the run asks the player to do that step.
    /// </summary>
    public bool LeaveOutSay { get; set; }
    /// <summary>
    /// Hand in a daily even when the game warns that Allagan Tomestones would be lost (a character at the tomestone cap):
    /// the warning is answered Yes when it lists only tomestones and reputation. Off: only a warning about reputation
    /// alone is answered unless Company Seal losses were separately allowed; other losses stop the run to ask.
    /// </summary>
    public bool HandInLosingTomestones { get; set; }
    /// <summary>At a daily's report, allow Company Seals to be lost only if the warning also lists Reputation.</summary>
    public bool HandInLosingSeals { get; set; }
    /// <summary>Include otherwise hidden unrecognised question text in debugging output. Off by default.</summary>
    public bool LogUnrecognisedQuestions { get; set; }
    /// <summary>The stat wanted from a materia reward, at any grade. Zero uses the usual reward order.</summary>
    public uint PreferredMateriaStat { get; set; }
    /// <summary>
    /// While you do a society quest yourself (no Provenance loop going), note in the debug log what the run would do,
    /// for bug reports (the Tribes page's options). Only once the Tribes page has been opened (<see cref="Seen"/>).
    /// </summary>
    public bool WatchByHand { get; set; } = true;
    /// <summary>The Tribes page has been opened (or its run started) at least once: until then nothing of Tribes runs in the background.</summary>
    public bool Seen { get; set; }
}
