using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Quests;

/// <summary>
/// What another plugin may ask the quest-chain run for over IPC (<c>Provenance.Quests.Play</c>): only the quests listed in
/// <see cref="Offered"/>, a handful at a time, by their short ids (the Quest sheet row minus 65536). The list is Provenance's
/// promise of what it plays well on its own (talk and travel quests); it grows when a new caller needs more.
/// </summary>
public static class QuestChainRequest
{
    private const uint RowBase = 0x10000;

    /// <summary>Quests in one request at most.</summary>
    public const int MaxQuests = 8;

    /// <summary>Characters of the requester's name kept for the window and the chat.</summary>
    public const int MaxRequesterLength = 32;

    /// <summary>
    /// The quests offered (short ids): the Gold Saucer and its games. 434 "It Could Happen to You" (the Gold Saucer itself),
    /// 437 "Triple Triad Trial", 3201 "Every Little Thing She Does Is Mahjong", 4030 "Open and Inviting" (Triple Triad
    /// tournaments). All are talk-only.
    /// </summary>
    public static readonly IReadOnlySet<uint> Offered = new HashSet<uint> { 434, 437, 3201, 4030 };

    /// <summary>
    /// Prerequisites the Quest sheet doesn't name but the game keeps (Quest sheet rows): "Open and Inviting" comes after the
    /// Triple Triad Trial (the sheet lists none for it; the wiki says tournaments open with the Trial). Used only for a quest
    /// whose sheet row names no previous quest.
    /// </summary>
    public static readonly IReadOnlyDictionary<uint, uint[]> ExtraPrerequisites = new Dictionary<uint, uint[]>
    {
        [RowBase + 4030] = new[] { RowBase + 437 },
    };

    /// <summary>
    /// The request as Quest sheet rows, in the order given, each once; null when it is missing, empty, too long, or names a
    /// quest that isn't offered (a row id instead of a short id included).
    /// </summary>
    public static IReadOnlyList<uint>? Rows(uint[]? shortIds)
    {
        if (shortIds is not { Length: > 0 and <= MaxQuests }) return null;
        if (shortIds.Any(id => !Offered.Contains(id))) return null;
        return shortIds.Distinct().Select(id => RowBase + id).ToList();
    }

    /// <summary>The caller's name as shown: trimmed, without control or private-use characters, cut to <see cref="MaxRequesterLength"/>; "" when none.</summary>
    public static string Requester(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var kept = new StringBuilder(raw.Length);
        foreach (var c in raw)
            if (!char.IsControl(c) && c is < '\uE000' or > '\uF8FF' && !char.IsSurrogate(c)) kept.Append(c);
        var name = kept.ToString().Trim();
        return name.Length > MaxRequesterLength ? name[..MaxRequesterLength].TrimEnd() : name;
    }
}

/// <summary>A quest that has to be complete before a chain's quest can be taken on (the Quest sheet's previous quests).</summary>
/// <param name="MainScenario">Its journal section is the main scenario's (<see cref="MainScenarioSection"/>).</param>
public sealed record ChainPrerequisite(uint Row, string Name, bool MainScenario = false)
{
    /// <summary>The journal sections of the main scenario (<c>JournalSection</c> 0: A Realm Reborn to Endwalker, 1: Dawntrail).</summary>
    public static bool MainScenarioSection(uint section) => section is 0 or 1;
}

/// <summary>A quest of a chain as the game data has it.</summary>
/// <param name="Row">The Quest sheet row (65536 + the short id).</param>
/// <param name="Previous">The quests the game wants complete before this one is offered.</param>
/// <param name="AnyOne">Any one of <paramref name="Previous"/> is enough (the sheet's join "or"); otherwise all of them.</param>
/// <param name="Level">The class level the quest asks for (0: none).</param>
public sealed record ChainQuest(uint Row, string Name, IReadOnlyList<ChainPrerequisite> Previous, bool AnyOne, int Level);

public enum ChainBlock
{
    /// <summary><see cref="ChainVerdict.Next"/> can be played now.</summary>
    None,
    /// <summary>Every quest of the chain is complete.</summary>
    AllDone,
    /// <summary>A quest of the chain needs a quest outside it that isn't complete (<see cref="ChainVerdict.Missing"/>).</summary>
    Prerequisite,
    /// <summary>The class on now is below the next quest's level.</summary>
    Level,
}

/// <param name="Next">The chain's index of the quest played next, or of the quest that stops it.</param>
/// <param name="Missing">For <see cref="ChainBlock.Prerequisite"/>: the quests not complete (any one of them is enough when the quest says so).</param>
public readonly record struct ChainVerdict(ChainBlock Block, int Next, IReadOnlyList<ChainPrerequisite> Missing);

