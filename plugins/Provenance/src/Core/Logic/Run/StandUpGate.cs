using System;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Run;

/// <summary>What to do about a seated character while an activity works.</summary>
public enum StandStep
{
    /// <summary>Standing (or no activity works): the activities go on.</summary>
    Go,
    /// <summary>Use the stand-up now (<see cref="StandDecision.Attempt"/> says which try); the activities wait.</summary>
    Press,
    /// <summary>The activities wait: the stand-up is under way, or the game is busy for a moment.</summary>
    Wait,
    /// <summary>The character stays seated: stop with <see cref="StandDecision.Reason"/>.</summary>
    GiveUp,
}

/// <param name="Stood">On the first <see cref="StandStep.Go"/> after the character stood up from a seat.</param>
public readonly record struct StandDecision(StandStep Step, int Attempt = 0, string Reason = "", bool Stood = false);

/// <summary>
/// A character sitting (/sit on a chair, /groundsit, lying in a bed) can't teleport, mount up or cast; the game just
/// says "Unable to execute command while in that position.". While an activity works and the character is seated, the
/// activities wait and the character stands up first: one try, then one more after <see cref="PerTry"/>, then it gives up
/// with a reason. Once standing, a short settle lets the stand-up animation end before anything is cast. Every wait is
/// bounded: seated for <see cref="Limit"/> (even while the game was too busy to try) also gives up.
/// </summary>
public sealed class StandUpGate
{
    public const int Tries = 2;
    /// <summary>How long each try gets to show the character standing (the animation takes about a second).</summary>
    public static readonly TimeSpan PerTry = TimeSpan.FromSeconds(3);
    /// <summary>After standing up, before the activities go on.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(0.5);
    /// <summary>The longest the activities are held for one seat.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    private int pressed;
    private DateTime lastPress;
    private DateTime? seatedSince;
    private DateTime? stoodAt;
    private bool gaveUp;

    public StandDecision Next(DateTime now, bool working, bool seated, bool mayPress)
    {
        if (!working)
        {
            Reset();
            return new StandDecision(StandStep.Go);
        }
        if (!seated)
        {
            if (seatedSince == null) return new StandDecision(StandStep.Go);
            stoodAt ??= now;
            if (now - stoodAt < Settle) return new StandDecision(StandStep.Wait);
            var stood = !gaveUp;
            Reset();
            return new StandDecision(StandStep.Go, Stood: stood);
        }
        stoodAt = null;
        // Said once; a run still working isn't held for ever, the game's own refusals take it from there.
        if (gaveUp) return new StandDecision(StandStep.Go);
        seatedSince ??= now;
        if (pressed > 0 && now - lastPress < PerTry) return new StandDecision(StandStep.Wait);
        if (pressed >= Tries || now - seatedSince >= Limit)
        {
            gaveUp = true;
            return new StandDecision(StandStep.GiveUp, pressed,
                L("Stopped: the character is sitting and didn't stand up (the game doesn't teleport, ride or cast while seated). Stand up, then start again."));
        }
        if (!mayPress) return new StandDecision(StandStep.Wait);
        pressed++;
        lastPress = now;
        return new StandDecision(StandStep.Press, pressed);
    }

    private void Reset()
    {
        pressed = 0;
        seatedSince = null;
        stoodAt = null;
        gaveUp = false;
    }
}
