namespace Provenance.Core.Logic.Run;

/// <summary>What a failed trip's end says about the height it was given (a shipped table's, which can be wrong after a patch).</summary>
/// <param name="HeightGiven">The caller gave a height, and the trip went by it.</param>
/// <param name="SpotOutOfReach">There was no way to the spot, or no getting near enough.</param>
/// <param name="Passing">The way was refused for a passing reason (a map still being built, a zone change).</param>
/// <param name="TargetSeen">The target itself was in sight: the trip went for it, not for the height.</param>
/// <param name="Ended">The player, another plugin's steering or a ticket question ended it: a new trip would move or ask again.</param>
public readonly record struct FailedTrip(bool HeightGiven, bool SpotOutOfReach, bool Passing = false, bool TargetSeen = false, bool Ended = false)
{
    /// <summary>The same trip without the height may find the spot from the character's own. Never twice: that one has no height.</summary>
    public bool AgainWithoutHeight => HeightGiven && SpotOutOfReach && !Passing && !TargetSeen && !Ended;
}
