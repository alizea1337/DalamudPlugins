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

    /// <summary>Report the matching sheet entry. Live dialogue may contain private names.</summary>
    public static string HeldQuestion(string text, IEnumerable<string> questPrompts)
    {
        var asked = StepRules.Normal(text);
        return questPrompts.FirstOrDefault(prompt => asked.Length > 0
            && asked.Equals(StepRules.Normal(prompt), StringComparison.CurrentCultureIgnoreCase)) ?? "?";
    }

    public static string Question(string text, IEnumerable<string> known)
        => StepRules.KnownQuestion(text, known) ? "known Yes/No question open" : "unrecognised Yes/No question open";
}
