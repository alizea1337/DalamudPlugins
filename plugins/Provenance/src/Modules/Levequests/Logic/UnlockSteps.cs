using Provenance.Core.Logic.Quests;

namespace Provenance.Modules.Levequests.Logic;

/// <summary>What the unlock run does for a counter: take its quest on, play the quest on, or stop with why.</summary>
public enum UnlockMove { Accept, Play, NothingLocked, NeedsQuest, NeedsLevel, Unknown }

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
        UnlockState.Available or UnlockState.NeedsBattleTrial => UnlockMove.Accept,
        UnlockState.NeedsQuest => UnlockMove.NeedsQuest,
        UnlockState.NeedsLevel => UnlockMove.NeedsLevel,
        UnlockState.Open or UnlockState.ProbablyOpen => UnlockMove.NothingLocked,
        _ => UnlockMove.Unknown,
    };

    /// <summary>A step the run plays itself: waiting, talking, going somewhere, getting off a mount, or the quest done.</summary>
    public static bool Plays(StepKind kind) => kind is StepKind.Wait or StepKind.Done or StepKind.Talk or StepKind.Go or StepKind.Dismount;
}
