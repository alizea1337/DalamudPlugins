using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Text;

namespace Provenance.Modules.Levequests.Logic;

/// <summary>What the run answers to "Submit additional items?".</summary>
internal enum ContinueAnswer { Another, PauseNoStock, PauseChosenDone, Later }

/// <summary>
/// The continuation after a set: another set while chosen sets remain and the bags hold it. Declining further sets is
/// off until a report shows it working (owner, D12), so a run never declines: short of the next set, or asked again
/// after every chosen set, it pauses for the player. An adopted leve stocks only its next set: short of one it can make,
/// the question is put off ("Decide later.", not a decline), the set is made, and the recipient is asked again.
/// </summary>
internal static class LeveContinue
{
    public static ContinueAnswer Decide(int chosen, int confirmed, bool nextSetInBags, bool adopted = false, bool nextSetProducible = false)
    {
        if (confirmed >= chosen) return ContinueAnswer.PauseChosenDone;
        if (nextSetInBags) return ContinueAnswer.Another;
        return adopted && nextSetProducible ? ContinueAnswer.Later : ContinueAnswer.PauseNoStock;
    }
}

/// <summary>Menu entries matched by the game's own text in the client's language, never by a part of it.</summary>
internal static class LeveMenu
{
    /// <summary>The index of the one entry whose text is exactly <paramref name="label"/> (soft hyphens and glyphs aside), or -1.</summary>
    public static int Find(IReadOnlyList<string> entries, string label)
    {
        var want = GameText.Plain(label);
        if (want.Length == 0) return -1;
        var hits = entries.Select((e, i) => (Text: GameText.Plain(e), i)).Where(e => e.Text == want).ToList();
        return hits.Count == 1 ? hits[0].i : -1;
    }
}
