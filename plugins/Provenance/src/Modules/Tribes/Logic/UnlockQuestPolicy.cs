using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Tribes.Logic;

/// <summary>Why an unlock quest is the player's to play, or nothing: Provenance plays it.</summary>
public enum UnlockRule
{
    /// <summary>Provenance plays it.</summary>
    Play,
    /// <summary>Done unseen under a spell: the one step kind the owner keeps with the player.</summary>
    Stealth,
    /// <summary>A step the step engine can't do yet (a solo duty, an escort, a minigame…): a gap, not a rule.</summary>
    NotYet,
    /// <summary>Says something in /say, and the option to leave those out is on.</summary>
    LeftOutSay,
    /// <summary>Not an unlock quest.</summary>
    NotUnlock,
}

/// <summary>A verdict on one unlock quest: Provenance plays it, or the player does, and why (plain words for the card and the log).</summary>
public sealed record UnlockVerdict(UnlockRule Rule, string? Reason)
{
    public bool CanPlay => Rule == UnlockRule.Play;
}

/// <summary>
/// Which unlock quests the Unlock button plays, judged by each quest's data alone: no list of quest numbers, so a later
/// patch's unlock quest is judged the same way.
/// </summary>
/// <remarks>
/// The owner's ruling (2026-12-20): Provenance does every step kind except stealth. A step kind the step engine can't do
/// yet keeps a "can't do … yet" reason naming it; once the engine can, the line goes. /say follows the Tribes option
/// "Leave out quests that /say in public"; emotes follow the engine's own limits (only at someone the quest names, once
/// and one retry), and an emote the quest names nobody for is a gap.
/// </remarks>
public static class UnlockQuestPolicy
{
    /// <summary>The verdict: stealth first (the owner's rule), then the engine's gaps, then the /say option.</summary>
    /// <param name="scriptSays">The quest's script names a /say phrase (read before it's played).</param>
    public static UnlockVerdict Judge(TribeQuest quest, bool leaveOutSay = false, bool scriptSays = false)
    {
        if (quest.Kind != TribeQuestKind.Unlock) return new UnlockVerdict(UnlockRule.NotUnlock, L("Not an unlock quest"));
        if (quest.Has(StepKinds.Stealth))
            return new UnlockVerdict(UnlockRule.Stealth, L("Has you stay unseen under a spell, which stays with you: play this one yourself"));
        if (quest.Has(StepKinds.QuestBattle)) return NotYet(L("Provenance can't do solo duties yet: play this one yourself"));
        if (quest.Has(StepKinds.Escort)) return NotYet(L("Provenance can't do escorts yet: play this one yourself"));
        if (quest.Has(StepKinds.Snipe)) return NotYet(L("Provenance can't do minigames yet: play this one yourself"));
        if (quest.Has(StepKinds.Carry)) return NotYet(L("Provenance can't do carrying something in both arms yet: play this one yourself"));
        if (quest.Has(StepKinds.OtherClass)) return NotYet(L("Provenance can't do a step for another class partway through yet: play this one yourself"));
        if (quest.Has(StepKinds.EmoteUnnamed)) return NotYet(L("Provenance can't do an emote the quest names nobody for yet: play this one yourself"));
        if (leaveOutSay && (scriptSays || quest.Has(StepKinds.Say)))
            return new UnlockVerdict(UnlockRule.LeftOutSay, L("Says a phrase in /say, and you chose to leave those out"));
        return new UnlockVerdict(UnlockRule.Play, null);
    }

    private static UnlockVerdict NotYet(string reason) => new(UnlockRule.NotYet, reason);
}
