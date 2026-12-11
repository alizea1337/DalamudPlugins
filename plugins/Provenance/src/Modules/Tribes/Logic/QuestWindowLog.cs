using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Tribes.Logic;

internal static class QuestWindowLog
{
    public static string Menu(string prompt, IReadOnlyList<string> entries, IEnumerable<QuestScript> quests)
    {
        // A window can belong to another player. Only sheet text from the watched quests may reach the log.
        var sheetText = quests.SelectMany(q => q.MenuPrompts.Concat(q.MenuAnswers).Append(q.Name))
            .Select(StepRules.Normal).Where(text => text.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string Label(string live) => sheetText.TryGetValue(StepRules.Normal(live), out var canonical) ? canonical : "?";
        return $"menu \"{Label(prompt)}\": [{string.Join(" / ", entries.Select(Label))}]";
    }

    public static string Question(string text, IEnumerable<string> known)
        => StepRules.KnownQuestion(text, known) ? "known Yes/No question open" : "unrecognised Yes/No question open";

    /// <summary>Keep unrelated player text out of bug reports unless the player opts in.</summary>
    public static string HeldQuestion(string text, bool knownRewardText, bool includeUnrecognisedText)
    {
        if (!knownRewardText && !includeUnrecognisedText) return "prompt text withheld (unrecognised dialogue logging is off)";
        var line = string.Join(" | ", text.Split('\n').Select(part => part.Trim()).Where(part => part.Length > 0));
        const int Limit = 512;
        if (line.Length > Limit) line = line[..Limit] + "…";
        return $"prompt: [{line}]";
    }
}
