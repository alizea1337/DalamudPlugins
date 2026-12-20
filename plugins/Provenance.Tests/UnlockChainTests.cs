using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Modules.Tribes.Logic;
using Xunit;

namespace Provenance.Tests;

public class UnlockChainTests
{
    private const uint Row = 0x10000;

    // The Amalj'aa chain (1217 then 1218) behind the ARR main scenario quest 952, as the game data has it.
    private static readonly UnlockPrerequisite Msq952 = new(Row + 952, "In Pursuit of the Past", "Alphinaud", "Coerthas Central Highlands",
        new Vector2(12.5f, 16.4f), "a combat class at level 41", MainScenario: true);
    private static readonly UnlockPrerequisite Gate1871 = new(Row + 1871, "Laying the First Brick", "Marielle", "The Churning Mists",
        new Vector2(17.1f, 26.2f), "", MainScenario: false);

    private static TribeUnlockStep Step(ushort number, string name, IReadOnlyList<UnlockPrerequisite> previous, bool anyOne = false)
        => new(Row + number, name, 1, "Giver", 146, "Southern Thanalan", new Vector2(20, 20), "a combat class at level 43", previous, anyOne);

    private static UnlockPrerequisite Inside(ushort number, string name) => new(Row + number, name, "Giver", "Southern Thanalan", Vector2.Zero, "", false);

    private static readonly TribeUnlockStep First = Step(1217, "Peace for Thanalan", new[] { Msq952 });
    private static readonly TribeUnlockStep Second = Step(1218, "Brotherhood of Ash", new[] { Inside(1217, "Peace for Thanalan") });
    private static readonly IReadOnlyList<TribeUnlockStep> Amaljaa = new[] { First, Second };

    private static TribeQuest Quest(uint row) => UnlockQuestPolicyTests.All.Single(q => q.RowId == row);

    /// <summary>A warrior at 90 with a gearset, Monster drops on it: any battle unlock quest's class.</summary>
    private static readonly PlayerClasses Warrior = new(new[] { new ClassInfo(21, 90, true, 600, Fights: true) }, 21, CombatJob: 21);

    private static UnlockStart Verdict(IReadOnlyList<TribeUnlockStep> steps, ISet<uint> done, PlayerClasses? who = null,
        ISet<uint>? accepted = null, Func<uint, TribeQuest?>? quest = null, bool leaveOutSay = false)
        => UnlockChain.Verdict(steps, quest ?? (r => Quest(r)), done.Contains, r => accepted?.Contains(r) == true, who ?? Warrior, leaveOutSay);

    private static UnlockStart? Later(IReadOnlyList<TribeUnlockStep> steps, ISet<uint> done, PlayerClasses? who = null,
        ISet<uint>? accepted = null, Func<uint, TribeQuest?>? quest = null)
        => UnlockChain.LaterRefusal(steps, quest ?? (r => Quest(r)), done.Contains, r => accepted?.Contains(r) == true, who ?? Warrior, false);

    [Fact]
    public void WithTheGateDoneTheFirstQuestStartsOnTheClassThatQualifies()
    {
        var v = Verdict(Amaljaa, new HashSet<uint> { Row + 952 });
        Assert.True(v.CanStart);
        Assert.Equal(0, v.Next);
        Assert.Equal(21u, v.ClassJob);
    }

    [Fact]
    public void AMissingMainScenarioQuestNamesItWhoGivesItWhereAndWhatItNeeds()
    {
        var v = Verdict(Amaljaa, new HashSet<uint>());
        Assert.Equal(UnlockBlock.Prerequisite, v.Block);
        Assert.Contains("main scenario quest", v.Reason);
        Assert.Contains("\"In Pursuit of the Past\"", v.Reason);
        Assert.Contains("Alphinaud", v.Reason);
        Assert.Matches(@"Coerthas Central Highlands \(12[.,]5, 16[.,]4\)", v.Reason);
        Assert.Contains("a combat class at level 41", v.Reason);
    }

    [Fact]
    public void AGateSideQuestIsNamedWithoutCallingItTheMainScenario()
    {
        var moogles = new[] { Step(2320, "Tricks and Stones", new[] { Gate1871 }) };
        var v = Verdict(moogles, new HashSet<uint>());
        Assert.Equal(UnlockBlock.Prerequisite, v.Block);
        Assert.Contains("\"Laying the First Brick\"", v.Reason);
        Assert.DoesNotContain("main scenario", v.Reason);
    }

