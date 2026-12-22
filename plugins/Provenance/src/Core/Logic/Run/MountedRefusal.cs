using System;

namespace Provenance.Core.Logic.Run;

/// <summary>What a worker does about an NPC or object the game wouldn't let the character use.</summary>
internal enum AfterRefusal
{
    /// <summary>Nothing was refused, or no longer: talk to it.</summary>
    Talk,
    /// <summary>Get off the mount now.</summary>
    GetOff,
    /// <summary>The dismount is under way.</summary>
    Wait,
    /// <summary>The refusal stands.</summary>
    Fail,
}

/// <summary>
/// A refusal heard on the mount says nothing about the spot on foot (<see cref="TalkTries"/> drops it once the character is off):
/// the character gets off first, pressed again once, and the refusal stands only when that takes too long. In the air it stands at once.
/// </summary>
internal sealed class MountedRefusal
{
    /// <summary>Off the mount within this of the first press.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(3);
    /// <summary>A press takes effect, and the character stands, within this.</summary>
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(1.5);

    /// <summary>Not looked at for this long, the visit was over: the next one gets its own dismount. Longer than any caller's pause between two looks.</summary>
    private static readonly TimeSpan Gap = TimeSpan.FromSeconds(5);

    private DateTime? asked;
    private DateTime pressed, looked;

    public AfterRefusal Next(DateTime now, bool refused, bool mounted, bool inFlight)
    {
        if (!refused || now - looked > Gap) asked = null;
        looked = now;
        if (!refused) return AfterRefusal.Talk;
        if (!mounted || inFlight || now - (asked ??= now) >= Patience) return AfterRefusal.Fail;
        if (Settling(now)) return AfterRefusal.Wait;
        pressed = now;
        return AfterRefusal.GetOff;
    }

    /// <summary>The character is just getting off: a click now would be lost.</summary>
    public bool Settling(DateTime now) => now - pressed < Pause;
}
