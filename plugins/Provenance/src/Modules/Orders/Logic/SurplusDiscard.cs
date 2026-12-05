namespace Provenance.Modules.Orders.Logic;

/// <summary>One surplus count from the end of gathering. Each discard must appear in the bags before sending another.</summary>
internal sealed class SurplusDiscard(int start, int keep)
{
    private int pending;
    public bool AwaitingDiscard => pending > 0;
    public int Discarded { get; private set; }

    public int? Remaining(int have)
    {
        var expected = start - Discarded;
        if (pending > 0 && have == expected - pending)
        {
            Discarded += pending;
            pending = 0;
        }
        else if (have != expected) return null;
        return start - keep - Discarded;
    }

    public void Sent(int quantity) => pending = quantity;
}
