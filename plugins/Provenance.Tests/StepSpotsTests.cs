using System;
using System.Numerics;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// Where a step after the game refused an interaction goes: the nearest ground to the target first, then ground on another side
/// of it, walked to exactly.
/// </summary>
public class StepSpotsTests
{
    // The 0.35.3 report: Darksteel Ore in Coerthas Central Highlands, set in a cliff face; the click from the varied end spot was
    // refused, and the map's nearest ground to the node lies 0.8 yalms from there (the first step stopped short of it and got nowhere).
    private static readonly Vector3 Node = new(297.18f, 308.52f, -95.93f);
    private static readonly Vector3 RefusedAt = new(296.19f, 306.94f, -94.74f);
    private static readonly Vector3 NearestGround = new(296.6f, 307.4f, -95.2f);
    // Ground along the foot of the cliff to the south-east (on the map: walkable from x 298.5 on), and further off to the west.
    private static readonly Vector3 SouthEast = new(298.6f, 307.8f, -94.0f);
    private static readonly Vector3 West = new(294.9f, 306.6f, -95.6f);

    [Fact]
    public void TheNearerStepGoesToTheNearestGroundToTheTarget()
    {
        var spot = StepSpots.Pick(Node, new[] { West, SouthEast, NearestGround, RefusedAt }, new[] { RefusedAt }, otherSide: false);
        Assert.Equal(NearestGround, spot);
    }

    [Fact]
    public void TheNearerStepNeedsGroundReallyNearerThanWhereItWasRefused()
    {
        // Only ground no nearer than the refused spot (or that spot itself): no step nearer.
        var level = RefusedAt + new Vector3(0.1f, 0, 0.1f);
        Assert.Null(StepSpots.Pick(Node, new[] { West, RefusedAt, level }, new[] { RefusedAt }, otherSide: false));
    }

    [Fact]
    public void NeverOntoTheTargetItself()
    {
        // The ground right under an NPC: the character stops in front of it, not inside it.
        var npc = new Vector3(10, 0, 10);
        var under = npc + new Vector3(0.1f, 0, 0);
        var front = npc + new Vector3(-1f, 0, 0);
        var refused = npc + new Vector3(-3f, 0, 0);
        Assert.Equal(front, StepSpots.Pick(npc, new[] { under, front }, new[] { refused }, otherSide: false));
    }

    [Fact]
    public void AnotherSideIsGroundAtAnotherBearingFromEverySpotRefused()
    {
        // The nearest ground lies on the side already tried (both refused spots): the step goes round to the south-east.
        var spot = StepSpots.Pick(Node, new[] { NearestGround, West, SouthEast }, new[] { RefusedAt, NearestGround }, otherSide: true);
        Assert.Equal(SouthEast, spot);
    }

    [Fact]
    public void AnotherSideTakesTheNearestOfTheOtherSides()
    {
        var east = Node + new Vector3(1.4f, -0.8f, 0.2f);
        var farEast = Node + new Vector3(2.6f, -0.8f, 0.2f);
        Assert.Equal(east, StepSpots.Pick(Node, new[] { farEast, east, NearestGround }, new[] { RefusedAt }, otherSide: true));
    }

    [Fact]
    public void NoGroundOnAnotherSideNoStep()
    {
        Assert.Null(StepSpots.Pick(Node, new[] { NearestGround, RefusedAt }, new[] { RefusedAt }, otherSide: true));
        Assert.Null(StepSpots.Pick(Node, Array.Empty<Vector3>(), new[] { RefusedAt }, otherSide: true));
    }

    [Fact]
    public void ANearerStepIsAtLeastASameSpotAndMoreNearer()
    {
        // A step shorter than the guard's "same spot" would count as getting nowhere.
        var refused = Node + new Vector3(-2f, 0, 0);
        var barely = Node + new Vector3(-1.65f, 0, 0);
        var clearly = Node + new Vector3(-1.55f, 0, 0);
        Assert.True(StepSpots.NearerBy > TalkTries.SameSpot);
        Assert.Null(StepSpots.Pick(Node, new[] { barely }, new[] { refused }, otherSide: false));
        Assert.Equal(clearly, StepSpots.Pick(Node, new[] { barely, clearly }, new[] { refused }, otherSide: false));
    }

