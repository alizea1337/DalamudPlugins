namespace Gambit.Logic;

/// <summary>One step of a counted achievement (Triple Team, Triple-decker): its name from the Achievement sheet and the count it needs.</summary>
internal sealed record Tier(string En, string De, int Need);

/// <summary>Where a count stands against an achievement's steps: how many reached, the next one and how far off it is.</summary>
internal sealed record TierProgress(int Count, int Reached, int Total, Tier? Next, int Left);

internal static class Tiers
{
    public static TierProgress Progress(int count, IEnumerable<Tier> tiers)
    {
        var sorted = tiers.OrderBy(t => t.Need).ToArray();
        var reached = sorted.Count(t => count >= t.Need);
        var next = reached < sorted.Length ? sorted[reached] : null;
        return new(count, reached, sorted.Length, next, next == null ? 0 : next.Need - count);
    }
}
