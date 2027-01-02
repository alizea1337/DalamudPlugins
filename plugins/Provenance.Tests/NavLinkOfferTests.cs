using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav.Links;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// Which of a zone's links are offered to the planner, from what the game says now, and how a menu entry is matched
/// against the game's own text in every client language.
/// </summary>
public class NavLinkOfferTests
{
    private static NavLink Link(uint id, LinkTableKind kind = LinkTableKind.Lift, int grade = 0, uint from = 0, uint stop = 0, uint place = 0, uint[]? quests = null)
        => new(id, 1, kind, new LinkHolder(LinkTrigger.Npc, id), default, new Vector3(100, 0, 0), kind is LinkTableKind.Lift or LinkTableKind.Ferry ? id : 0, stop, place, 0,
            quests ?? Array.Empty<uint>(), false, grade, false, from, "");

    private static uint[] Offered(LinkFacts facts, params NavLink[] links) => LinkOffer.Usable(links, facts, default).Select(l => l.Id).ToArray();

    [Fact]
    public void ACosmicStopIsOfferedOnlyFromItsDevelopmentGradeOn()
    {
        var early = Link(1, LinkTableKind.Cosmoliner, grade: 3);
        var later = Link(2, LinkTableKind.Elevator, grade: 186);
        var always = Link(3, LinkTableKind.Cosmoliner);

        Assert.Equal(new[] { 1u, 3u }, Offered(new LinkFacts { Grade = 150 }, early, later, always));
        Assert.Equal(new[] { 1u, 2u, 3u }, Offered(new LinkFacts { Grade = 186 }, early, later, always));
        // Not known: no stop that needs a grade is planned.
        Assert.Equal(new[] { 3u }, Offered(new LinkFacts { Grade = null }, early, later, always));
    }

    [Fact]
    public void AFerryWithALevelIsLeftOutOnlyWhenNoClassHasReachedIt()
    {
        // The game's own numbers of the ferry between the Silver Bazaar and Crescent Cove; the lift has no level, the last warp no row.
        var links = ZoneLinks.WithLevels([Link(1, LinkTableKind.Ferry), Link(2), Link(3, LinkTableKind.Ferry)], warp => warp switch { 1 => 12, 2 => 0, _ => null });

        Assert.Equal(new[] { 2u, 3u }, Offered(new LinkFacts { HighestLevel = 11 }, [.. links]));
        Assert.Equal(new[] { 1u, 2u, 3u }, Offered(new LinkFacts { HighestLevel = 12 }, [.. links]));
        // The level can't be read: offered, and the ferryman says no if it is too low.
        Assert.Equal(new[] { 1u, 2u, 3u }, Offered(new LinkFacts(), [.. links]));
    }

    [Fact]
    public void DirectTripsKeepLiftsAndPadsButNeverOpenAShardMenu()
    {
        var kugane = Link(1, LinkTableKind.Shard, from: 111, stop: 115);
        var ward = Link(2, LinkTableKind.HousingShard, place: 201);
        var lift = Link(3);
        var pad = Link(4, LinkTableKind.Teleporter) with { Holder = new LinkHolder(LinkTrigger.Pad, 4) };
        NavLink[] links = [kugane, ward, lift, pad];

        Assert.Equal(links, LinkOffer.Usable(links, new LinkFacts(), default));
        Assert.Equal(new[] { lift, pad }, LinkOffer.Usable(links, new LinkFacts(), new LinkRules(NoShards: true)));
    }

    [Fact]
    public void ATripForAnotherPluginNeverTakesALinkThatCostsGil()
    {
        var ferry = Link(1, LinkTableKind.Ferry) with { Gil = 40 };
        var freeFerry = Link(2, LinkTableKind.Ferry);
        var lift = Link(3);
        NavLink[] links = [ferry, freeFerry, lift];

        // Provenance's own trips take a paid ferry when it is quicker (the owner's rule: the fee is never part of the cost).
        Assert.Equal(links, LinkOffer.Usable(links, new LinkFacts(), default));
        Assert.Equal(new[] { freeFerry, lift }, LinkOffer.Usable(links, new LinkFacts(), new LinkRules(NoPaid: true)));
    }

