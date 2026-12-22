namespace Provenance.Core.Logic.Run;

/// <summary>
/// The height a trip goes by while its target isn't in view (null: none known, the character's own is taken). One from the shipped vendor table
/// can be wrong after a patch: where the map has no way there, the trip asks once more without it (<see cref="NavEndStep.AskWithoutHeight"/>).
/// </summary>
/// <param name="fromTable">The height is the shipped table's; any other is taken as right.</param>
internal sealed class SpotHeight(float? given, bool fromTable = false)
{
    private float? height = given;
    private bool doubtful = fromTable && given != null;
    private bool leftOut;

    public float? Value => leftOut ? null : height;

    /// <summary>The trip goes by a height that may be wrong.</summary>
    public bool InDoubt => doubtful && !leftOut;

    /// <summary>The target is in view: its own height is the one to go by from here on, in view or not.</summary>
    public void Seen(float y)
    {
        if (doubtful) (height, doubtful, leftOut) = (y, false, false);
    }

    public void LeaveOut() => leftOut = true;

    /// <summary>The trip starts over from an aetheryte: the table is mostly right, and from there the map may have a way to its height.</summary>
    public void StartAfresh() => leftOut = false;
}