    [Fact]
    public void EveryRequiredQuestMustBeDoneUnlessAnyOneIsEnough()
    {
        var both = new[] { Step(2320, "Tricks and Stones", new[] { Msq952, Gate1871 }) };
        Assert.Equal(UnlockBlock.Prerequisite, Verdict(both, new HashSet<uint> { Row + 952 }).Block);
        var either = new[] { Step(2320, "Tricks and Stones", new[] { Msq952, Gate1871 }, anyOne: true) };
        var crafter = new PlayerClasses(new[] { new ClassInfo(8, 90, true, 600) }, 8);
        Assert.True(Verdict(either, new HashSet<uint> { Row + 952 }, crafter, quest: _ => Quest(Row + 2320)).CanStart);
        Assert.Equal(UnlockBlock.Prerequisite, Verdict(either, new HashSet<uint>(), crafter, quest: _ => Quest(Row + 2320)).Block);
    }

    [Fact]
    public void TheChainsOwnEarlierQuestIsNoPrerequisite()
    {
        // After the first quest: the second is next, and its only prerequisite is the first.
        var v = Verdict(Amaljaa, new HashSet<uint> { Row + 952, Row + 1217 });
        Assert.True(v.CanStart);
        Assert.Equal(1, v.Next);
    }

    [Fact]
    public void AllDoneIsNotAStart()
    {
        Assert.Equal(UnlockBlock.AllDone, Verdict(Amaljaa, new HashSet<uint> { Row + 952, Row + 1217, Row + 1218 }).Block);
    }

    [Fact]
    public void AQuestAlreadyInTheJournalContinuesWhateverItsGateAndClass()
    {
        var nobody = new PlayerClasses(Array.Empty<ClassInfo>(), 0);
        var v = Verdict(new[] { First }, new HashSet<uint>(), nobody, accepted: new HashSet<uint> { Row + 1217 });
        Assert.True(v.CanStart);
        Assert.Equal(0, v.Next);
        // A quest after it that no class can take doesn't keep it from starting: it's said, and the run stops there.
        Assert.True(Verdict(Amaljaa, new HashSet<uint>(), nobody, accepted: new HashSet<uint> { Row + 1217 }).CanStart);
        Assert.Equal(UnlockBlock.Class, Later(Amaljaa, new HashSet<uint>(), nobody, accepted: new HashSet<uint> { Row + 1217 })?.Block);
    }

    [Fact]
    public void NoClassAtTheLevelSaysWhichClassAndLevel()
    {
        var low = new PlayerClasses(new[] { new ClassInfo(21, 30, true, 300, Fights: true) }, 21, CombatJob: 21);
        var v = Verdict(Amaljaa, new HashSet<uint> { Row + 952 }, low);
        Assert.Equal(UnlockBlock.Class, v.Block);
        Assert.Contains("43", v.Reason);

        var crafterOnly = new PlayerClasses(new[] { new ClassInfo(8, 30, true, 300) }, 8);
        var dwarves = new[] { Step(3896, "It's Dwarfin' Time", Array.Empty<UnlockPrerequisite>()) };
        var c = Verdict(dwarves, new HashSet<uint>(), crafterOnly);
        Assert.Equal(UnlockBlock.Class, c.Block);
        Assert.Contains("a crafter", c.Reason);
        Assert.Contains("70", c.Reason);
    }

    [Fact]
    public void AFittingClassThatIsntOnIsNoReason()
    {
        var onWarrior = new PlayerClasses(new[] { new ClassInfo(21, 90, true, 600, Fights: true), new ClassInfo(8, 90, true, 600) }, 21, CombatJob: 21);
        var dwarves = new[] { Step(3896, "It's Dwarfin' Time", Array.Empty<UnlockPrerequisite>()) };
        var v = Verdict(dwarves, new HashSet<uint>(), onWarrior);
        Assert.True(v.CanStart);
        Assert.Equal(8u, v.ClassJob);
    }

    [Fact]
    public void AnAllClassesQuestTakesTheClassThatIsOnEvenACombatJob()
    {
        var ixal = new[] { Step(1486, "A Bad Bladder", Array.Empty<UnlockPrerequisite>()) };
        var v = Verdict(ixal, new HashSet<uint>(), Warrior);
        Assert.True(v.CanStart);
        Assert.Equal(21u, v.ClassJob);
    }

