namespace Provenance.Core.Logic.Fishing;

/// <summary>How the fisher travels to a place to stand when one trip serves several fish ("shared"). Pure.</summary>
internal static class StandTrips
{
    /// <summary>
    /// A shared trip inside the zone goes straight there: no teleport within the zone, no fare and no aethernet,
    /// because the estimate that grouped the fish counted on that. A hole that can't be reached this way
    /// (cut off on the ground, and the character can't fly) is reached by an ordinary trip instead.
    /// </summary>
    public static bool Straight(bool shared, bool sameZone, bool failedBefore) => shared && sameZone && !failedBefore;

    /// <summary>A straight trip failed inside the zone: the same place once more without limits, before it counts as failed.</summary>
    public static bool TryOrdinary(bool straight, bool sameZone) => straight && sameZone;

    /// <summary>
    /// The zone changed on a shared trip's last steps or on its straight way: the place's coordinates mean nothing
    /// here, so choose again. An ordinary trip may pass through other zones.
    /// </summary>
    public static bool ChooseAgain(bool shared, bool sameZone, bool atStand, bool travelling, bool straight)
        => shared && !sameZone && (atStand || travelling && straight);
}
