namespace Provenance.Core.Logic.Tour;

/// <summary>Signs in a saved settings file that Provenance has really been used.</summary>
public readonly record struct UseSignals
{
    /// <summary>A character was checked (the Character page).</summary>
    public bool CharacterChecked { get; init; }
    /// <summary>The order has lines, or a name.</summary>
    public bool OrderUsed { get; init; }
    public bool FavouritesSaved { get; init; }
    public bool PlacesSaved { get; init; }
    /// <summary>Landing spots saved with /prov landing.</summary>
    public bool LandingsSaved { get; init; }
    /// <summary>A run or a loop was started once (what the compact strip remembers).</summary>
    public bool SomethingStarted { get; init; }
    /// <summary>Retainers were opened at a summoning bell with Provenance loaded.</summary>
    public bool RetainersSeen { get; init; }
    /// <summary>Cosmic Exploration missions were run.</summary>
    public bool CosmicRecorded { get; init; }

    public bool Any => CharacterChecked || OrderUsed || FavouritesSaved || PlacesSaved || LandingsSaved || SomethingStarted
                       || RetainersSeen || CosmicRecorded;
}

/// <summary>
/// Who gets the tour the first time the window opens: a new user. No settings file means new; a file from before
/// (the tour's state isn't in it yet) means new only when nothing in it shows Provenance was really used.
/// </summary>
public static class NewUser
{
    public static bool IsNew(bool hadFile, UseSignals signals) => !hadFile || !signals.Any;

    /// <summary>The tour's state for a file that doesn't have one yet.</summary>
    public static TourProgress StartingTour(bool hadFile, UseSignals signals)
        => IsNew(hadFile, signals) ? TourProgress.Fresh() : TourProgress.Over();

    /// <summary>
    /// The recommended safety settings start on only in a first settings file: a file from before keeps the ones it
    /// has, even when the tour is offered.
    /// </summary>
    public static bool GetsSafetyDefaults(bool hadFile) => !hadFile;
}
