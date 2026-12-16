using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Quests;
using Provenance.Core.Logic.Text;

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
    /// <summary>
    /// Whether one of the window's texts is the leve's name: soft hyphens and the game's glyphs dropped as the module
    /// compares leve names (<see cref="GameText.Plain"/>), then spaces and case as the quest windows are compared.
    /// </summary>
    public static bool Ours(IEnumerable<string> texts, string leveName)
    {
        var name = Same(leveName);
        return name.Length > 0 && texts.Any(t => Same(t).Equals(name, StringComparison.CurrentCultureIgnoreCase));
    }

    private static string Same(string text) => StepRules.Normal(GameText.Plain(text));

    public static RewardMove Decide(IEnumerable<string> texts, string leveName, int choices, bool canComplete, bool pressed, bool receiptLate)
    {
        if (choices > 0 || !Ours(texts, leveName)) return RewardMove.Player;
        if (pressed) return receiptLate ? RewardMove.Player : RewardMove.Wait;
        return canComplete ? RewardMove.Press : RewardMove.Wait;
    }
}

/// <summary>Where a fresh reward window's texts stand: still filling in, settled, or not settled in time.</summary>
public enum SettleState { Waiting, Settled, TimedOut }

/// <summary>
/// A fresh reward window fills in its texts (and its reward slots) over a few frames: it is read only once its texts are
/// there and the same on two frames in a row, within <see cref="Limit"/> of the first look. Once settled it stays settled
/// until <see cref="Reset"/>.
/// </summary>
public sealed class RewardSettle
{
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(2);

    private HashSet<string>? last;
    private DateTime? since;
    private bool settled;

    public void Reset()
    {
        last = null;
        since = null;
        settled = false;
    }

    public SettleState Observe(IReadOnlyCollection<string> texts, DateTime now)
    {
        if (settled) return SettleState.Settled;
        since ??= now;
        var same = texts.Count > 0 && last != null && last.SetEquals(texts);
        last = new HashSet<string>(texts, StringComparer.CurrentCultureIgnoreCase);
        if (same) settled = true;
        return settled ? SettleState.Settled : now - since >= Limit ? SettleState.TimedOut : SettleState.Waiting;
    }
}
