namespace Provenance.Core.Logic.Run;

/// <summary>Area loading screens seen by the framework, including frames a travel worker skips.</summary>
internal sealed class AreaLoads
{
    public uint Sequence { get; private set; }
    public bool Loading { get; private set; }

    /// <summary>
    /// A knocked out character that goes home gets up as the screen fades, a moment before the loading screen counts: one this soon after it
    /// lay there is the way home (seconds, a starting value).
    /// </summary>
    private const double GetsUpWithin = 10;
    private double downAt = double.NegativeInfinity;

    /// <summary>The last loading screen took a knocked out character away: it accepted the way to its home point.</summary>
    public bool AfterKnockOut { get; private set; }

    /// <param name="down">The character lies knocked out.</param>
    /// <param name="now">The time in seconds.</param>
    public void Observe(bool loading, bool down = false, double now = 0)
    {
        if (down) downAt = now;
        if (loading && !Loading)
        {
            Sequence++;
            AfterKnockOut = now - downAt <= GetsUpWithin;
        }
        Loading = loading;
    }

    public bool FinishedSince(uint sequence) => !Loading && Sequence != sequence;
}
