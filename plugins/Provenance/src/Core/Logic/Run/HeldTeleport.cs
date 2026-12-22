using System;

namespace Provenance.Core.Logic.Run;

/// <summary>
/// What a trip does next about a teleport a stopped trip left behind. <see cref="TakeOver"/>: goes on with it. <see cref="LookUp"/>: the shipped
/// table is still being read. <see cref="Answer"/>: the question has to be answered first. <see cref="Settle"/>: it was, and the cast that
/// follows is being cancelled. <see cref="Choose"/>: the game is free, the trip chooses its aetheryte. <see cref="GiveUp"/>: nobody answered.
/// </summary>
internal enum HeldTeleportStep { TakeOver, LookUp, Answer, Settle, Choose, GiveUp }

/// <summary>
/// The game takes no other teleport while its Aetheryte Ticket question holds one back. One into the goal's zone that a stopped trip left behind
/// is gone on with, unless the shipped table knows no way to the goal from there: it would be paid for only to teleport once more. Then its
/// question is answered first, either way, its cast is cancelled (<see cref="CastToCancel"/>), and the trip chooses among all the aetherytes.
/// </summary>
/// <param name="since">When the trip met it (seconds).</param>
internal sealed class HeldTeleport(double since)
{
    /// <summary>The table is read off the frame in a moment; an answer given meanwhile would be cancelled for nothing.</summary>
    private const double LookUpWithin = 1;
    private const double AnswerWithin = 60;
    /// <summary>Longer than the cast takes to come up (<see cref="CastToCancel"/>): a teleport asked for before that would let it through.</summary>
    private static readonly double SettleFor = CastToCancel.AfterAnswer.TotalSeconds + 0.5;

    private bool clearing;
    private double? answered;

    /// <summary>The trip stood still for this long (seconds) while the game showed a scene.</summary>
    public void Shift(double by) => since += by;

    /// <param name="asking">The game still asks.</param>
    /// <param name="ready">The table has been read (or there is none).</param>
    /// <param name="noWay">The table knows no way to the goal from there; asked once it is ready.</param>
    public HeldTeleportStep Step(double now, bool asking, bool ready, Func<bool> noWay)
    {
        if (!asking)
        {
            clearing = true;
            answered ??= now;
            return now - answered >= SettleFor ? HeldTeleportStep.Choose : HeldTeleportStep.Settle;
        }
        answered = null;
        if (!clearing)
        {
            if (!ready && now - since < LookUpWithin) return HeldTeleportStep.LookUp;
            if (!ready || !noWay()) return HeldTeleportStep.TakeOver;
            clearing = true;
        }
        return now - since >= AnswerWithin ? HeldTeleportStep.GiveUp : HeldTeleportStep.Answer;
    }
}