/// <summary>
/// The quest-chain run's plan, from what the journal says: the order (each quest after the chain's quests it needs), which
/// quest is next, and what stops the chain before it is started rather than half-way.
/// </summary>
public static class QuestChain
{
    /// <summary>The chain in the order given, except that a quest comes after the chain's quests it needs (a loop keeps the order given).</summary>
    public static IReadOnlyList<ChainQuest> Order(IReadOnlyList<ChainQuest> chain)
    {
        var placed = new List<ChainQuest>(chain.Count);
        var left = chain.ToList();
        while (left.Count > 0)
        {
            // The first quest whose prerequisites from the chain are all placed; none in a loop, so the first left.
            var ready = left.FirstOrDefault(q => q.Previous.All(p => !left.Any(o => o.Row == p.Row))) ?? left[0];
            placed.Add(ready);
            left.Remove(ready);
        }
        return placed;
    }

    /// <summary>
    /// The quest next, skipping the complete ones; or what stops the chain. A prerequisite earlier in the chain counts as
    /// coming; one outside it that isn't complete stops the chain at the first quest that needs it, even a later one (so
    /// the run doesn't stop half-way). The level is checked for the next quest only, and a quest already in the journal is
    /// played whatever its requirements.
    /// </summary>
    public static ChainVerdict Verdict(IReadOnlyList<ChainQuest> chain, Func<uint, bool> done, Func<uint, bool> accepted, int level)
    {
        var next = -1;
        for (var i = 0; i < chain.Count; i++)
        {
            var quest = chain[i];
            if (done(quest.Row)) continue;
            if (next < 0) next = i;
            if (accepted(quest.Row)) continue;
            var missing = quest.Previous.Where(p => !done(p.Row) && !chain.Take(i).Any(c => c.Row == p.Row)).ToList();
            var met = quest.Previous.Count == 0 || (quest.AnyOne ? missing.Count < quest.Previous.Count : missing.Count == 0);
            if (!met) return new ChainVerdict(ChainBlock.Prerequisite, i, missing);
            if (i == next && quest.Level > level) return new ChainVerdict(ChainBlock.Level, i, Array.Empty<ChainPrerequisite>());
        }
        return next < 0 ? new ChainVerdict(ChainBlock.AllDone, chain.Count, Array.Empty<ChainPrerequisite>())
            : new ChainVerdict(ChainBlock.None, next, Array.Empty<ChainPrerequisite>());
    }

    /// <summary>Why the chain stops, for the player and the caller; null when it can go on or is done.</summary>
    public static string? Reason(ChainVerdict verdict, IReadOnlyList<ChainQuest> chain)
    {
        if (verdict.Next < 0 || verdict.Next >= chain.Count) return null;
        var quest = chain[verdict.Next];
        switch (verdict.Block)
        {
            case ChainBlock.Prerequisite when verdict.Missing.Count == 1:
                var missing = verdict.Missing[0];
                return missing.MainScenario
                    ? L($"\"{quest.Name}\" needs the main scenario quest \"{missing.Name}\" completed first.")
                    : L($"\"{quest.Name}\" needs the quest before it, \"{missing.Name}\", completed first.");
            case ChainBlock.Prerequisite when quest.AnyOne:
                return L($"\"{quest.Name}\" needs one of these quests completed first: {Names(verdict.Missing)}.");
            case ChainBlock.Prerequisite:
                return L($"\"{quest.Name}\" needs these quests completed first: {Names(verdict.Missing)}.");
            case ChainBlock.Level:
                return L($"\"{quest.Name}\" needs level {quest.Level} on the class you're on. Change to a class at level {quest.Level} or higher, then start again.");
            default:
                return null;
        }
    }

    private static string Names(IEnumerable<ChainPrerequisite> quests)
        => string.Join(", ", quests.Select(p => p.MainScenario ? L($"{p.Name} (main scenario)") : p.Name));
}

/// <summary>Where the quest-chain run stands, as <c>Provenance.Quests.Status</c> says it.</summary>
public enum QuestChainState
{
    /// <summary>No run yet, or the caller stopped the last one.</summary>
    Idle,
    Running,
    /// <summary>Under way, but a step is the player's (the detail says what); it carries on once the quest moves on, or on Resume.</summary>
    Waiting,
    /// <summary>The last run played the chain to the end (or found it complete).</summary>
    Done,
    /// <summary>The last run stopped short (the detail says why).</summary>
    Failed,
}

/// <summary>
/// The text of <c>Provenance.Quests.Status</c>: a fixed English word other plugins can read (idle, running, waiting, done,
/// failed), then ": " and the detail in the player's language, on one line. Idle and done have no detail.
/// </summary>
public static class QuestChainStatus
{
    public static string Text(QuestChainState state, string detail)
    {
        var word = state switch
        {
            QuestChainState.Running => "running",
            QuestChainState.Waiting => "waiting",
            QuestChainState.Done => "done",
            QuestChainState.Failed => "failed",
            _ => "idle",
        };
        var line = string.Join(" ", (detail ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim()));
        return state is QuestChainState.Idle or QuestChainState.Done || line.Length == 0 ? word : word + ": " + line;
    }
}
