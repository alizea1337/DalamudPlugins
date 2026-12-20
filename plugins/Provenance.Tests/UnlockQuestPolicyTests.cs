using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Modules.Tribes.Logic;
using Xunit;

namespace Provenance.Tests;

public class UnlockQuestPolicyTests
{
    /// <summary>
    /// The 26 unlock quests of the 20 societies, from the Quest sheet (xivapi ffxiv-datamining csv/en/Quest.csv,
    /// 2026-12-20): number | society | classes (ClassJobCategory0) | level | ClassJobCategory1 | the script arguments that
    /// matter to the step kinds.
    /// </summary>
    internal static readonly string[] Sheet =
    {
        "1217|1|Battle|43|0|",
        "1218|1|Battle|43|0|ENEMY0=4507096 ENEMY1=4507097 ENEMY2=4507098",
        "1252|2|Battle|42|0|",
        "1253|2|Battle|42|0|",
        "1320|3|Battle|41|0|ITEM0=2001232 EVENTRANGE0=4680709",
        "1321|3|Battle|41|0|ITEM0=2001233",
        "1374|4|Battle|44|0|ITEM0=2001288 ITEM1=2001289",
        "1375|4|Battle|44|0|EVENTRANGE0=4635613 ENEMY0=4635610 ENEMY1=4635611 ENEMY2=4635612",
        "1486|5|Any|1|0|ITEM0=2001363",
        "1487|5|Crafter|1|0|RITEM0=8568 ITEM0=2001364 RITEM1=8085 STATUS0=549 RITEM2=8129",
        "2164|6|Battle|50|0|EVENTRANGE0=6085431 ENEMY0=6085434 ENEMY1=6085435 ENEMY2=6085437 MOUNT0=66 ACTION0=4931",
        "2255|7|Battle|50|0|ENEMY0=6215151 ITEM0=2001949 MOUNT0=79 ACTION0=5872",
        "2320|8|Crafter|50|0|RITEM0=15746 RITEM1=15720",
        "2973|9|Battle|60|0|EVENTRANGE0=7094311 ENEMY0=7094281 ENEMY1=7094309 ENEMY2=7094310",
        "3036|10|Battle|60|0|ITEM0=2002425",
        "3096|11|Either|60|0|ITEM0=2002471 TERRITORYTYPE0=622",
        "3097|11|Either|60|0|RITEM0=100 RITEM1=22694 QST_PRODUCT_ITEM=22720 QST_GATHERING_ITEM_MIN=22616 QST_GATHERING_ITEM_HRV=22642 QST_GATHERING_ITEM_FSH=22668",
        "3683|12|Battle|70|0|EVENTRANGE0=8141991 ENEMY0=8141882 TERRITORYTYPE0=889 TERRITORYTYPE1=890",
        "3794|13|Gatherer|70|0|RITEM0=100 QST_GATHERING_ITEM_MIN=29512 QST_GATHERING_ITEM_HRV=29538 QST_GATHERING_ITEM_FSH=29564",
        "3896|14|Crafter|70|0|RITEM0=31136 RITEM1=31137 QST_COMP_CHK_00=69191",
        "4545|15|Battle|80|0|MOUNT0=295 EVENTRANGE0=9169173",
        "4601|16|Gatherer|80|0|TERRITORYTYPE0=960 RITEM0=100 QST_GATHERING_ITEM_MIN=38276 QST_GATHERING_ITEM_HRV=38300 QST_GATHERING_ITEM_FSH=38324",
        "4681|17|Crafter|80|0|RITEM0=38842 RITEM1=38843 QST_AKTKBZ004=70118",
        "5193|18|Battle|90|0|",
        "5255|19|Gatherer|90|0|RITEM0=100",
        "5330|20|Crafter|90|0|RITEM0=46197 RITEM1=46198",
    };

    /// <summary>A sheet line as the data reader makes it (the step kinds from the arguments; "Any" is All Classes).</summary>
    internal static TribeQuest Parse(string line)
    {
        var p = line.Split('|');
        var steps = p[4] != "0" ? StepKinds.OtherClass : StepKinds.None;
        foreach (var arg in p[5].Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = arg.IndexOf('=');
            var name = arg[..eq];
            var value = uint.Parse(arg[(eq + 1)..]);
            if (name.StartsWith("RITEM", StringComparison.Ordinal) || name == "QST_PRODUCT_ITEM") { if (value > 100) steps |= StepKinds.Craft; }
            else if (name is "QST_GATHERING_ITEM_MIN" or "QST_GATHERING_ITEM_HRV") steps |= StepKinds.Gather;
            else if (name == "QST_GATHERING_ITEM_FSH") steps |= StepKinds.Fish;
            else if (QuestArgKinds.Numbered(name, "ITEM") && value >= 2_000_000) steps |= StepKinds.KeyItem;
            else steps |= QuestArgKinds.Of(name, value);
        }
        var any = p[2] == "Any";
        var classes = any ? TribeKind.Either : Enum.Parse<TribeKind>(p[2]);
        var number = ushort.Parse(p[0]);
        return new TribeQuest(0x10000u + number, uint.Parse(p[1]), $"Quest {number}", TribeQuestKind.Unlock, 0, 0, 1, 1, classes, int.Parse(p[3]), 0, steps,
            null, Array.Empty<QuestGather>(), 0, Array.Empty<uint>(), (0, 0), Array.Empty<uint>(), Array.Empty<uint>(), Array.Empty<uint>()) { AnyClass = any };
    }