    [Fact]
    public void GroundTooFarAboveOrBelowTheTargetIsNoSpot()
    {
        // The gatherer opens a node from under 2.7 yalms up or down: a step to ground further below would be walked back from.
        var below = Node + new Vector3(1.2f, -2.6f, 0);
        var level = Node + new Vector3(-1.2f, -2.4f, 0.5f);
        Assert.Null(StepSpots.Pick(Node, new[] { below }, new[] { RefusedAt }, otherSide: true));
        Assert.Equal(level, StepSpots.Pick(Node, new[] { below, level }, new[] { Node + new Vector3(2.5f, -1f, 0) }, otherSide: true));
    }

    [Fact]
    public void GroundTooFarFromTheTargetIsNoSpot()
    {
        var far = Node + new Vector3(StepSpots.MostFrom + 0.5f, -1f, 0);
        Assert.Null(StepSpots.Pick(Node, new[] { far }, new[] { RefusedAt }, otherSide: true));
    }

    [Fact]
    public void TheRingAroundTheTargetIsAskedNearestFirstAndOnEverySide()
    {
        var ring = StepSpots.Around(Node);
        Assert.Equal(Node, ring[0]);
        Assert.Contains(ring, p => p.X > Node.X + 0.5f);
        Assert.Contains(ring, p => p.X < Node.X - 0.5f);
        Assert.Contains(ring, p => p.Z > Node.Z + 0.5f);
        Assert.Contains(ring, p => p.Z < Node.Z - 0.5f);
        foreach (var p in ring)
            Assert.True(Vector2.Distance(new(p.X, p.Z), new(Node.X, Node.Z)) <= StepSpots.MostFrom, $"{p} is outside the reach");
    }

    // The 0.46.1 report: Gerulf in Limsa Lominsa Lower Decks stands in a stall whose front wall leaves the counter open only
    // at its corners (NavLab sight, zone 129). Both clicks from the walkway straight in front were refused "unable from this
    // location"; the map's ground at the stall's south-east corner sees him, though it is no nearer than the first refusal.
    private static readonly Vector3 Gerulf = new(-149.95f, 18.2f, 36.94f);
    private static readonly Vector3[] GerulfRefused = { new(-149.67f, 18.4f, 33.46f), new(-151.2f, 18.4f, 34.4f) };
    private static readonly Vector3 GerulfCorner = new(-148.8f, 18.4f, 34.17f);
    private static readonly Vector3 GerulfWalkway = new(-150.4f, 18.4f, 33.9f);

    [Fact]
    public void AfterTheGameSaysUnableFromHereTheStepGoesWhereTheTargetCanBeSeen()
    {
        bool Sees(Vector3 spot) => spot == GerulfCorner;
        Assert.Equal(GerulfCorner, StepSpots.Pick(Gerulf, new[] { GerulfWalkway, GerulfCorner }, GerulfRefused, otherSide: false, Sees));
        Assert.Equal(GerulfCorner, StepSpots.Pick(Gerulf, new[] { GerulfWalkway, GerulfCorner }, GerulfRefused, otherSide: true, Sees));
    }

    [Fact]
    public void WithoutASpotThatSeesTheTargetThereIsNoStep()
        => Assert.Null(StepSpots.Pick(Gerulf, new[] { GerulfWalkway, GerulfCorner }, GerulfRefused, otherSide: false, _ => false));

    [Fact]
    public void ASpotThatSeesTheTargetButWasAlreadyRefusedIsNotSteppedToAgain()
        => Assert.Null(StepSpots.Pick(Gerulf, new[] { GerulfRefused[0] }, GerulfRefused, otherSide: false, _ => true));

    [Fact]
    public void ASpotThatSeesTheTargetOnTheFloorRefusedFromIsTakenBeforeOneOnTheCounter()
    {
        // The counter's top (0.9 up) sees him from nearer, but it isn't where the character can walk.
        var counterTop = new Vector3(-149.8f, 19.1f, 35.0f);
        Assert.Equal(GerulfCorner, StepSpots.Pick(Gerulf, new[] { counterTop, GerulfCorner }, GerulfRefused, otherSide: false, _ => true));
        Assert.Equal(counterTop, StepSpots.Pick(Gerulf, new[] { counterTop }, GerulfRefused, otherSide: false, _ => true));
    }
}
