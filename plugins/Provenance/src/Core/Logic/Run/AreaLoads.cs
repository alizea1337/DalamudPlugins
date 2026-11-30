namespace Provenance.Core.Logic.Run;

/// <summary>Area loading screens seen by the framework, including frames a travel worker skips.</summary>
internal sealed class AreaLoads
{
    public uint Sequence { get; private set; }
    public bool Loading { get; private set; }

    public void Observe(bool loading)
    {
        if (loading && !Loading) Sequence++;
        Loading = loading;
    }

    public bool FinishedSince(uint sequence) => !Loading && Sequence != sequence;
}
