using System;

namespace Provenance.Modules.Sightseeing.Logic;

public enum ReturnDo
{
    /// <summary>Not safe yet, or a press is still settling.</summary>
    Wait,
    /// <summary>Put the saved gearset on.</summary>
    Equip,
    /// <summary>Back on the class worn before.</summary>
    Done,
    /// <summary>The player changed class meanwhile: left alone, nothing to say.</summary>
    Drop,
    /// <summary>It can't be done (<see cref="ClassReturn.Why"/>): the player is told to change back.</summary>
    Tell,
}

/// <summary>What the game shows, read on the framework thread.</summary>
/// <param name="Safe">Logged in and alive, not in combat, a duty, a cutscene, a talk or a loading screen, no scene tasks.</param>
/// <param name="SameCharacter">The character the class was changed on is the one logged in.</param>
/// <param name="OtherRun">Another run is under way (it owns the character now).</param>
/// <param name="GearsetHolds">The saved gearset still exists and is still for the class worn before.</param>
public readonly record struct ReturnView(uint CurrentJob, bool Safe, bool SameCharacter, bool OtherRun, bool GearsetHolds);

/// <summary>
/// Putting back the class worn before an unlock quest changed it, on every way the run ends (done, stopped, a problem):
/// the gearset the player wore (its index, saved when the run started), once it's safe, a few presses at most, each checked
/// against the class worn afterwards. Waits at most <see cref="Limit"/> for a safe moment; past that, or with the character
/// changed, another run started, or the gearset gone, the player is told. A class the player changed to themselves
/// meanwhile is left alone.
/// </summary>
public sealed class ClassReturn(uint job, int gearset, uint questJob, DateTime started)
{
    public static readonly TimeSpan Limit = TimeSpan.FromMinutes(3);
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(2.5);
    public const int MaxPresses = 3;

    private DateTime pressedAt, start = started;

    /// <summary>The class (job) worn before the change.</summary>
    public uint Job { get; } = job;
    /// <summary>The gearset worn before the change (its index in the gearset list).</summary>
    public int Gearset { get; } = gearset;
    public int Presses { get; private set; }
    /// <summary>Why it couldn't be done (for <see cref="ReturnDo.Tell"/>), plain words for the log only.</summary>
    public string Why { get; private set; } = "";
    /// <summary>The <see cref="ReturnDo.Tell"/> is because the gearset worn before is gone or now for another class.</summary>
    public bool GearsetGone { get; private set; }

    /// <summary>The run is over and hands the class back: the wait for a safe moment starts now, not at the change.</summary>
    public void HandedOver(DateTime now) => start = now;

    public void Pressed(DateTime now)
    {
        Presses++;
        pressedAt = now;
    }

    public ReturnDo Next(ReturnView v, DateTime now)
    {
        if (!v.SameCharacter) return Tell("the character changed or logged out");
        if (v.CurrentJob == Job) return ReturnDo.Done;
        if (v.CurrentJob != questJob && Presses == 0) return ReturnDo.Drop;
        if (v.OtherRun) return Tell("another run started");
        if (!v.GearsetHolds)
        {
            GearsetGone = true;
            return Tell("the gearset worn before is gone or changed");
        }
        if (pressedAt != default && now - pressedAt < Settle) return ReturnDo.Wait;
        if (Presses >= MaxPresses) return Tell($"{Presses} changes didn't take");
        if (now - start >= Limit) return Tell("no safe moment came");
        return v.Safe ? ReturnDo.Equip : ReturnDo.Wait;
    }

    private ReturnDo Tell(string why)
    {
        Why = why;
        return ReturnDo.Tell;
    }
}
