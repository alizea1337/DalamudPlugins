using System;
using Provenance.Core.Logic.Quests;
using Provenance.Modules.Tribes.Logic;
using Xunit;

namespace Provenance.Tests;

public class QuestAcceptTests
{
    private static readonly DateTime T0 = new(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc);
    private const string Name = "The Nest of Honor";

    private static AcceptView Nothing => new(false, false, false, null, false, null, false);

    private static AcceptDecision Next(AcceptView v, double seconds = 1, QuestAccept? a = null)
        => (a ?? new QuestAccept(Name, T0)).Next(v, T0.AddSeconds(seconds));

    [Fact]
    public void NothingOpenTalksToTheGiver() => Assert.Equal(AcceptStep.Talk, Next(Nothing).Step);

    [Fact]
    public void TheQuestInTheJournalIsDone() => Assert.Equal(AcceptStep.Done, Next(Nothing with { Accepted = true, QuestionOpen = true }).Step);

    [Fact]
    public void AQuestFinishedInTheSameTalkIsDone() => Assert.Equal(AcceptStep.Done, Next(Nothing with { Completed = true, TalkOpen = true }).Step);

    [Fact]
    public void TheQuestsOwnResultWindowIsCompletedAThirdTimeAtMost()
    {
        // A quest with nothing to do between accept and report can show its result straight after the accept, before
        // (or instead of) the journal having it: Complete is pressed, then waited on, three times at most.
        var a = new QuestAccept(Name, T0);
        var result = Nothing with { OwnResult = true, CanComplete = true };
        Assert.Equal(AcceptStep.Complete, a.Next(result, T0.AddSeconds(1)).Step);
        a.Completing(T0.AddSeconds(1));
        Assert.Equal(AcceptStep.Wait, a.Next(result, T0.AddSeconds(2)).Step);
        Assert.Equal(AcceptStep.Complete, a.Next(result, T0.AddSeconds(5)).Step);
        a.Completing(T0.AddSeconds(5));
        a.Completing(T0.AddSeconds(9));
        Assert.Equal(AcceptStep.Ask, a.Next(result, T0.AddSeconds(13)).Step);
        Assert.Equal(AcceptStep.Done, a.Next(result with { Completed = true }, T0.AddSeconds(13)).Step);
    }

    private static readonly RewardOption Gil = new(0, RewardChoice.GilItem, false, RewardChoice.GilIcon, 500, "Gil", 0);
    private static readonly RewardOption Shard = new(1, 2, false, 20002, 3, "Fire Shard", 1);

    [Fact]
    public void ARewardToChooseIsPickedByTheEngineRuleBeforeComplete()
    {
        var a = new QuestAccept(Name, T0);
        var result = Nothing with { OwnResult = true, CanComplete = true, Rewards = new[] { Shard, Gil }, ExpectsChoice = true };
        var d = a.Next(result, T0.AddSeconds(1));
        Assert.Equal(AcceptStep.PickReward, d.Step);
        Assert.Equal(RewardChoice.Pick(new[] { Shard, Gil }), d.Reward);
        a.Picked(d.Reward!, T0.AddSeconds(1));
        Assert.Equal(AcceptStep.Complete, a.Next(result, T0.AddSeconds(3)).Step);
    }

    [Fact]
    public void AChoiceExpectedButUnreadIsNeverCompletedBlind()
    {
        var a = new QuestAccept(Name, T0);
        var result = Nothing with { OwnResult = true, CanComplete = true, ExpectsChoice = true };
        Assert.Equal(AcceptStep.Wait, a.Next(result, T0.AddSeconds(1)).Step);
        Assert.Equal(AcceptStep.Ask, a.Next(result, T0.AddSeconds(91)).Step);
    }

    [Fact]
    public void ARewardPickThatDoesntHoldIsThePlayersAfterThreeTries()
    {
        var a = new QuestAccept(Name, T0);
        var result = Nothing with { OwnResult = true, CanComplete = false, Rewards = new[] { Shard, Gil }, ExpectsChoice = true };
        for (var i = 0; i < QuestAccept.MaxRewardPicks; i++)
        {
            var at = T0.AddSeconds(1 + i * 2);
            var d = a.Next(result, at);
            Assert.Equal(AcceptStep.PickReward, d.Step);
            a.Picked(d.Reward!, at);
        }
        Assert.Equal(AcceptStep.Ask, a.Next(result, T0.AddSeconds(20)).Step);
    }

