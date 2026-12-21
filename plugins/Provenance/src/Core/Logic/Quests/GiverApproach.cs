using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Run;

namespace Provenance.Core.Logic.Quests;

public enum GiverAction { Approach, WalkToGiver, Dismount, Talk }

/// <summary>Where to finish a daily giver's trip and when the next interaction can start.</summary>
public static class GiverApproach
{
    // Qhoterl's table during the Qitari dailies in Rak'tika. The clear floor beside it
    // has room to bring down a mount and a five-yalm walk to the giver.
    private static readonly Vector3 Qhoterl = new(787f, -45.9f, -218.6f);
    private static readonly Vector3 TableApproach = new(788f, -45.8f, -214f);

    /// <param name="arrivedFor">The step whose trip just ended here, where Travel's own arrival may stand; null otherwise.</param>
    /// <param name="gameReach">The game's own reach check for the one to talk to; null when it can't be asked.</param>
    internal static bool Reached(bool nearSpot, bool goingToLanding, GiverAction? action, StepKind? arrivedFor = null, bool? gameReach = null)
        => nearSpot || !goingToLanding && (action is GiverAction.Talk or GiverAction.Dismount
            || action == null && (arrivedFor == StepKind.Go || arrivedFor == StepKind.Talk && gameReach == true));

    public static GiverAction Next(float? distance, bool flying, bool mounted, bool? inReach, bool atLanding = false)
    {
        if (flying) return GiverAction.Approach;
        var canTalk = distance <= 6f && (inReach ?? distance <= StepRules.TalkWithin);
        if (mounted && (atLanding || canTalk)) return GiverAction.Dismount;
        if (canTalk) return GiverAction.Talk;
        return atLanding ? GiverAction.WalkToGiver : GiverAction.Approach;
    }

    public static Vector3? Landing(uint territory, uint giver, Vector3 position, IReadOnlyList<SavedLanding>? saved = null)
    {
        if (saved is { Count: > 0 } && SavedLandings.For(saved.Where(s => s.Npc == giver
                && Math.Abs(s.NpcY - position.Y) <= SavedLandings.MatchYalms), territory, new(position.X, position.Z)) is { } own)
            return own.Spot;
        return territory == 817 && giver == 1032643 && Vector3.DistanceSquared(position, Qhoterl) <= 1f
            ? TableApproach : null;
    }

    /// <summary>A turn-in marker or a talk at the Qitari table, so other quest steps keep their own travel rules.</summary>
    public static uint ForStep(QuestScript quest, StepPlan step, uint territory)
    {
        if (territory != 817) return 0;
        var id = step.Kind switch
        {
            StepKind.Talk when step.Target != null => step.Target.BaseId,
            StepKind.Go when step.Level != 0 && StepRules.TurnInSpot(quest)?.Level == step.Level => StepRules.TurnIn(quest),
            _ => 0u,
        };
        return id == 1032643 ? id : 0;
    }
}
