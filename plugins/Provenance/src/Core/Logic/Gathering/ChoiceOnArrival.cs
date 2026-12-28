namespace Provenance.Core.Logic.Gathering;

/// <summary>
/// When a trip to a node begun in another zone picks its spot again: once, as the character stands in the node's zone and before its
/// first step. Until then nobody knows where it comes out, so the spot sent for is only the first in the data's order, and the
/// character would turn off its way as soon as a nearer node came into view.
/// </summary>
internal sealed class ChoiceOnArrival
{
    private bool due;

    /// <summary>The choice under way was made on arrival: its trip starts where the last one came out.</summary>
    public bool FromArrival { get; private set; }

    /// <param name="ownOrder">The spots have an order or a stand of their own: a timed sweep, a quest's area, an Ant Egg spot.</param>
    public void TripBegan(bool fromAnotherZone, bool ownOrder)
    {
        due = fromAnotherZone && !ownOrder;
        FromArrival = false;
    }

    /// <param name="beforeFirstStep">Travel has arrived with the zone's map ready and hasn't chosen how to go on, no town's aethernet hop included.</param>
    public bool Due(bool inNodesZone, bool beforeFirstStep)
    {
        if (!due || !inNodesZone || !beforeFirstStep) return false;
        due = false;
        FromArrival = true;
        return true;
    }

    /// <summary>The trip is on its way in the node's zone: it keeps its spot.</summary>
    public void SetOff() => due = false;

    public void Clear() => due = FromArrival = false;
}
