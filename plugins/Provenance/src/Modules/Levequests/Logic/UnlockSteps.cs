using Provenance.Core.Logic.Quests;

namespace Provenance.Modules.Levequests.Logic;

/// <summary>What the unlock run does for a counter: take its quest on, play the quest on, or stop with why.</summary>
public enum UnlockMove { Accept, Play, NothingLocked, NeedsQuest, NeedsLevel, NeedsBattleTrial, Unknown }

/// <summary>
/// The unlock run's rules: which counter state it can act on, and which quest steps it plays itself (talking and going
/// places only). Any other step (a fight, a battle trial, a scene, an item to use, an emote) pauses the run for the player,
/// and the run picks up from the quest's progress in the game when it is started again.
/// </summary>
internal static class UnlockSteps
{
    public static UnlockMove For(CounterStatus? next) => next?.State switch
    {
        null => UnlockMove.NothingLocked,
        UnlockState.Accepted => UnlockMove.Play,
        UnlockState.Available => UnlockMove.Accept,
        // A battle trial is the player's: the run doesn't take that quest on.
        UnlockState.NeedsBattleTrial => UnlockMove.NeedsBattleTrial,
        UnlockState.NeedsQuest => UnlockMove.NeedsQuest,
        UnlockState.NeedsLevel => UnlockMove.NeedsLevel,
        UnlockState.Open or UnlockState.ProbablyOpen => UnlockMove.NothingLocked,
        _ => UnlockMove.Unknown,
    };

    /// <summary>
    /// A counter whose quest asks for a battle class and is still waiting on the player (a battle trial, or a battle level
    /// not reached yet): the run can take the player to the quest's giver, and nothing more (no class change, no talk).
    /// </summary>
    public static bool CanVisitGiver(CounterStatus status)
        => status.Counter.BattleTrial && status.Quest != 0 && status.State is UnlockState.NeedsBattleTrial or UnlockState.NeedsLevel;

    /// <summary>Crafting and gathering classes (Carpenter 8 … Fisher 18): the unlock run never runs on a battle class.</summary>
    public static bool HandOrLand(uint job) => job is >= 8 and <= 18;

    /// <summary>
    /// The class the unlock runs on: the current one when it crafts or gathers, else the page's class, else any crafting or
    /// gathering class with a gearset; 0 when there's none (the run refuses).
    /// </summary>
    public static uint JobFor(uint current, uint preferred, System.Func<uint, bool> hasGearset)
    {
        if (HandOrLand(current)) return current;
        if (HandOrLand(preferred) && hasGearset(preferred)) return preferred;
        for (var job = 8u; job <= 18; job++)
            if (hasGearset(job)) return job;
        return 0;
    }

    /// <summary>A step the run plays itself: waiting, talking, going somewhere, getting off a mount, or the quest done.</summary>
    public static bool Plays(StepKind kind) => kind is StepKind.Wait or StepKind.Done or StepKind.Talk or StepKind.Go or StepKind.Dismount;
}
