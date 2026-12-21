using Gambit.Logic;
using Xunit;

namespace Gambit.Tests;

public class CollectionTests
{
    [Fact]
    public void CardSearchFindsBothNamesRegardlessOfDisplayLanguage()
    {
        Entry[] rows = [Item(1,1,1) with { Name = "Cactuar", German = "Kaktor" }];
        Assert.Single(Collection.Filter(rows, "KAKT", 0));
        Assert.Single(Collection.Filter(rows, "cactuar", 0));
    }
    [Theory]
    [InlineData(Rules.AllOpen, Rules.ThreeOpen)]
    [InlineData(Rules.Chaos, Rules.Order)]
    [InlineData(Rules.Ascension, Rules.Descension)]
    public void ContradictoryRulesHandOver(Rules a, Rules b)
    {
        var labels = new RuleNames(new() { ["A"] = a, ["B"] = b });
        Assert.Null(labels.Parse(["A", "B"]));
    }
    [Fact]
    public void ReadClientRuleNamesAndRefuseAnUnresolvedRoulette()
    {
        var labels = new RuleNames(new Dictionary<string, Rules>
        {
            ["Roulette"] = Rules.Roulette, ["Umkehrung"] = Rules.Reverse, ["Plus"] = Rules.Plus
        });
        Assert.Equal(Rules.Reverse | Rules.Plus, labels.Parse(["Roulette (Umkehrung)", "Plus"]));
        Assert.Null(labels.Parse(["Roulette"]));
        Assert.Null(labels.Parse(["Unknown", "Plus"]));
        Assert.Equal(Rules.None, labels.Parse([]));
    }
    [Fact]
    public void FilterByOwnershipAndLocalisedNameOrNumber()
    {
        Entry[] rows = [Item(1,1,4) with { Name = "Dodo" }, Item(2,1,3,false) with { Name = "Tomberry" }];
        Assert.Equal(2, Assert.Single(Collection.Filter(rows, "TOM", 2)).Id);
        Assert.Equal(1, Assert.Single(Collection.Filter(rows, "1", 1)).Id);
        Assert.Empty(Collection.Filter(rows, "dodo", 2));
    }
    [Fact]
    public void ReversePrefersLowNumbersAndAscensionFavouringOneTypeCanBeatRawPower()
    {
        var cards = Enumerable.Range(1,5).Select(i => Item(i, 2, 6, type: 1))
            .Concat(Enumerable.Range(6,5).Select(i => Item(i, 2, 7)))
            .Append(Item(11, 1, 1)).ToArray();
        Assert.Contains(Deck.Suggest(cards, Rules.Reverse), c => c.Id == 11);
        Assert.All(Deck.Suggest(cards, Rules.Ascension), c => Assert.Equal(1, c.Face.Type));
    }

    [Fact]
    public void CoversDifferentCornersRatherThanFiveIdenticalAttacks()
    {
        var same = Enumerable.Range(1,5).Select(i => Item(i, 3, 5) with { Face = new(8,8,2,2) });
        var cards = same.Append(Item(6,3,4) with { Face = new(1,1,8,8) });
        Assert.Contains(Deck.Suggest(cards, Rules.None), c => c.Id == 6);
    }
    private static Entry Item(int id, int stars, int power, bool owned = true, int type = 0)
        => new(id, $"Face {id}", stars, new(power, power, power, power, type), owned);

    [Fact]
    public void AdviceUsesOnlyRegisteredCardsAndRespectsBothRarityLimits()
    {
        Entry[] cards = [Item(1,5,10), Item(2,5,9), Item(3,4,8), Item(4,4,7),
            Item(5,3,6), Item(6,3,5), Item(7,3,4), Item(8,3,10,false)];
        var deck = Deck.Suggest(cards, Rules.None);
        Assert.Equal([1,3,5,6,7], deck.Select(e => e.Id).Order().ToArray());
        Assert.Empty(Deck.Suggest(cards[..5], Rules.None));
    }
}
