using System;

namespace Provenance.Modules.Deliveries.Logic;

/// <summary>Time used for run deadlines stops while the player is watching or answering a cutscene.</summary>
internal sealed class DeliveryCutsceneClock
{
    private DateTime? pausedAt;
    private TimeSpan pausedFor;

    public bool Paused => pausedAt.HasValue;
    public DateTime Now(DateTime utcNow) => (pausedAt ?? utcNow) - pausedFor;
    public void Pause(DateTime utcNow) => pausedAt ??= utcNow;

    public void Resume(DateTime utcNow)
    {
        if (pausedAt is not { } start) return;
        pausedFor += utcNow - start;
        pausedAt = null;
    }
}
