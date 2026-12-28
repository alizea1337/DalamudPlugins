namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// The aetheryte a trip last came out at after a teleport (into the zone, or within it). When the map knows no way on from there,
/// paying to come out at the same one again would only ask the map the same question.
/// </summary>
public sealed class TeleportArrival
{
    private uint? asked, at;

    /// <param name="fromArrival">The goal is chosen again where the last trip came out, before its first step: the aetheryte is still the one stood at.</param>
    public void NewTrip(bool fromArrival)
    {
        asked = null;
        if (!fromArrival) at = null;
    }

    public void Asked(uint aetheryte) => asked = aetheryte;

    /// <summary>The character stands at the aetheryte last asked for.</summary>
    public void Arrived() => at = asked;

    public bool MayRescueTo(uint aetheryte) => at != aetheryte;
}