    [Fact]
    public void ATripWithoutARuleIsOfferedShardsAndPaidLinks()
    {
        NavLink[] links = [Link(1, LinkTableKind.Shard, from: 111, stop: 115), Link(2, LinkTableKind.HousingShard, place: 201), Link(3, LinkTableKind.Ferry) with { Gil = 40 }];

        Assert.Equal(links, LinkOffer.Usable(links, new LinkFacts(), default(LinkRules)));
        // Both rules at once: none of them.
        Assert.Empty(LinkOffer.Usable(links, new LinkFacts(), new LinkRules(NoShards: true, NoPaid: true)));
    }

    [Fact]
    public void AFareTheGameChangedSinceTheTableWasBuiltCounts()
    {
        // A patch put 60 gil on a ferry the table has as free, and made the 40 gil one free.
        var (free, paid, unknown) = (Link(1, LinkTableKind.Ferry), Link(2, LinkTableKind.Ferry) with { Gil = 40 }, Link(3, LinkTableKind.Ferry) with { Gil = 40 });
        // An aethernet hop is no warp: it has no fare to ask for.
        var hop = Link(4, LinkTableKind.Shard, from: 10, stop: 11);
        var links = ZoneLinks.WithFares([free, paid, unknown, hop], warp => warp switch { 1 => 60, 2 => 0, 3 => null, _ => throw new ArgumentOutOfRangeException(nameof(warp)) });

        Assert.Equal([60, 0, 40, 0], links.Select(l => l.Gil));
        Assert.Equal(new[] { 2u, 4u }, LinkOffer.Usable(links, new LinkFacts(), new LinkRules(NoPaid: true)).Select(l => l.Id));
        Assert.Equal(new[] { 2u, 3u, 4u }, Offered(new LinkFacts { Gil = 50 }, [.. links]));
    }

    [Fact]
    public void ALinkTheBagsCannotPayForIsNotOffered()
    {
        var ferry = Link(1, LinkTableKind.Ferry) with { Gil = 40 };
        var lift = Link(2);

        Assert.Equal(new[] { 2u }, Offered(new LinkFacts { Gil = 39 }, ferry, lift));
        Assert.Equal(new[] { 1u, 2u }, Offered(new LinkFacts { Gil = 40 }, ferry, lift));
        // Not read: offered (the ferry says so itself when the fare is missing).
        Assert.Equal(new[] { 1u, 2u }, Offered(new LinkFacts(), ferry, lift));
    }

    [Fact]
    public void ATownsAethernetNeedsBothStopsAttunedButAGateIsJustArrivedAt()
    {
        var attuned = new HashSet<uint> { 10, 11 };
        var facts = new LinkFacts { Attuned = attuned.Contains };
        var both = Link(1, LinkTableKind.Shard, from: 10, stop: 11);
        var toLocked = Link(2, LinkTableKind.Shard, from: 10, stop: 12);
        var fromLocked = Link(3, LinkTableKind.Shard, from: 12, stop: 11);
        var toGate = Link(4, LinkTableKind.Shard, from: 10, stop: 13) with { ToGate = true };

        Assert.Equal(new[] { 1u, 4u }, Offered(facts, both, toLocked, fromLocked, toGate));
    }

    [Fact]
    public void ADistrictsStopSeenLockedInItsListIsNotOffered()
    {
        var facts = new LinkFacts { HousingAttuned = place => place switch { 201 => true, 202 => false, _ => null } };
        var open = Link(1, LinkTableKind.HousingShard, place: 201);
        var locked = Link(2, LinkTableKind.HousingShard, place: 202);
        var unknown = Link(3, LinkTableKind.HousingShard, place: 203);

        Assert.Equal(new[] { 1u, 3u }, Offered(facts, open, locked, unknown));
    }

