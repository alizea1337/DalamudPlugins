using System;
using System.Runtime.Serialization;

namespace Provenance.Core.Logic.Tour;

/// <summary>The tour's steps, in the order they come.</summary>
public enum TourStep { Welcome, Plugins, Character, Places, Supplies, Safety, Interface, Done }

/// <summary>Whether the tour covers the window, or how it ended.</summary>
public enum TourState
{
    /// <summary>It covers the window whenever the window is open, at <see cref="TourProgress.Step"/>.</summary>
    Showing,
    /// <summary>Done with "Start using Provenance", or never offered (an existing user).</summary>
    Over,
    /// <summary>Left with "Skip anyway": the plan page notes what's still missing until that note is closed.</summary>
    Skipped,
}

/// <summary>
/// Where the tour is (saved with the settings): showing at a step, or over. Closing the window doesn't end it; only
/// finishing or skipping does, so it opens again at the step it was left on.
/// </summary>
[Serializable]
public sealed class TourProgress
{
    private TourStep step;

    public TourState State { get; set; }

    /// <summary>The step it shows (or would resume at). One the tour doesn't have resumes at the welcome.</summary>
    public TourStep Step
    {
        get => Enum.IsDefined(step) ? step : TourStep.Welcome;
        set => step = value;
    }

    /// <summary>On the crafting place step, "craft where it's safe" was kept on purpose: no crafting place counts as missing then.</summary>
    public bool KeptSafeCrafting { get; set; }

    /// <summary>The plan page's note after a skip was closed.</summary>
    public bool SkipNoteClosed { get; set; }

    /// <summary>A first settings file got the recommended safety: the Safety step says so, until this tour ends.</summary>
    public bool SafetyDefaultsSet { get; set; }

    /// <summary>For a new user: showing, at the welcome.</summary>
    public static TourProgress Fresh() => new() { State = TourState.Showing };

    /// <summary>For an existing user: not shown until "Take the tour again".</summary>
    public static TourProgress Over() => new() { State = TourState.Over };

    public const int Count = (int)TourStep.Done + 1;

    /// <summary>It covers the window (and no run starts) until it's finished or skipped.</summary>
    [IgnoreDataMember] // worked out, not saved (the settings file's serializer honours this)
    public bool Showing => State == TourState.Showing;

    /// <summary>The step's number, 1 to <see cref="Count"/>.</summary>
    [IgnoreDataMember] // worked out, not saved (the settings file's serializer honours this)
    public int Number => (int)Step + 1;

    /// <summary>How full the bar at the top is: empty at the welcome, full at the end.</summary>
    [IgnoreDataMember] // worked out, not saved (the settings file's serializer honours this)
    public float Fraction => (float)Step / (Count - 1);

    [IgnoreDataMember] // worked out, not saved (the settings file's serializer honours this)
    public bool ShowsSkipNote => State == TourState.Skipped && !SkipNoteClosed;

    public void Next()
    {
        if (Step < TourStep.Done) Step++;
    }

    public void Back()
    {
        if (Step > TourStep.Welcome) Step--;
    }

    public void Finish()
    {
        State = TourState.Over;
        SafetyDefaultsSet = false;
        Step = TourStep.Welcome;
    }

    public void Skip()
    {
        State = TourState.Skipped;
        SkipNoteClosed = false;
        SafetyDefaultsSet = false;
        Step = TourStep.Welcome;
    }

    public void CloseSkipNote() => SkipNoteClosed = true;

    /// <summary>"Take the tour again": from the welcome, the old skip note gone.</summary>
    public void Restart()
    {
        State = TourState.Showing;
        Step = TourStep.Welcome;
        SkipNoteClosed = true;
    }
}
