using Gambit.Logic;
using Xunit;

namespace Gambit.Tests;

/// <summary>Deck advice against the whole card list, every card owned, checked against the community's decks
/// (.scratch/research/gambit-decks/community.md: ffxivcollect decks 67, 69 and 74 with their listed alternatives).</summary>
public class DeckTests
{
    private static readonly Entry[] All = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "TriadCards.csv"))
        .Where(line => !line.StartsWith('#'))
        .Select(line => line.Split(',', 8))
        .Select(f => new Entry(int.Parse(f[0]), f[7], int.Parse(f[1]),
            new(int.Parse(f[2]), int.Parse(f[3]), int.Parse(f[4]), int.Parse(f[5]), int.Parse(f[6])), true))
        .ToArray();

    private static string Names(Entry[] deck) => string.Join(", ", deck.Select(e => e.Name));
    private static bool DoubleAce(Entry e) => e.Stars == 5 && new[] { 0, 1, 2, 3 }.Count(d => e.Face.Side(d) == 10) >= 2;

    [Fact]
    public void TheGeneralDeckIsTheCommunitysTopDeckOrItsListedAlternatives()
    {
        // Deck 69: Therion, Diablo Armament, Ysayle, Estinien, Lucia goe Junius. Its listed alternatives: 3-star Lyna,
        // Goldor, Hilda, The Griffin, Phoebad, Gancanagh; 4-star Cid Garlond, Ran'jit, Aymeric; 5-star Ardbert, Zeromus
        // and "any 5-star card with double A's".
        string[] approved = ["Therion", "Diablo Armament", "Ysayle", "Estinien", "Lucia goe Junius", "Lyna", "Goldor", "Hilda",
            "The Griffin", "Phoebad", "Gancanagh", "Cid Garlond", "Ran'jit", "Aymeric", "Ardbert", "Zeromus"];
        var deck = Deck.Suggest(All, Rules.None);
        Assert.All(deck, e => Assert.True(approved.Contains(e.Name) || DoubleAce(e), $"{e.Name} in {Names(deck)}"));
        // Every corner faces its two neighbours with sides of 8 or more.
        for (int role = 0; role < 4; role++)
            Assert.True(Math.Min(deck[role].Face.Side(role), deck[role].Face.Side((role + 1) % 4)) >= 8, Names(deck));
        // A near-match: Estinien and Lucia from deck 69, Cid Garlond and Goldor from its alternatives (in place of Diablo
        // Armament and Ysayle, two points behind), and Squall Leonhart as the double-A 5-star instead of Therion.
        Assert.Equal("Estinien, Cid Garlond, Goldor, Lucia goe Junius, Squall Leonhart", Names(deck));
    }

    [Fact]
    public void TheReverseDeckIsTheCommunitysReverseDeckOrItsListedAlternatives()
    {
        // Deck 67: Gaelicat, Great Azuro, Colibri, Hippo Cart, Rampart; alternatives Amalj'aa, Moogle, Stormblood Tataru
        // Taru, Namazu, Karakuri Hanya, Chocobo, Deepeye, N-7000, Lord and Lady Chai.
        string[] approved = ["Gaelicat", "Great Azuro", "Colibri", "Hippo Cart", "Rampart", "Amalj'aa", "Moogle",
            "Stormblood Tataru Taru", "Namazu", "Karakuri Hanya", "Chocobo", "Deepeye", "N-7000", "Lord and Lady Chai"];
        var deck = Deck.Suggest(All, Rules.Reverse);
        Assert.All(deck, e => Assert.Contains(e.Name, approved));
    }

    [Fact]
    public void TheFallenAceDeckIsTheCommunitysFallenAceDeckOrItsListedAlternatives()
    {
        // Deck 74: Ran'jit, Magus Sisters, Ardbert, The Griffin, Asahi sas Brutus; alternatives Ysayle, Lyna, Hilda,
        // Phoebad, Aymeric, Anima, Zeromus, Therion. No As, and a 1 on every card.
        string[] approved = ["Ran'jit", "Magus Sisters", "Ardbert", "The Griffin", "Asahi sas Brutus", "Ysayle", "Lyna",
            "Hilda", "Phoebad", "Aymeric", "Anima", "Zeromus", "Therion"];
        var deck = Deck.Suggest(All, Rules.FallenAce);
        Assert.All(deck, e => Assert.Contains(e.Name, approved));
    }

    [Fact]
    public void AscensionBuildsTheBestDeckForEachTypeAndKeepsTheBest()
    {
        // Type 1 has the strongest cards, but they are all 5-star and a deck holds one; five type-2 cards make the better deck.
        var cards = Enumerable.Range(1, 5).Select(i => Item(i, 5, 8, type: 1))
            .Concat(Enumerable.Range(6, 5).Select(i => Item(i, 3, 7, type: 2))).ToArray();
        Assert.All(Deck.Suggest(cards, Rules.Ascension), e => Assert.Equal(2, e.Face.Type));
        // Descension under Reverse helps a type the same way.
        Assert.All(Deck.Suggest(cards.Select(e => e with { Face = e.Face with { Top = 11 - e.Face.Top, Right = 11 - e.Face.Right,
            Bottom = 11 - e.Face.Bottom, Left = 11 - e.Face.Left } }), Rules.Descension | Rules.Reverse), e => Assert.Equal(2, e.Face.Type));
    }

    [Fact]
    public void AnAscensionTieGoesToTheLowestTypeAsOneWholeDeck()
    {
        // Two equal types, type 3 listed first: the deck is all type 1, never a mix.
        var cards = Enumerable.Range(1, 5).Select(i => Item(i, 3, 6, type: 3))
            .Concat(Enumerable.Range(6, 5).Select(i => Item(i, 3, 6, type: 1))).ToArray();
        Assert.All(Deck.Suggest(cards, Rules.Ascension), e => Assert.Equal(1, e.Face.Type));
    }

    [Fact]
    public void ChaosPrefersACardStrongInEveryDirection()
    {
        // One 5-star fits; the rest are 1-star fillers. 8/8/2/2 holds one corner well, 7/7/7/7 any side.
        Entry[] cards = [Item(1, 5, 7), Item(2, 5, 0) with { Face = new(8, 8, 2, 2) },
            ..Enumerable.Range(3, 4).Select(i => Item(i, 1, 1))];
        Assert.Contains(Deck.Suggest(cards, Rules.None), e => e.Id == 2);
        Assert.Contains(Deck.Suggest(cards, Rules.Chaos), e => e.Id == 1);
    }

    private static Entry Item(int id, int stars, int power, int type = 0)
        => new(id, $"Face {id}", stars, new(power, power, power, power, type), true);
}
