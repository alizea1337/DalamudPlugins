using System;

namespace Provenance.Core.Logic.Run;

/// <summary>
/// What a trip went to may come into view a moment after the character has arrived (a home's furnishings, an NPC): looked for a while
/// before it counts as missing. Begun once at the arrival, so one found and gone again isn't waited for.
/// </summary>
internal sealed class ArrivalLook
{
    private DateTime until;
    public void Begin(DateTime now) => until = now.AddSeconds(5);
    public void Reset() => until = default;
    public bool Waiting(bool found, DateTime now)
    {
        if (!found && now < until) return true;
        Reset();
        return false;
    }
}