    [Fact]
    public void FailedLinksUnfinishedQuestsAndMissingHoldersAreLeftOut()
    {
        var facts = new LinkFacts
        {
            Bad = new HashSet<uint> { 1 },
            QuestDone = q => q != 65638,
            HolderMissing = l => l.Id == 3,
        };
        Assert.Equal(new[] { 4u }, Offered(facts, Link(1), Link(2, quests: new uint[] { 65638 }), Link(3), Link(4)));
    }

    [Fact]
    public void NoLinkIsOfferedInAFightOrADuty()
    {
        Assert.Empty(Offered(new LinkFacts { Fighting = true }, Link(1)));
        Assert.Empty(Offered(new LinkFacts { InDuty = true }, Link(1)));
    }

    [Fact]
    public void InACosmicExplorationZoneADutyFlagDoesntTakeItsCosmolinersAndElevatorsAway()
    {
        // Whatever duty flag the zone sets (it is one by its own kind), its own links stay offered; a fight still stops them.
        var cosmic = new LinkFacts { InDuty = true, CosmicZone = true };
        Assert.Equal(new[] { 1u, 2u }, Offered(cosmic, Link(1, LinkTableKind.Cosmoliner), Link(2, LinkTableKind.Elevator)));
        Assert.Empty(Offered(cosmic with { Fighting = true }, Link(1, LinkTableKind.Cosmoliner)));
    }

    // Rows read from the game (Warp 131093, PlaceName 5459) in each client language.
    [Theory]
    [InlineData("Zur Aben­teurer­gilde in der Ertränkten Sorge (1. OG)", "Zur Abenteurergilde in der Ertränkten Sorge (1. OG)")]
    [InlineData("Zur Abenteurergilde in der\nErtränkten Sorge (1. OG)", "Zur Aben­teurer­gilde in der Ertränkten Sorge (1. OG)")]
    [InlineData("zur abenteurergilde in der ertränkten sorge (1. og) ", "Zur Abenteurergilde in der Ertränkten Sorge (1. OG)")]
    [InlineData("Bâtiment ombré", "Bâtiment ombré")]
    [InlineData("Guilde des aventuriers (1er étage)", "Guilde des aventuriers (1er étage)")]
    [InlineData("「2F：冒険者ギルド「溺れた海豚亭」」へ行く", "「2F：冒険者ギルド「溺れた海豚亭」」へ行く")]
    [InlineData("Ride Lift to the  Drowning Wench", "Ride Lift to the Drowning Wench")]
    public void AMenuEntryReadsAsItsGameTextInEveryLanguage(string entry, string text) => Assert.True(MenuText.Same(entry, text));

    [Theory]
    [InlineData("Batiment ombre", "Bâtiment ombré")]
    [InlineData("Zum Luftschiff-Landeplatz (3. OG)", "Zur Abenteurergilde in der Ertränkten Sorge (1. OG)")]
    [InlineData("Zum LuftschiffLandeplatz (3. OG)", "Zum Luftschiff-Landeplatz (3. OG)")]
    [InlineData("Anything", "")]
    public void AnotherEntryIsNotTaken(string entry, string text) => Assert.False(MenuText.Same(entry, text));

    [Fact]
    public void TheEntryIsFoundAmongTheOthers()
    {
        var menu = new[] { "Zum Luftschiff-Landeplatz (3. OG)", "Zur Abenteurergilde in der Ertränkten Sorge (1. OG)", "Abbrechen" };
        Assert.Equal(1, MenuText.Find(menu, new[] { "Zur Aben­teurer­gilde in der Ertränkten Sorge (1. OG)" }));
        Assert.Equal(-1, MenuText.Find(menu, new[] { "Schattenflotte" }));
    }
}
