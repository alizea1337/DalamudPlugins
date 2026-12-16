using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Run;

/// <summary>Additional copies for the active expedition. For inspection, ItemId may be the approved or raw item.</summary>
internal readonly record struct DiademRequest(uint ItemId, int Count, bool Inspected = false)
{
    public int RawNeeded(int batch)
    {
        if (Count < 1 || ItemId == 0) return 0;
        if (!Inspected) return Count;
        if (batch < 1) return 0;
        var full = (1L + (Count - 1) / batch) * batch;
        return full > int.MaxValue ? 0 : (int)full;
    }
}

internal enum DiademResult { Working, Done, Unavailable, Interrupted }

/// <summary>Implemented by the module. Received counts only the requested output gained during this trip.</summary>
internal interface IDiademTrip
{
    bool Active { get; }
    string Status { get; }
    string? Failure { get; }
    int Received { get; }
    void Tick();
    void Stop(bool now);
}

/// <summary>The owning activity ticks the order, including while winding down after Stop, and forwards a forced stop.</summary>
internal sealed class DiademOrder
{
    private readonly DiademRequest request;
    private readonly IDiademTrip? trip;
    private bool stopping;

    public DiademOrder(string refusal) { Status = refusal; Result = DiademResult.Unavailable; }

    public DiademOrder(DiademRequest request, IDiademTrip trip)
    {
        this.request = request;
        this.trip = trip;
        Status = trip.Status;
        Check(trip);
    }

    public DiademResult Result { get; private set; }
    public string Status { get; private set; }

    public void Tick()
    {
        if (Result != DiademResult.Working || trip == null) return;
        trip.Tick();
        Check(trip);
    }

    public void Stop(bool now = false)
    {
        if (Result != DiademResult.Working || trip == null) return;
        stopping = true;
        trip.Stop(now);
        Check(trip);
    }

    private void Check(IDiademTrip current)
    {
        Status = current.Status;
        if (current.Active) return;
        if (stopping) Result = DiademResult.Interrupted;
        else if (current.Failure is { } why) { Status = why; Result = DiademResult.Unavailable; }
        else if (current.Received < request.Count)
        {
            Status = L($"Received only {current.Received:N0} of {request.Count:N0} requested items.");
            Result = DiademResult.Unavailable;
        }
        else Result = DiademResult.Done;
    }
}
