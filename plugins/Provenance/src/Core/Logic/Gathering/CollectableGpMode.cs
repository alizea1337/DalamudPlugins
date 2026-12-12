namespace Provenance.Core.Logic.Gathering;

/// <summary>What a run does at a regular collectable node when it hasn't the GP for the full rotation (one choice on the settings page).</summary>
public enum CollectableGpMode
{
    /// <summary>Wait next to the node for the full rotation's GP (a cordial may fill the gap).</summary>
    WaitForFullRotation,
    /// <summary>Gather at once with the best rotation the GP affords (a cordial is still drunk when one is ready).</summary>
    GatherAtOnce,
    /// <summary>Never wait for GP, never drink a cordial for it.</summary>
    NeverWait,
}

/// <summary>
/// The choice onto the two settings that are saved (<c>WaitForCollectableGp</c> and <c>SkipCollectableGpWait</c>, whose names never change):
/// "wait" off is never waiting; with it on, "skip" is gathering at once.
/// </summary>
public static class CollectableGpModes
{
    public static CollectableGpMode Of(bool waitForGp, bool skipWait)
        => !waitForGp ? CollectableGpMode.NeverWait : skipWait ? CollectableGpMode.GatherAtOnce : CollectableGpMode.WaitForFullRotation;

    public static (bool WaitForGp, bool SkipWait) Settings(CollectableGpMode mode) => mode switch
    {
        CollectableGpMode.WaitForFullRotation => (true, false),
        CollectableGpMode.GatherAtOnce => (true, true),
        _ => (false, false),
    };

    /// <summary>The cordial setting applies in every choice but never waiting.</summary>
    public static bool UsesCordials(CollectableGpMode mode) => mode != CollectableGpMode.NeverWait;
}
