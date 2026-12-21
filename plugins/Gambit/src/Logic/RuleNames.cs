namespace Gambit.Logic;

internal sealed class RuleNames(Dictionary<string, Rules> names)
{
    public Rules? Parse(IEnumerable<string> lines)
    {
        Rules result = Rules.None;
        foreach (var line in lines)
        {
            string label = line.Trim().Replace('（', '(').Replace('）', ')');
            int start = label.IndexOf('(');
            if (start >= 0 && label.EndsWith(')') &&
                names.GetValueOrDefault(label[..start].Trim()) == Rules.Roulette)
                label = label[(start + 1)..^1].Trim();
            if (!names.TryGetValue(label, out var rule) || rule is Rules.None or Rules.Roulette) return null;
            result |= rule;
        }
        if (result.HasFlag(Rules.AllOpen | Rules.ThreeOpen) || result.HasFlag(Rules.Chaos | Rules.Order)
            || result.HasFlag(Rules.Ascension | Rules.Descension)) return null;
        return result;
    }
}