    [Fact]
    public void AnAllClassesQuestBelowItsLevelOnTheClassThatIsOnTakesAnotherThatQualifies()
    {
        var high = Quest(Row + 1486) with { Level = 50 };
        var ixal = new[] { Step(1486, "A Bad Bladder", Array.Empty<UnlockPrerequisite>()) };
        var lowOn = new PlayerClasses(new[] { new ClassInfo(8, 20, true, 100), new ClassInfo(21, 90, true, 600, Fights: true) }, 8, CombatJob: 21);
        var v = Verdict(ixal, new HashSet<uint>(), lowOn, quest: _ => high);
        Assert.True(v.CanStart);
        Assert.Equal(21u, v.ClassJob);
    }

    [Fact]
    public void AnAllClassesQuestNoClassReachesSaysTheLevel()
    {
        var high = Quest(Row + 1486) with { Level = 50 };
        var ixal = new[] { Step(1486, "A Bad Bladder", Array.Empty<UnlockPrerequisite>()) };
        var low = new PlayerClasses(new[] { new ClassInfo(8, 20, true, 100), new ClassInfo(21, 30, true, 300, Fights: true) }, 8, CombatJob: 21);
        var v = Verdict(ixal, new HashSet<uint>(), low, quest: _ => high);
        Assert.Equal(UnlockBlock.Class, v.Block);
        Assert.Contains("a class at level 50 with a saved gearset", v.Reason);
    }

    [Fact]
    public void AnAllClassesQuestWithAFightNeedsNoMonsterDropsJobOnACombatJob()
    {
        var fights = Quest(Row + 1486) with { Steps = StepKinds.Combat };
        var ixal = new[] { Step(1486, "A Bad Bladder", Array.Empty<UnlockPrerequisite>()) };
        var noDropsJob = new PlayerClasses(new[] { new ClassInfo(21, 90, true, 600, Fights: true) }, 21);
        Assert.True(Verdict(ixal, new HashSet<uint>(), noDropsJob, quest: _ => fights).CanStart);

        // On a crafter the fight is on the Monster drops job, as for the Ixal's dailies: it has to be picked.
        var onCrafter = new PlayerClasses(new[] { new ClassInfo(8, 90, true, 600), new ClassInfo(21, 90, true, 600, Fights: true) }, 8);
        var v = Verdict(ixal, new HashSet<uint>(), onCrafter, quest: _ => fights);
        Assert.Equal(UnlockBlock.Class, v.Block);
        Assert.Contains("Monster drops", v.Reason);
    }

    [Fact]
    public void AQuestThePolicyKeepsWithThePlayerIsNamedWithWhy()
    {
        var stealthy = Quest(Row + 1217) with { Steps = StepKinds.Stealth };
        var v = Verdict(Amaljaa, new HashSet<uint> { Row + 952 }, quest: r => r == Row + 1217 ? stealthy : Quest(r));
        Assert.Equal(UnlockBlock.Policy, v.Block);
        Assert.Contains("\"Peace for Thanalan\"", v.Reason);
        Assert.Contains("unseen under a spell", v.Reason);
    }

    [Fact]
    public void ALaterQuestThePolicyKeepsWithThePlayerIsSaidButTheChainStarts()
    {
        var stealthy = Quest(Row + 1218) with { Steps = StepKinds.Stealth };
        Assert.True(Verdict(Amaljaa, new HashSet<uint> { Row + 952 }, quest: r => r == Row + 1218 ? stealthy : Quest(r)).CanStart);
        var v = Later(Amaljaa, new HashSet<uint> { Row + 952 }, quest: r => r == Row + 1218 ? stealthy : Quest(r))!;
        Assert.Equal(UnlockBlock.Policy, v.Block);
        Assert.Equal(1, v.Next);
        Assert.Contains("\"Brotherhood of Ash\"", v.Reason);
        Assert.Contains("unseen under a spell", v.Reason);
    }

    [Fact]
    public void ALaterQuestsMissingPrerequisiteOutsideTheChainIsSaidButTheChainStarts()
    {
        var gated = Step(1218, "Brotherhood of Ash", new[] { Inside(1217, "Peace for Thanalan"), Gate1871 });
        Assert.True(Verdict(new[] { First, gated }, new HashSet<uint> { Row + 952 }).CanStart);
        var v = Later(new[] { First, gated }, new HashSet<uint> { Row + 952 })!;
        Assert.Equal(UnlockBlock.Prerequisite, v.Block);
        Assert.Contains("\"Laying the First Brick\"", v.Reason);
    }

