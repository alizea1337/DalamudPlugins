using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Quests;

namespace Provenance.Modules.Levequests.Logic;

/// <summary>What a run does with a reward window (<c>JournalResult</c>) after the last set.</summary>
public enum RewardMove { Press, Wait, Player }

/// <summary>
/// The reward window after a leve's last set (D2, "collect the reward"): it is the run's only when one of its texts is
/// the leve's name, and it is pressed (Complete) once only when it offers no reward to choose. Anything else, and a
/// receipt (the journal entry closed, the window gone) that doesn't come after the press, is left to the player.
/// </summary>
public static class LeveReward
{
    /// <summary>Whether one of the window's texts is the leve's name (compared as the quest windows are).</summary>
    public static bool Ours(IEnumerable<string> texts, string leveName)
    {
        var name = StepRules.Normal(leveName);
        return name.Length > 0 && texts.Any(t => StepRules.Normal(t).Equals(name, StringComparison.CurrentCultureIgnoreCase));
    }

    public static RewardMove Decide(IEnumerable<string> texts, string leveName, int choices, bool canComplete, bool pressed, bool receiptLate)
    {
        if (choices > 0 || !Ours(texts, leveName)) return RewardMove.Player;
        if (pressed) return receiptLate ? RewardMove.Player : RewardMove.Wait;
        return canComplete ? RewardMove.Press : RewardMove.Wait;
    }
}