    internal static IReadOnlyList<TribeQuest> All => Sheet.Select(Parse).ToList();

    private static TribeQuest Q(ushort number) => All.Single(q => q.Number == number);

    [Fact]
    public void EveryUnlockQuestOfTodayIsPlayed()
    {
        // The owner's ruling: every step kind but stealth; none of the 26 needs one the engine can't do.
        Assert.Equal(26, All.Count);
        Assert.All(All, q => Assert.True(UnlockQuestPolicy.Judge(q).CanPlay, $"{q.Number}: {UnlockQuestPolicy.Judge(q).Reason}"));
    }

    [Fact]
    public void FightsMountsPrivateZonesCraftsAndGatheringAreNoReason()
    {
        foreach (var kinds in new[] { StepKinds.Combat, StepKinds.Mount | StepKinds.MountAction, StepKinds.PrivateArea | StepKinds.SubZone,
                     StepKinds.Craft, StepKinds.Gather, StepKinds.ItemOnEnemy, StepKinds.Emote, StepKinds.Say })
            Assert.True(UnlockQuestPolicy.Judge(Q(1217) with { Steps = kinds }).CanPlay, kinds.ToString());
    }

    [Fact]
    public void StealthStaysWithThePlayer()
    {
        var v = UnlockQuestPolicy.Judge(Q(1253) with { Steps = StepKinds.Stealth | StepKinds.Combat });
        Assert.Equal(UnlockRule.Stealth, v.Rule);
        Assert.Contains("unseen under a spell", v.Reason);
    }

    [Theory]
    [InlineData(StepKinds.QuestBattle, "solo duties")]
    [InlineData(StepKinds.Escort, "escorts")]
    [InlineData(StepKinds.Snipe, "minigames")]
    [InlineData(StepKinds.Carry, "carrying")]
    [InlineData(StepKinds.OtherClass, "another class")]
    [InlineData(StepKinds.EmoteUnnamed, "emote")]
    public void AStepTheEngineCantDoYetSaysWhichWithoutBeingARule(StepKinds kind, string named)
    {
        var v = UnlockQuestPolicy.Judge(Q(2164) with { Steps = kind });
        Assert.Equal(UnlockRule.NotYet, v.Rule);
        Assert.Contains("can't do", v.Reason);
        Assert.Contains(named, v.Reason);
    }

    [Fact]
    public void StealthIsNamedBeforeAGap()
    {
        Assert.Equal(UnlockRule.Stealth, UnlockQuestPolicy.Judge(Q(1253) with { Steps = StepKinds.Stealth | StepKinds.Carry }).Rule);
    }

    [Fact]
    public void ASayStepFollowsTheLeaveOutSaySetting()
    {
        var says = Q(1252) with { Steps = StepKinds.Say };
        Assert.True(UnlockQuestPolicy.Judge(says).CanPlay);
        Assert.Equal(UnlockRule.LeftOutSay, UnlockQuestPolicy.Judge(says, leaveOutSay: true).Rule);
        // A phrase only the script shows (the run reads it before it plays).
        Assert.Equal(UnlockRule.LeftOutSay, UnlockQuestPolicy.Judge(Q(1252), leaveOutSay: true, scriptSays: true).Rule);
        Assert.True(UnlockQuestPolicy.Judge(Q(1252), leaveOutSay: false, scriptSays: true).CanPlay);
    }

    [Fact]
    public void OnlyUnlockQuestsAreJudged()
    {
        Assert.Equal(UnlockRule.NotUnlock, UnlockQuestPolicy.Judge(Q(1217) with { Kind = TribeQuestKind.RankUp }).Rule);
        Assert.Equal(UnlockRule.NotUnlock, UnlockQuestPolicy.Judge(Q(1217) with { Kind = TribeQuestKind.Daily }).Rule);
    }

    [Fact]
    public void TheDailyPolicyNoLongerCallsAnUnlockQuestDailiesOnly()
    {
        var j = QuestPolicy.Judge(Q(1217));
        Assert.Equal(PolicyRule.StoryQuest, j.Rule);
        Assert.DoesNotContain("only does dailies", j.Reason);
    }
}
