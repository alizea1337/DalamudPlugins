using System;

namespace Provenance.Modules.Sightseeing.Logic;

public enum ReturnDo
{
    /// <summary>The run is still on, not safe yet, logged out, or a class change is still settling.</summary>
    Wait,
    /// <summary>Put the saved gearset on.</summary>
    Equip,
    /// <summary>On the class the run started with (said only when this put it back).</summary>
    Done,
    /// <summary>The player changed class after the run ended: left alone, nothing to say.</summary>
    Drop,
    /// <summary>It can't be done (<see cref="ClassReturn.Why"/>): the player is told to change back.</summary>
    Tell,
}

/// <summary>What the game shows, read on the framework thread.</summary>
/// <param name="LoggedIn">A character is logged in and loaded (the rest is read only then).</param>
/// <param name="Safe">Alive, not in combat, a duty, a cutscene, a talk, a loading screen or the crafting stance, no scene tasks.</param>
/// <param name="SameCharacter">The character the run started on is the one logged in.</param>
/// <param name="OtherRun">Another run is under way (it owns the character now).</param>
/// <param name="GearsetHolds">The saved gearset still exists and is still for the class the run started with.</param>
public readonly record struct ReturnView(bool LoggedIn, uint CurrentJob, bool Safe, bool SameCharacter, bool OtherRun, bool GearsetHolds);

/// <summary>
/// Putting back the class an unlock quest started on, whatever changed it (the run before the accept, the step engine for
/// the quest's class or a fight's job, a resumed quest accepted as another class). Made at every start with the class and
/// gearset worn then; once the run is over (<see cref="HandedOver"/>) the class worn is compared with them, after
/// <see cref="Settle"/> so a change still on its way lands first. A different class gets that gearset put back on once it's
/// safe, <see cref="MaxPresses"/> at most, each checked against the class worn afterwards; past <see cref="Limit"/> without a
/// safe moment, or with the character changed, another run started or the gearset gone, the player is told. The limit
/// stops while logged out and starts again at the login. A class the player changes to after the run ended is left alone.
/// </summary>
public sealed class ClassReturn(uint job, int gearset)
{
    public static readonly TimeSpan Limit = TimeSpan.FromMinutes(3);
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(3);
    public const int MaxPresses = 3;

    private bool handed, away;
    private DateTime start, settleUntil;
    /// <summary>The class worn once the run's last change settled, before any press of this: a change from it is the player's.</summary>
    private uint? seen;

    /// <summary>The class (job) the run started with.</summary>
    public uint Job { get; } = job;
    /// <summary>The gearset worn when the run started (its index in the gearset list; -1: none matched).</summary>
    public int Gearset { get; } = gearset;
    public int Presses { get; private set; }
    /// <summary>Why it couldn't be done (for <see cref="ReturnDo.Tell"/>), plain words for the log only.</summary>
    public string Why { get; private set; } = "";
    /// <summary>The <see cref="ReturnDo.Tell"/> is because there's no saved gearset for the class to go back with.</summary>
    public bool NoGearset { get; private set; }

    /// <summary>The run is over: the wait for a safe moment starts now, after the settle time.</summary>
    public void HandedOver(DateTime now)
    {
        handed = true;
        start = now;
        settleUntil = now + Settle;
    }

    public void Pressed(DateTime now)
    {
        Presses++;
        settleUntil = now + Settle;
    }

    public ReturnDo Next(ReturnView v, DateTime now)
    {
        if (!handed) return ReturnDo.Wait;
        if (!v.LoggedIn)
        {
            away = true;
            return ReturnDo.Wait;
        }
        if (away)
        {
            // Back from a logout: the limit starts again from here.
            away = false;
            start = now;
            settleUntil = now + Settle;
        }
        if (!v.SameCharacter) return Tell("the character changed or logged out");
        if (now < settleUntil) return Presses > 0 && v.CurrentJob == Job ? ReturnDo.Done : ReturnDo.Wait;
        seen ??= v.CurrentJob;
        if (v.CurrentJob == Job) return ReturnDo.Done;
        if (Presses == 0 && v.CurrentJob != seen) return ReturnDo.Drop;
        if (v.OtherRun) return Tell("another run started");
        if (Gearset < 0 || !v.GearsetHolds)
        {
            NoGearset = true;
            return Tell(Gearset < 0 ? "the run started on no saved gearset" : "the gearset worn before is gone or changed");
        }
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
