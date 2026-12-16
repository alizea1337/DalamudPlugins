using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Quests;
using Provenance.Core.Logic.Text;

namespace Provenance.Modules.Relics.Logic;

/// <summary>The German question names the class, the English answer does. Bind the entire gap.</summary>
internal sealed record RelicClassChoice(QuestionShape Prompt, QuestionShape Leave, QuestionShape Proceed)
{
    public int Find(string prompt, IReadOnlyList<string> entries, string job)
    {
        if (entries.Count != 2 || string.IsNullOrWhiteSpace(job) || Leave.Parts.Count != 1
            || Prompt.Parts.Count + Proceed.Parts.Count != 3 || !Matches(Prompt, prompt, job)) return -1;

        var leave = Leave.Fits(StepRules.Normal(entries[0])) ? 0 : Leave.Fits(StepRules.Normal(entries[1])) ? 1 : -1;
        if (leave < 0 || Leave.Fits(StepRules.Normal(entries[1 - leave]))) return -1;
        return Matches(Proceed, entries[1 - leave], job) ? 1 - leave : -1;
    }

    private static bool Matches(QuestionShape shape, string text, string job)
    {
        text = StepRules.Normal(text);
        if (!shape.Fits(text)) return false;
        if (shape.Parts.Count == 1) return true;
        var start = shape.Parts[0];
        var end = shape.Parts[1];
        return QuestionShape.Of(start, job, end).Fits(text)
            || QuestionShape.Of(start, "a ", job, end).Fits(text)
            || QuestionShape.Of(start, "an ", job, end).Fits(text);
    }
}
