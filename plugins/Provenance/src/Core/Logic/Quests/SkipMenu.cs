namespace Provenance.Core.Logic.Quests;

/// <summary>What to do about the game's "Skip cutscene?" menu this tick.</summary>
public enum SkipMenuStep
{
    /// <summary>Not open, or given up on: the cutscene plays on, and what else it shows is dealt with as usual.</summary>
    None,
    /// <summary>Open, its list not ready yet: nothing else is clicked meanwhile.</summary>
    Wait,
    /// <summary>Click its first entry.</summary>
    Click,
}

/// <summary>Answering one cutscene's "Skip cutscene?" menu, a bounded number of times. A new one for every cutscene.</summary>
public struct SkipMenu
{
    /// <summary>Clicks and waits together before the menu is left alone.</summary>
    public const int Tries = 10;

    private int used;
    private bool clicked;

    /// <summary>The menu went away after a click.</summary>
    public bool Closed { get; private set; }

    public SkipMenuStep Next(bool open, bool ready)
    {
        if (!open)
        {
            Closed |= clicked && used < Tries;
            return SkipMenuStep.None;
        }
        if (used >= Tries) return SkipMenuStep.None;
        used++;
        if (!ready) return SkipMenuStep.Wait;
        clicked = true;
        return SkipMenuStep.Click;
    }
}
