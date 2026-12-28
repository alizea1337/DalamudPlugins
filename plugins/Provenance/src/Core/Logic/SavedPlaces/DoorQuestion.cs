namespace Provenance.Core.Logic.SavedPlaces;

/// <summary>What a Yes/No at a house's or apartment's door came to.</summary>
internal enum DoorAnswer
{
    /// <summary>No Yes/No is up.</summary>
    NoQuestion,
    /// <summary>The door's own question: Yes.</summary>
    Yes,
    /// <summary>Any other question: left to the player.</summary>
    NotOurs,
    /// <summary>The door's own, but its button isn't where it should be: not clicked.</summary>
    Unclickable,
    /// <summary>The door's own, but the game holds its Yes back: look again until the door's own time runs out.</summary>
    Held,
}

/// <summary>
/// Whether the trip says Yes to the question that's up: only right after its own click on the door, only to the question the game's
/// own data gives for it, and only on a button the game lets anyone press.
/// </summary>
internal static class DoorQuestion
{
    public static DoorAnswer Answer(bool fromOurClick, bool ours, bool greyed)
        => !fromOurClick || !ours ? DoorAnswer.NotOurs : greyed ? DoorAnswer.Held : DoorAnswer.Yes;
}
