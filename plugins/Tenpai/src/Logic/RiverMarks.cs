namespace Tenpai.Logic;

/// <summary>
/// Learns how the table marks a tile thrown right after it was drawn (the game's help calls it a dark highlight) from the own
/// discards, whose origin is known. It answers once a look of each kind was seen twice and none looks like one of the other
/// kind. A look seen once, such as a tile still fading in, says nothing.
/// </summary>
internal sealed class RiverMarks
{
    private readonly List<string> drawn = [], held = [];

    private bool Enough => drawn.Any(l => Twice(drawn, l)) && held.Any(l => Twice(held, l));
    private bool Known => Enough && !drawn.Intersect(held).Any();

    /// <summary>One own discard's look, and whether it was the drawn tile. True when that is worth a line: there is enough now, or what was known is wrong.</summary>
    public bool Learn(string look, bool drawn)
    {
        bool enough = Enough, known = Known;
        (drawn ? this.drawn : held).Add(look);
        return Enough && !enough || known && !Known;
    }

    /// <summary>Whether a tile that looks like this was thrown right after it was drawn; null while that can't be told.</summary>
    public bool? Drawn(string look) => !Known ? null : Twice(drawn, look) ? true : Twice(held, look) ? false : null;

    private static bool Twice(List<string> seen, string look) => seen.Count(l => l == look) > 1;

    public override string ToString() => (Known ? "The table's marking is recognised: " : "The table's marking can't be told apart: ")
        + $"{string.Join(" or ", drawn.Distinct())} for a drawn tile, {string.Join(" or ", held.Distinct())} for one from the hand";
}
