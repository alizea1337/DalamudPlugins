using System;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Run;

internal interface IDiademSupply
{
    // A catalogue check only. No trip, reservation or activity ownership is needed for a preview.
    string? Refusal(DiademRequest request);
    DiademOrder GatherFor(IActivity owner, DiademRequest request);
    static IDiademSupply Unloaded { get; } = new MissingModule();

    private sealed class MissingModule : IDiademSupply
    {
        public string Refusal(DiademRequest request) => L("The Diadem module isn't loaded.");
        public DiademOrder GatherFor(IActivity owner, DiademRequest request) => new(Refusal(request));
    }
}

/// <summary>Additional copies for the active expedition. For inspection, ItemId may be the approved or raw item.
/// Stay keeps the trip in the Diadem once the items are gathered, so the next request can gather there too.
/// Held counts raw items an earlier Stay trip gathered for this inspection, or at most how many an unfinished trip can
/// have left in the bags: they are inspected, not gathered again.</summary>
internal readonly record struct DiademRequest(uint ItemId, int Count, bool Inspected = false, uint MainHand = 0, bool Stay = false, int Held = 0)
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
    bool NeedsObservation => false;
    string Status { get; }
    string? Failure { get; }
    bool NeedsReview => false;
    bool SafetyStop => false;
    RunWork Work => RunWork.None;
    int Received { get; }
    void Tick();
    void OwnerWaiting(DateTime now) { }
    void Stop(bool now);
    void Stop(bool now, bool problem) => Stop(now);
}

/// <summary>The owning activity ticks the order, including while winding down after Stop, and forwards a forced stop.</summary>
internal sealed class DiademOrder
{
    internal static readonly TimeSpan InactivityLimit = TimeSpan.FromSeconds(30);
    internal static readonly TimeSpan LoadLimit = TimeSpan.FromMinutes(2);
    private readonly DiademRequest request;
    private readonly IDiademTrip? trip;
    private readonly Func<bool>? owned, bagsReady;
    private Func<string?>? start;
    private DateTime lastTick = DateTime.UtcNow;
    private readonly DateTime loadBy = DateTime.UtcNow + LoadLimit;
    private bool stopping;

    public DiademOrder(string refusal, DiademResult result = DiademResult.Unavailable) { Status = refusal; Result = result; }

    public DiademOrder(DiademRequest request, IDiademTrip trip)
    {
        this.request = request;
        this.trip = trip;
        Status = trip.Status;
        Check(trip);
    }

    public DiademOrder(DiademRequest request, IDiademTrip trip, Func<bool> owned, Func<bool> bagsReady, Func<string?> start)
    {
        this.request = request;
        this.trip = trip;
        this.owned = owned;
        this.bagsReady = bagsReady;
        this.start = start;
        Status = L("Wait for your bags to finish loading.");
        Tick();
    }

    public DiademResult Result { get; private set; }
    public string Status { get; private set; }
    public bool NeedsReview => trip?.NeedsReview == true;
    public bool SafetyStop => trip?.SafetyStop == true;
    public RunWork Work => Result == DiademResult.Working ? trip?.Work ?? RunWork.None : RunWork.None;

    // Busy scenes and area changes can prevent a trip tick altogether.
    public void OwnerWaiting(DateTime now)
    {
        lastTick = now;
        if (Result != DiademResult.Working || start != null || trip == null || request.MainHand == 0 && !trip.NeedsObservation) return;
        trip.OwnerWaiting(now);
        Check(trip);
    }

    public void Observe(DateTime now)
    {
        if (Result != DiademResult.Working || owned == null) return;
        if (!owned() || now - lastTick >= InactivityLimit)
        {
            Stop(now: true);
            if (Status == L("Expedition stopped.")) Status = L("The expedition is no longer running.");
        }
        else if (start != null && now >= loadBy)
        {
            Status = L("Your bags did not finish loading.");
            Result = DiademResult.Unavailable;
        }
    }

    public void Tick()
    {
        var now = DateTime.UtcNow;
        lastTick = now;
        Observe(now);
        if (Result != DiademResult.Working || trip == null) return;
        if (start != null)
        {
            if (bagsReady?.Invoke() != true) return;
            var refusal = start();
            start = null;
            if (refusal != null) { Status = refusal; Result = DiademResult.Unavailable; return; }
            Check(trip);
            return;
        }
        trip.Tick();
        Check(trip);
    }

    public void Stop(bool now = false, bool problem = false)
    {
        if (Result != DiademResult.Working || trip == null) return;
        if (start != null) { Status = L("Expedition stopped."); Result = DiademResult.Interrupted; return; }
        if (!trip.Active) { Check(trip); return; }
        stopping = true;
        trip.Stop(now, problem);
        Check(trip);
        if (now) Result = DiademResult.Interrupted;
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
