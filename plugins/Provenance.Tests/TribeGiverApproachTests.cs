using System.Numerics;
using Provenance.Core.Logic.Quests;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Tribes.Logic;
using Xunit;

namespace Provenance.Tests;

public class TribeGiverApproachTests
{
    private static readonly Vector3 Qhoterl = new(787f, -45.9f, -218.6f);

    [Fact]
    public void NoRootForYouAcceptsTheTravelWorkersArrivalAtTheProjectedMarker()
    {
        // The worker arrived within 25 yalms of the walkable point, 28 from the raw marker.
        Assert.True(GiverApproach.Reached(false, false, null, arrivedFor: StepKind.Go));
        Assert.False(GiverApproach.Reached(false, false, null));
        Assert.False(GiverApproach.Reached(false, false, GiverAction.Approach, arrivedFor: StepKind.Go));
        Assert.False(GiverApproach.Reached(false, true, GiverAction.WalkToGiver, arrivedFor: StepKind.Go));
    }

    [Fact]
    public void ATalkIsThereWhenTheGameAllowsItFromWhereTheTripEnded()
    {
        // Behind a deep counter or below a dais: further than a talk's own distance, and no trip gets nearer.
        Assert.True(GiverApproach.Reached(false, false, null, arrivedFor: StepKind.Talk, gameReach: true));
        Assert.False(GiverApproach.Reached(false, false, null, arrivedFor: StepKind.Talk, gameReach: false));
        // The check isn't there (a patch moved it): the distance decides, as before.
        Assert.False(GiverApproach.Reached(false, false, null, arrivedFor: StepKind.Talk, gameReach: null));
        // Only for a talk whose trip is over, and never in place of a giver's own approach.
        Assert.False(GiverApproach.Reached(false, false, null, gameReach: true));
        Assert.False(GiverApproach.Reached(false, false, null, arrivedFor: StepKind.Emote, gameReach: true));
        Assert.False(GiverApproach.Reached(false, false, GiverAction.Approach, arrivedFor: StepKind.Talk, gameReach: true));
        Assert.False(GiverApproach.Reached(false, true, GiverAction.WalkToGiver, arrivedFor: StepKind.Talk, gameReach: true));
    }

    [Theory]
    [InlineData(StepKind.Say)]
    [InlineData(StepKind.UseItem)]
    public void AnActionAtAnAreaMustBeWithinReachBeforeItCanBeAttempted(StepKind action)
    {
        Assert.False(GiverApproach.Reached(false, false, null, arrivedFor: action));
        Assert.True(GiverApproach.Reached(true, false, null, arrivedFor: action));
        Assert.False(StepPlan.WithinTravelRange(Vector3.Zero, new(4.2f, 0, 0), 4, action, exactTarget: false));
        Assert.True(StepPlan.WithinTravelRange(Vector3.Zero, new(4, 0, 0), 4, action, exactTarget: false));
    }

    [Fact]
    public void TheFlightEndsOnTheOpenPatchWithAFiveYalmWalkToQhoterl()
    {
        var spot = Assert.IsType<Vector3>(GiverApproach.Landing(817, 1032643, Qhoterl));
        Assert.Equal(new Vector3(788f, -45.8f, -214f), spot);
        Assert.InRange(Vector3.Distance(spot, Qhoterl), 4f, 5f);
    }

    [Fact]
    public void TheTableApproachBelongsOnlyToQhoterlAtThisCamp()
    {
        Assert.Null(GiverApproach.Landing(816, 1032643, Qhoterl));
        Assert.Null(GiverApproach.Landing(817, 1032644, Qhoterl));
        Assert.Null(GiverApproach.Landing(817, 1032643, Qhoterl + Vector3.UnitY * 4f));
    }

    [Fact]
    public void ThePlayersSavedSpotForThisGiverTakesPriorityWithoutFollowingThemOntoAnotherFloor()
    {
        var saved = new SavedLanding { Territory = 817, Npc = 1032643, NpcX = Qhoterl.X, NpcY = Qhoterl.Y, NpcZ = Qhoterl.Z, X = 789f, Y = -45.8f, Z = -218f };
        Assert.Equal(saved.Spot, GiverApproach.Landing(817, saved.Npc, Qhoterl, [saved]));
        Assert.Null(GiverApproach.Landing(817, saved.Npc, Qhoterl + Vector3.UnitY * 4f, [saved]));
        Assert.Null(GiverApproach.Landing(817, 1032644, Qhoterl, [saved]));
    }

    [Fact]
    public void TheReturnUsesTheSameApproachFromBothTheReportMarkerAndTheLiveGiver()
    {
        var spot = new ScriptSpot(8261555, 817, Qhoterl, 1032643, false);
        var quest = new QuestScript { Giver = spot.Object, GiverSpot = spot };
        var marker = new StepPlan(StepKind.Go, "where the quest is reported") { Spot = Qhoterl, Level = spot.Level };
        var npc = new StepObject(1, spot.Object, StepObjectKind.Npc, "Qhoterl Pasol", Qhoterl, 0, true, true);
        var talk = new StepPlan(StepKind.Talk, "report the quest") { Target = npc };
        Assert.Equal(spot.Object, GiverApproach.ForStep(quest, marker, 817));
        Assert.Equal(spot.Object, GiverApproach.ForStep(quest, talk, 817));
        var relocated = npc with { Position = Qhoterl + Vector3.UnitY * 4f };
        Assert.Equal(spot.Object, GiverApproach.ForStep(quest, talk with { Target = relocated }, 817));
        Assert.Equal(0u, GiverApproach.ForStep(quest, marker with { Level = 42 }, 817));
        Assert.Equal(0u, GiverApproach.ForStep(quest, talk with { Kind = StepKind.Emote }, 817));
    }