    [Fact]
    public void ArrivingAfterAnotherTripStartsTheClockAgainButKeepsTheTalks()
    {
        var a = new QuestAccept(Name, T0);
        a.Talked();
        a.Arrived(T0.AddSeconds(80));
        Assert.Equal(AcceptStep.Talk, a.Next(Nothing, T0.AddSeconds(150)).Step);
        Assert.Equal(1, a.Talks);
        Assert.Equal(AcceptStep.Ask, a.Next(Nothing, T0.AddSeconds(171)).Step);
    }

    [Fact]
    public void AResultWindowWaitingForAChoiceIsWaitedOnThenThePlayers()
    {
        Assert.Equal(AcceptStep.Wait, Next(Nothing with { OwnResult = true }).Step);
        Assert.Equal(AcceptStep.Done, Next(Nothing with { OwnResult = true, Accepted = true }).Step);
        Assert.Equal(AcceptStep.Ask, Next(Nothing with { OwnResult = true }, seconds: 91).Step);
    }

    [Fact]
    public void NothingIsCompletedWhileTheGameHasSceneTasks()
        => Assert.Equal(AcceptStep.Wait, Next(Nothing with { OwnResult = true, CanComplete = true, SceneBusy = true }).Step);

    [Fact]
    public void TalkIsClickedThrough() => Assert.Equal(AcceptStep.SkipTalk, Next(Nothing with { TalkOpen = true }).Step);

    [Fact]
    public void AMenuWithTheQuestPicksItsEntry()
    {
        var d = Next(Nothing with { Menu = new[] { "Daily quests", " the nest of honor ", "Nothing" } });
        Assert.Equal(AcceptStep.Pick, d.Step);
        Assert.Equal(1, d.Entry);
    }

    [Fact]
    public void AMenuWithoutTheQuestAsksThePlayer()
    {
        var d = Next(Nothing with { Menu = new[] { "Purchase items", "Nothing" } });
        Assert.Equal(AcceptStep.Ask, d.Step);
        Assert.Contains(Name, d.Reason);
    }

    [Fact]
    public void TheQuestsOwnTalkMenuIsAnsweredWithTheEngineChoice()
    {
        // A role-play question in the quest's own text (the Ixal's "Burning with questions?"): any answer goes on.
        var a = new QuestAccept(Name, T0);
        var rp = Nothing with { Menu = new[] { "What is the \"Ehcatl Nine\" exactly?", "...What are you trying to do here?" }, OwnPick = 1 };
        var d = a.Next(rp, T0.AddSeconds(1));
        Assert.Equal(AcceptStep.Pick, d.Step);
        Assert.Equal(1, d.Entry);
        // Bounded: the same kind of menu again and again goes to the player.
        for (var i = 0; i < QuestAccept.MaxOwnPicks; i++) a.MenuPicked(rp.Menu![1]);
        Assert.Equal(AcceptStep.Ask, a.Next(rp, T0.AddSeconds(2)).Step);
    }

    [Fact]
    public void PicksOfTheQuestsTitleDontUseUpTheOwnQuestionPicks()
    {
        var a = new QuestAccept(Name, T0);
        for (var i = 0; i < QuestAccept.MaxOwnPicks; i++) a.MenuPicked("The Nest of Honor");
        var rp = Nothing with { Menu = new[] { "Tell me more.", "Never mind." }, OwnPick = 0 };
        Assert.Equal(AcceptStep.Pick, a.Next(rp, T0.AddSeconds(1)).Step);
    }

    [Fact]
    public void AMenuThatIsntTheQuestsOwnStillAsks()
        => Assert.Equal(AcceptStep.Ask, Next(Nothing with { Menu = new[] { "Purchase items", "Nothing" }, OwnPick = -1 }).Step);

    [Fact]
    public void TheOfferWithTheQuestsTitleIsAcceptedAndAnyOtherDeclined()
    {
        Assert.Equal(AcceptStep.Accept, Next(Nothing with { Offer = "The Nest of Honor" }).Step);
        Assert.Equal(AcceptStep.Decline, Next(Nothing with { Offer = "Sundrop the Beat" }).Step);
    }

    [Fact]
    public void AfterAcceptIsPressedItWaitsForTheJournalBeforePressingAgain()
    {
        var a = new QuestAccept(Name, T0);
        a.Pressed(T0.AddSeconds(1));
        Assert.Equal(AcceptStep.Wait, a.Next(Nothing with { Offer = Name }, T0.AddSeconds(2)).Step);
        Assert.Equal(AcceptStep.Wait, a.Next(Nothing, T0.AddSeconds(2)).Step);
        Assert.Equal(AcceptStep.Accept, a.Next(Nothing with { Offer = Name }, T0.AddSeconds(5)).Step);
    }

