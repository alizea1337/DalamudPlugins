using Provenance.Core.Logic.Duties;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Diadem.Logic;

/// <summary>
/// Aurvael's registration (see <see cref="NpcDutyRegistration"/>), timed from the Yes. No commence limit: DiademAccess
/// bounds the whole entry. Duty Finder readings only go through <see cref="Problem"/>.
/// </summary>
public sealed class DiademRegistration(uint dutyId, long registeredAt)
{
    private readonly NpcDutyRegistration queue = new(dutyId, registeredAt);

    public bool HandedOff => queue.HandedOff;

    /// <inheritdoc cref="NpcDutyRegistration.Commenced"/>
    public bool Commenced => queue.Commenced;

    public bool AwaitingQueue(long now) => queue.AwaitingQueue(now);

    internal string Evidence => queue.Evidence;

    /// <inheritdoc cref="NpcDutyRegistration.OwnsQueuedDuty"/>
    public bool OwnsQueuedDuty(uint? queuedDuty, long entered) => queue.OwnsQueuedDuty(queuedDuty, entered);

    /// <inheritdoc cref="NpcDutyRegistration.ClaimClick"/>
    public bool ClaimClick(uint poppedDuty, long readyAt, long now) => queue.ClaimClick(poppedDuty, readyAt, now);

    /// <summary>Null while the entry should go on waiting; otherwise why it stops.</summary>
    public string? Problem(DutyQueueState state, long now, long entered = 0, uint? poppedDuty = 0, long readyAt = 0)
        => queue.Read(state, now, entered, poppedDuty, readyAt) switch
        {
            RegistrationOutcome.Wait => null,
            // Stop then only tells the player to check the Duty Finder.
            RegistrationOutcome.HandedOff => L("The unverified Diadem offer was left to you in the Duty Finder."),
            RegistrationOutcome.OtherDutyReady => L("A different duty is ready. Check the Duty Finder window."),
            // CommenceTimedOut never comes: the Diadem sets no commence limit.
            _ => L("The game has no active Diadem registration."),
        };
}