    [Fact]
    public void TheLandingHandsOverOnlyAfterDismountingAndChecksTheGiverAgainOnFoot()
    {
        Assert.Equal(GiverAction.Approach, GiverApproach.Next(4.7f, flying: true, mounted: true, inReach: false, atLanding: true));
        Assert.Equal(GiverAction.Dismount, GiverApproach.Next(4.7f, flying: false, mounted: true, inReach: false, atLanding: true));
        Assert.Equal(GiverAction.WalkToGiver, GiverApproach.Next(4.7f, flying: false, mounted: false, inReach: false, atLanding: true));
        Assert.Equal(GiverAction.Approach, GiverApproach.Next(4.7f, flying: false, mounted: true, inReach: false));
        Assert.Equal(GiverAction.Approach, GiverApproach.Next(4.7f, flying: false, mounted: false, inReach: false));
        Assert.Equal(GiverAction.WalkToGiver, GiverApproach.Next(null, flying: false, mounted: false, inReach: null, atLanding: true));
        Assert.Equal(GiverAction.Talk, GiverApproach.Next(3.4f, flying: false, mounted: false, inReach: true, atLanding: true));
    }

    [Fact]
    public void TheGamesReachCanFinishAtASavedStanceBeyondTheUsualWalkingRange()
    {
        var talk = GiverApproach.Next(4.5f, flying: false, mounted: false, inReach: true);
        var dismount = GiverApproach.Next(4.5f, flying: false, mounted: true, inReach: true);
        Assert.True(GiverApproach.Reached(false, false, talk));
        Assert.True(GiverApproach.Reached(false, false, dismount));
        Assert.False(GiverApproach.Reached(false, false, GiverApproach.Next(4.5f, false, false, false)));
        Assert.False(GiverApproach.Reached(false, false, GiverApproach.Next(4.5f, true, true, true)));
        Assert.False(GiverApproach.Reached(false, true, dismount));
        Assert.False(GiverApproach.Reached(false, false, null));
    }

    [Fact]
    public void HoveringDirectlyOverTheGiverCannotStartADailyQuest()
    {
        var above = Qhoterl + Vector3.UnitY * 2f;
        Assert.Equal(GiverAction.Approach, GiverApproach.Next(Vector3.Distance(above, Qhoterl), flying: true, mounted: true, inReach: true));
    }

    [Fact]
    public void OnFootBesideTheTableAnExplicitRefusalRequiresAnotherApproach()
    {
        var besideTable = new Vector3(788f, -45.8f, -216f);
        Assert.Equal(GiverAction.Approach, GiverApproach.Next(Vector3.Distance(besideTable, Qhoterl), flying: false, mounted: false, inReach: false));
    }

    [Fact]
    public void APlayerWhoHasLandedGetsOffBeforeTalking()
        => Assert.Equal(GiverAction.Dismount, GiverApproach.Next(2f, flying: false, mounted: true, inReach: true));

    [Theory]
    [InlineData(2f, true, GiverAction.Talk)]
    [InlineData(5f, true, GiverAction.Talk)]
    [InlineData(7f, true, GiverAction.Approach)]
    [InlineData(3f, null, GiverAction.Talk)]
    [InlineData(3.1f, null, GiverAction.Approach)]
    [InlineData(null, null, GiverAction.Approach)]
    public void AVisitChecksTheLiveGiverAndFallsBackToTheNormalThreeYalmTrip(float? distance, bool? inReach, GiverAction expected)
        => Assert.Equal(expected, GiverApproach.Next(distance, flying: false, mounted: false, inReach));

    [Theory]
    // A marked spot or area (Rubbish for Refuse at Iron Lake: the marker's floor is a sheet under the ground, the way ends 3.8 yalms
    // over it): the walk may end as far up or down as the spot rule, which every arrival for it allows.
    [InlineData(StepKind.Go, false, true, TravelLeg.SpotRise)]
    // Someone or something live to reach (an NPC, an exact site, a giver's landing): the navigator's usual height.
    [InlineData(StepKind.Go, true, true, 0f)]
    // A guessed height (a point round a marked area): no allowance of its own.
    [InlineData(StepKind.Go, false, false, 0f)]
    // A /say, an emote or an item used at a spot, a talk: done where the trip ends, so only at the usual height.
    [InlineData(StepKind.Say, false, true, 0f)]
    [InlineData(StepKind.Emote, false, true, 0f)]
    [InlineData(StepKind.UseItem, false, true, 0f)]
    [InlineData(StepKind.Talk, false, true, 0f)]
    // A trip for no step (a giver's visit, a portal).
    [InlineData(null, false, true, 0f)]
    public void OnlyAGoToAMarkedSpotWalksToTheHeightItsArrivalAllows(StepKind? kind, bool liveTarget, bool heightKnown, float rise)
        => Assert.Equal(rise, StepPlan.WalkRise(kind, liveTarget, heightKnown));
}