    [Fact]
    public void AYesNoQuestionIsThePlayersAtOnceAndItsTextIsntRepeated()
    {
        var d = Next(Nothing with { QuestionOpen = true });
        Assert.Equal(AcceptStep.Ask, d.Step);
        Assert.Contains("question", d.Reason);
    }

    [Fact]
    public void AQuestionInFrontOfTheOfferStopsBeforeAcceptIsPressedAgain()
    {
        var a = new QuestAccept(Name, T0);
        a.Pressed(T0);
        Assert.Equal(AcceptStep.Ask, a.Next(Nothing with { Offer = Name, QuestionOpen = true }, T0.AddSeconds(5)).Step);
    }

    [Fact]
    public void AnyOtherWindowIsThePlayersAtOnceByName()
    {
        var d = Next(Nothing with { OtherWindow = "Request" });
        Assert.Equal(AcceptStep.Ask, d.Step);
        Assert.Contains("Request", d.Reason);
    }

    [Fact]
    public void AnOfferWhoseTitleCantBeReadIsntDeclined()
        => Assert.Equal(AcceptStep.Ask, Next(Nothing with { Offer = "" }).Step);

    [Fact]
    public void AGreyedAcceptButtonAsksAtOnce()
    {
        var d = Next(Nothing with { Offer = Name, AcceptEnabled = false });
        Assert.Equal(AcceptStep.Ask, d.Step);
        Assert.Contains("greyed", d.Reason);
    }

    [Fact]
    public void NothingIsClickedWhileTheSceneIsBusy()
    {
        Assert.Equal(AcceptStep.Wait, Next(Nothing with { SceneBusy = true, Offer = Name }).Step);
        Assert.Equal(AcceptStep.Wait, Next(Nothing with { SceneBusy = true, TalkOpen = true }).Step);
    }

    [Fact]
    public void ABusyGameIsntTalkedTo() => Assert.Equal(AcceptStep.Wait, Next(Nothing with { GameBusy = true }).Step);

    [Fact]
    public void PastNinetySecondsThePlayerIsAskedWhateverIsOpen()
    {
        var d = Next(Nothing with { Offer = Name }, 90);
        Assert.Equal(AcceptStep.Ask, d.Step);
        Assert.Contains("90 seconds", d.Reason);
        Assert.Equal(AcceptStep.Accept, Next(Nothing with { Offer = Name }, 89).Step);
    }

    [Fact]
    public void ThreeTalksWithoutAnOfferAskThePlayer()
    {
        var a = new QuestAccept(Name, T0);
        for (var i = 0; i < QuestAccept.MaxTalks; i++)
        {
            Assert.Equal(AcceptStep.Talk, a.Next(Nothing, T0.AddSeconds(i)).Step);
            a.Talked();
        }
        var d = a.Next(Nothing, T0.AddSeconds(10));
        Assert.Equal(AcceptStep.Ask, d.Step);
        Assert.Contains("3 times", d.Reason);
    }

    [Fact]
    public void ThePlayClockCountsOnlyWorkingTime()
    {
        var clock = new RankPlayClock(T0);
        Assert.False(clock.Expired(T0.AddMinutes(44)));
        clock.Pause(T0.AddMinutes(30));
        // A long pause (a cutscene watched, a step the player did) doesn't count.
        Assert.False(clock.Expired(T0.AddMinutes(120)));
        clock.Resume(T0.AddMinutes(120));
        Assert.False(clock.Expired(T0.AddMinutes(134)));
        Assert.True(clock.Expired(T0.AddMinutes(135)));
    }

    [Fact]
    public void AQuestIsStartedThreeTimesAtMost()
    {
        Assert.True(RankPlayClock.MayStart(0));
        Assert.True(RankPlayClock.MayStart(2));
        Assert.False(RankPlayClock.MayStart(3));
    }

    [Fact]
    public void ARankCheckpointAfterAPlayedQuestGoesOnOnceTheRankRises()
    {
        var before = new RankReading(1, 10, 5, 10000, 10000, 8);
        var check = new RankCheckpoint(before, T0);
        Assert.Equal(RankAction.Continue, check.Read(before with { Rank = 6, Value = 0, Needed = 12000 }, false, T0.AddSeconds(1)));
        Assert.Equal(RankAction.Wait, check.Read(before, false, T0.AddSeconds(3)));
        Assert.Equal(RankAction.Review, check.Read(before, false, T0.AddSeconds(8)));
    }
}
