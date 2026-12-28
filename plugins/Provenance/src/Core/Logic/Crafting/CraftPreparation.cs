using System;
using System.Linq;

namespace Provenance.Core.Logic.Crafting;

internal enum CraftReadiness { EquipJob, Wait, UseRotation, PlanRotation, Unavailable }

internal enum CraftSetupProgress { Waiting, Applied, TimedOut }

/// <summary>A submitted gearset or recipe change. Opening the mission notebook first needs its list, before a recipe can be selected.</summary>
internal readonly record struct CraftSetupRequest(uint? ExpectedId, DateTime SubmittedAt, TimeSpan ConfirmationWindow, bool Repeated = false)
{
    public CraftSetupProgress Observe(uint? observedId, DateTime now)
    {
        var elapsed = now - SubmittedAt >= ConfirmationWindow;
        // After a retry, either request can produce the first matching observation. Allow the last one time to settle.
        if (observedId.HasValue && (ExpectedId == null || observedId == ExpectedId) && (!Repeated || elapsed))
            return CraftSetupProgress.Applied;
        return elapsed ? CraftSetupProgress.TimedOut : CraftSetupProgress.Waiting;
    }
}

internal enum MissionRecipeInput { OpenList, SelectRow }

/// <summary>One mission recipe may open its list twice and select its row twice, including any recovery after the list closes.</summary>
internal sealed class MissionRecipeSetup(DateTime startedAt)
{
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(12);
    // Four inputs, each with a window to submit it and a window to observe it.
    private readonly DateTime finishBy = startedAt + Window * 8;
    private readonly (int Sent, bool Outstanding)[] inputs = new (int, bool)[2];

    public bool Expired(DateTime now) => now >= finishBy;

    public bool TrySubmit(MissionRecipeInput input, DateTime now, out bool repeated)
    {
        ref var state = ref inputs[(int)input];
        repeated = state.Outstanding;
        if (state.Sent >= 2 || now + Window > finishBy) return false;
        state.Sent++;
        state.Outstanding = true;
        return true;
    }

    public void Confirm(MissionRecipeInput input) => inputs[(int)input].Outstanding = false;
}

/// <summary>Checks live stats before a recipe uses a rotation, including after a gathering window.</summary>
internal sealed class CraftPreparation
{
    private int[]? previous;
    private DateTime stableAt;
    private DateTime? started;

    /// <param name="lastPlan">The class and stats the last craft was planned with; null when the class, the gear or the food changed since.</param>
    public CraftReadiness Check(uint equippedJob, uint recipeJob, int[] stats, int[]? rotationStats, DateTime now, (uint Job, int[] Stats)? lastPlan = null)
    {
        if (equippedJob != 0 && equippedJob != recipeJob) return CraftReadiness.EquipJob;
        started ??= now;
        if (equippedJob == 0 || stats[0] <= 0)
            previous = null;
        else if (rotationStats != null && stats.SequenceEqual(rotationStats))
            return CraftReadiness.UseRotation;
        // Already settled for the craft before: nothing to wait for.
        else if (lastPlan is { } last && last.Job == equippedJob && stats.SequenceEqual(last.Stats))
            return CraftReadiness.PlanRotation;
        else if (previous == null || !stats.SequenceEqual(previous))
        {
            previous = stats;
            stableAt = now.AddSeconds(1.5);
        }
        else if (now >= stableAt)
            return CraftReadiness.PlanRotation;
        return now - started.Value >= TimeSpan.FromSeconds(15) ? CraftReadiness.Unavailable : CraftReadiness.Wait;
    }
}
