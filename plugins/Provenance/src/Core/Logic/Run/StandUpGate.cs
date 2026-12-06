using System;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Run;

/// <summary>What to do about a seated character while an activity works.</summary>
public enum StandStep
{
    /// <summary>Nothing to stand up for (or no activity works): the activities go on.</summary>
    Go,
    /// <summary>Use the stand-up now (<see cref="StandDecision.Attempt"/> says which try); the activities wait.</summary>
    Press,
    /// <summary>The activities wait: the stand-up is under way, or the game can't take it for a moment.</summary>
    Wait,
    /// <summary>The character stays seated: pause (or stop) the activities.</summary>
    GiveUp,
}

/// <param name="Stood">On the first <see cref="StandStep.Go"/> after the character stood up from a seat.</param>
public readonly record struct StandDecision(StandStep Step, int Attempt = 0, bool Stood = false);

/// <summary>What the game side tells <see cref="StandUpGate"/> this frame.</summary>
/// <param name="Working">Some activity acts on its own right now.</param>
/// <param name="Seated">The character sits (<see cref="StandUpGate.SeatCounts"/>).</param>
/// <param name="Asked">The run was about to do something the game refuses while seated (teleport, ride, walk, talk, open a node, cast, craft).</param>
/// <param name="Started">An activity started or resumed this frame.</param>
/// <param name="CanStand">The seat names an emote to stand up with; without one nothing would be sent.</param>
/// <param name="MayPress">The game would take the emote now (not casting, fishing, gathering, crafting, mounted, in an event).</param>
/// <param name="Busy">A loading screen or a cutscene: its time doesn't count towards <see cref="StandUpGate.Limit"/>.</param>
/// <param name="OwnPose">The seat is the run's own (a quest step had the character sit): it isn't undone.</param>
public readonly record struct StandView(bool Working, bool Seated, bool Asked = false, bool Started = false, bool CanStand = true,
    bool MayPress = true, bool Busy = false, bool OwnPose = false);

/// <summary>
/// A character sitting (/sit on a chair, /groundsit, lying in a bed) can't teleport, mount up or cast; the game just
/// says "Unable to execute command while in that position.". A player may sit while the run only waits (a dock, a voyage, a
/// closed node) and stays seated; only when the run is about to act (<see cref="StandView.Asked"/>), or starts or resumes,
/// with the character seated do the activities wait while it stands up: one try, one more after <see cref="PerTry"/>, then it
/// gives up. Once standing, a short settle lets the animation end before anything is cast. Every wait is bounded:
/// <see cref="Limit"/> of time the game could have taken it (a loading screen or a cutscene doesn't count), and
/// <see cref="OuterLimit"/> however busy the game was.
/// </summary>
public sealed class StandUpGate
{
    public const int Tries = 2;
    /// <summary>How long each try gets to show the character standing (the animation takes about a second).</summary>
    public static readonly TimeSpan PerTry = TimeSpan.FromSeconds(3);
    /// <summary>After standing up, before the activities go on.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(0.5);
    /// <summary>The longest the activities are held for one seat, counting only time the game wasn't busy.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    /// <summary>The longest they are held for one seat whatever happens.</summary>
    public static readonly TimeSpan OuterLimit = TimeSpan.FromSeconds(60);
    /// <summary>One frame never counts for more than this (a hitch or a frame after a loading screen).</summary>
    private static readonly TimeSpan LongestFrame = TimeSpan.FromSeconds(1);

    /// <summary>What a paused activity says when the character didn't stand up.</summary>
    public static string PauseReason
        => L("Paused: the character is sitting and didn't stand up (the game doesn't teleport, ride or cast while seated). Stand up, then resume.");

    /// <summary>What an activity that can't pause says when it is stopped for it.</summary>
    public static string StopReason
        => L("Stopped: the character is sitting and didn't stand up (the game doesn't teleport, ride or cast while seated). Stand up, then start again.");

    /// <summary>
    /// The character counts as seated: the "in position" mode or the "in that position" condition, but not with the rod out, on a
    /// node or at the crafting log (sitting while fishing is the fishing's own pose, and the fisher must not be held).
    /// </summary>
    public static bool SeatCounts(bool inPositionMode, bool inThatPosition, bool fishing, bool gathering, bool crafting)
        => (inPositionMode || inThatPosition) && !fishing && !gathering && !crafting;

    private bool engaged;
    private int pressed;
    private DateTime engagedAt, lastPress, lastFrame;
    private TimeSpan held;
    private DateTime? stoodAt;
    private bool gaveUp;

    public StandDecision Next(DateTime now, StandView v)
    {
        if (!v.Working || v.OwnPose)
        {
            Reset();
            return new StandDecision(StandStep.Go);
        }
        if (!engaged)
        {
            if (!v.Seated || !v.Asked && !v.Started) return new StandDecision(StandStep.Go);
            engaged = true;
            engagedAt = lastFrame = now;
        }
        if (!v.Seated)
        {
            stoodAt ??= now;
            if (now - stoodAt < Settle) return new StandDecision(StandStep.Wait);
            var stood = !gaveUp;
            Reset();
            return new StandDecision(StandStep.Go, Stood: stood);
        }
        stoodAt = null;
        // Said once; a run still working isn't held for ever, and no further emote goes out for this seat.
        if (gaveUp) return new StandDecision(StandStep.Go);
        var frame = now - lastFrame;
        lastFrame = now;
        if (!v.Busy) held += frame > LongestFrame ? LongestFrame : frame < TimeSpan.Zero ? TimeSpan.Zero : frame;
        if (pressed > 0 && now - lastPress < PerTry && now - engagedAt < OuterLimit) return new StandDecision(StandStep.Wait);
        if (pressed >= Tries || held >= Limit || now - engagedAt >= OuterLimit)
        {
            gaveUp = true;
            return new StandDecision(StandStep.GiveUp, pressed);
        }
        if (v.Busy || !v.MayPress || !v.CanStand) return new StandDecision(StandStep.Wait);
        pressed++;
        lastPress = now;
        return new StandDecision(StandStep.Press, pressed);
    }

    private void Reset()
    {
        engaged = false;
        pressed = 0;
        held = TimeSpan.Zero;
        stoodAt = null;
        gaveUp = false;
    }
}