    [Fact]
    public void ALaterQuestNoClassCanTakeIsSaidButTheChainStarts()
    {
        var crafterQuest = Quest(Row + 3896);
        TribeQuest? Q(uint r) => r == Row + 1218 ? crafterQuest with { RowId = Row + 1218 } : Quest(r);
        Assert.True(Verdict(Amaljaa, new HashSet<uint> { Row + 952 }, quest: Q).CanStart);
        var v = Later(Amaljaa, new HashSet<uint> { Row + 952 }, quest: Q)!;
        Assert.Equal(UnlockBlock.Class, v.Block);
        Assert.Contains("\"Brotherhood of Ash\"", v.Reason);
    }

    [Fact]
    public void AnyOneOfItsPrerequisitesIsMetByAnEarlierQuestOfTheChain()
    {
        var either = Step(1218, "Brotherhood of Ash", new[] { Inside(1217, "Peace for Thanalan"), Gate1871 }, anyOne: true);
        Assert.Null(Later(new[] { First, either }, new HashSet<uint> { Row + 952 }));
    }

    [Fact]
    public void AQuestWithNoKnownStartIsNoStart()
    {
        var nowhere = First with { Territory = 0 };
        var v = Verdict(new[] { nowhere }, new HashSet<uint> { Row + 952 });
        Assert.Equal(UnlockBlock.Missing, v.Block);
        Assert.Contains("\"Peace for Thanalan\"", v.Reason);
        // In the journal it goes on where it is: where it started doesn't matter.
        Assert.True(Verdict(new[] { nowhere }, new HashSet<uint> { Row + 952 }, accepted: new HashSet<uint> { Row + 1217 }).CanStart);
    }

    [Fact]
    public void NothingLaterToSayWhenTheRestOfTheChainCanBePlayed()
    {
        Assert.Null(Later(Amaljaa, new HashSet<uint> { Row + 952 }));
        Assert.Null(Later(Amaljaa, new HashSet<uint> { Row + 952, Row + 1217 }));
    }

    [Fact]
    public void AQuestWhoseDataIsntReadIsNoStart()
    {
        Assert.Equal(UnlockBlock.Missing, Verdict(Amaljaa, new HashSet<uint> { Row + 952 }, quest: _ => null).Block);
    }

    [Fact]
    public void TheChainListSaysDoneUnderWayPlannedAndYours()
    {
        var stealthy = Quest(Row + 1218) with { Steps = StepKinds.Stealth };
        var lines = UnlockChain.Lines(Amaljaa, r => r == Row + 1218 ? stealthy : Quest(r), r => false, r => r == Row + 1217, false);
        Assert.Equal(new[] { UnlockQuestState.UnderWay, UnlockQuestState.Yours }, lines.Select(l => l.State));
        Assert.Contains("unseen", lines[1].Reason);

        var later = UnlockChain.Lines(Amaljaa, Quest, r => r == Row + 1217, _ => false, false);
        Assert.Equal(new[] { UnlockQuestState.Done, UnlockQuestState.Planned }, later.Select(l => l.State));
    }

    [Fact]
    public void TheChainListKeepsAQuestWhoseScriptSaysWithThePlayerWhenSayIsLeftOut()
    {
        bool Says(uint r) => r == Row + 1218;
        var lines = UnlockChain.Lines(Amaljaa, Quest, _ => false, _ => false, leaveOutSay: true, says: Says);
        Assert.Equal(new[] { UnlockQuestState.Planned, UnlockQuestState.Yours }, lines.Select(l => l.State));
        Assert.Contains("/say", lines[1].Reason);
        var kept = UnlockChain.Lines(Amaljaa, Quest, _ => false, _ => false, leaveOutSay: false, says: Says);
        Assert.All(kept, l => Assert.Equal(UnlockQuestState.Planned, l.State));
    }

    [Theory]
    [InlineData(0u, true)]
    [InlineData(1u, true)]
    [InlineData(2u, false)]
    [InlineData(3u, false)]
    public void TheMainScenarioIsJournalSectionsZeroAndOne(uint section, bool main)
    {
        // JournalCategory.csv (2026-12-20): sections 0 (A Realm Reborn to Endwalker) and 1 (Dawntrail) hold the main scenario.
        Assert.Equal(main, UnlockChain.MainScenarioSection(section));
    }
}
