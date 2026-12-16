using System.Collections.Generic;

namespace Provenance.Modules.Relics.Logic;

/// <summary>One deadline per phase in monotonic milliseconds. Count only fired presses.</summary>
internal sealed class RelicGuard
{
    private readonly Dictionary<string, int> presses = new();
    private long deadline;
    private long next;

    public void Enter(long now, int milliseconds)
    {
        deadline = now + milliseconds;
        presses.Clear();
    }

    public bool Expired(long now) => now >= deadline;
    public bool Waiting(long now) => now < next;
    public bool CanPress(string action, long now, int limit = 1)
        => !Expired(now) && !Waiting(now) && presses.GetValueOrDefault(action) < limit;

    public void Pressed(string action, long now)
    {
        presses[action] = presses.GetValueOrDefault(action) + 1;
        next = now + 450;
    }
}
