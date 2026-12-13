using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Provenance.Modules.Tribes.Logic;
using Xunit;

namespace Provenance.Tests;

public class RankQuestPolicyTests
{
    /// <summary>
    /// Every non-repeatable society quest with a rank (the 97 rank quests and the six Qitari stela quests), from the Quest
    /// sheet (xivapi ffxiv-datamining csv/en/Quest.csv, 2026-12-13): number | society | rank | kind | classes | level |
    /// ClassJobCategory1 (a step for another class; 0 on all of them) | the script arguments that matter to the step kinds
    /// (talk, objects, cutscenes, items and texts left out).
    /// </summary>
    private static readonly string[] Sheet =
    {
        "1219|1|1|RankUp|Battle|46|0|MOUNT0=23 ACTION0=1764 ENEMY0=4583667 ENEMY1=4583668 ENEMY2=4583669 ENEMY3=4583682 ENEMY4=4583683 ENEMY5=4583684 ENEMY6=4583685 ENEMY7=4583686 ENEMY8=4583687 EVENTRANGE0=4508326 HOWTO_EXBAR=156",
        "1220|1|2|RankUp|Battle|48|0|ENEMY0=4508674 ENEMY1=4508675 ENEMY2=4508676 ENEMY3=4508677 ENEMY4=4508678 ENEMY5=4508679 ENEMY6=4508680 LEVEL_ID_NPC_01=4508694 LEVEL_ID_NPC_02=4508695 LEVEL_ID_NPC_03=4508696 LEVEL_ID_NPC_04=4508697",
        "1221|1|3|RankUp|Battle|48|0|ENEMY0=4508701 ENEMY1=2453",
        "1254|2|1|RankUp|Battle|45|0|STATUS0=416 STATUS1=404 CARRY0=5 ET_UNPAN=3 ET_TOUMEI=4",
        "1255|2|2|RankUp|Battle|48|0|EVENTRANGE0=4576917 ENEMY0=4497834",
        "1256|2|3|RankUp|Battle|48|0|ENEMY0=4549562 EVENTRANGE0=4577358 ENEMY1=4499133 ENEMY2=4499134 ENEMY3=4499135 STATUS0=404 CARRY0=5 ET_UNPAN=3 ET_GOEI=10",
        "1322|3|1|RankUp|Battle|44|0|TERRITORYTYPE0=180 ENEMY0=4676671 ENEMY1=4676672 BINDACTOR_BAGO01=4627251 LOG_MES_BREP_RANKUP=3230 SE_DOOROPEN=61 SE_DOORCLOSE=62 SE_DOKAN=60 BINDACTOR_00302=4627234",
        "1323|3|2|RankUp|Battle|48|0|EVENTRANGE0=4627295 ENEMY0=4676674 ENEMY1=4676675 ENEMY2=4676676 LOG_MES_BREP_RANKUP=3230",
        "1324|3|3|RankUp|Battle|48|0|TERRITORYTYPE0=180 LOG_MES_BREP_RANKUP=3230 SE_DOKAN=60 SE_DOOROPEN=61 SE_DOORCLOSE=62",
        "1376|4|1|RankUp|Battle|46|0|TERRITORYTYPE0=138 ENEMY0=767 ENEMY1=2832 LOG_MES_BREP_RANKUP=3230 SE_ID_EVENT_WAVESOUND=65 EVENT_ITEM=759",
        "1377|4|2|RankUp|Battle|48|0|TERRITORYTYPE0=138 LOG_MES_BREP_RANKUP=3230 EVENT_ITEM=759",
        "1378|4|3|RankUp|Battle|48|0|ENEMY0=775 ENEMY1=4667376 TERRITORYTYPE0=138 ENEMY2=765 LOG_MES_BREP_RANKUP=3230 SE_ID_EVENT_KEY_OPEN=63 EVENT_ITEM=759 VFX_REACTION=177",
        "1488|5|1|RankUp|Crafter|1|0|STATUS0=548",
        "1489|5|2|RankUp|Crafter|1|0|STATUS0=549",
        "1490|5|3|RankUp|Crafter|1|0|",
        "1491|5|4|RankUp|Crafter|1|0|STATUS0=547 EVENTRANGE0=4892245",
        "1492|5|5|RankUp|Crafter|1|0|",
        "1493|5|6|RankUp|Crafter|1|0|STATUS0=549",
        "2165|6|1|RankUp|Battle|50|0|EVENTRANGE0=6085458 ENEMY0=6085461 ENEMY1=6085462 ENEMY2=6085463",
        "2166|6|2|RankUp|Battle|50|0|BGM_MUSIC_EVENT_RISE_IN_ARMS=86",
        "2167|6|3|RankUp|Battle|50|0|EVENTRANGE0=6085475 ENEMY0=6085478 ENEMY1=6085479 ENEMY2=6085480",
        "2168|6|4|RankUp|Battle|50|0|EVENTRANGE0=6085489 ENEMY0=6085493",
        "2169|6|5|RankUp|Battle|50|0|EVENTRANGE0=6164987 EVENTRANGE1=6164989 BGM_MUSIC_EVENT_RISE_IN_ARMS=86",
        "2170|6|6|RankUp|Battle|50|0|EMOTE_DANCE_BANUBANU=120",
        "2225|6|7|RankUp|Battle|50|0|",
        "2256|7|3|RankUp|Battle|50|0|ENEMY0=6215154 QST_HEAVNA606=67191",
        "2257|7|4|RankUp|Battle|50|0|ENEMY0=6215167 ENEMY1=6215169 QST_HEAVNA606=67191",
        "2258|7|5|RankUp|Battle|50|0|EVENTRANGE0=6215518 ENEMY0=6215174 ENEMY1=6215175 EVENTRANGE1=6215519 ENEMY2=6215181 ENEMY3=6215183",
        "2259|7|6|RankUp|Battle|50|0|EVENTRANGE0=6215520 ENEMY0=6215188 ENEMY1=6215189 ENEMY2=6215190",
        "2260|7|7|RankUp|Battle|50|0|",
        "2321|8|1|RankUp|Crafter|50|0|MOUNT0=89 ACTION0=6294",
        "2322|8|2|RankUp|Crafter|50|0|",
        "2323|8|3|RankUp|Crafter|50|0|MOUNT0=88 ACTION0=6293",
        "2324|8|4|RankUp|Crafter|50|0|",
        "2325|8|5|RankUp|Crafter|50|0|QST_VER320_MAIN=67777",
        "2326|8|6|RankUp|Crafter|50|0|",
        "2327|8|7|RankUp|Crafter|50|0|",
        "2974|9|3|RankUp|Battle|60|0|LEVEL_ENPC_ID_0=7091588 LEVEL_ENPC_ID_1=7097703 LEVEL_ENPC_ID_2=7097895 LEVEL_ENPC_ID_3=7124760 SNP0=19 SNP1=20",
        "2975|9|4|RankUp|Battle|60|0|EVENTRANGE0=7098492 ENEMY0=7098490 ENEMY1=7098491 ENEMY2=7098499 LEVEL_ENPC_ID_0=7091588 LEVEL_ENPC_ID_1=7098453 LEVEL_ENPC_ID_2=7098507 LEVEL_ENPC_ID_3=7098508 LEVEL_ENPC_ID_4=7098509 LEVEL_ENPC_ID_5=7124760",
        "2976|9|5|RankUp|Battle|60|0|EVENTRANGE0=7098669 ENEMY0=7098672 ENEMY1=7098673 LEVEL_ENPC_ID_0=7091588 LEVEL_ENPC_ID_1=7098607 LEVEL_ENPC_ID_2=7098608 LEVEL_ENPC_ID_3=7098657",
        "2977|9|6|RankUp|Battle|60|0|TERRITORYTYPE0=657 QUESTBATTLE0=179 TERRITORYTYPE1=613 LEVEL_ENPC_ID_0=7098741 LEVEL_ENPC_ID_1=6847923",
        "2978|9|7|RankUp|Battle|60|0|LEVEL_ENPC_ID_0=7103397 LEVEL_ENPC_ID_1=7103399 LEVEL_ENPC_ID_2=7103400 LEVEL_ENPC_ID_3=7103402",
        "3037|10|3|RankUp|Battle|60|0|MOUNT0=149 ACTION0=4583 LEVEL_ENPC_ID_0=7186845 LEVEL_ENPC_ID_1=7186933 LEVEL_ENPC_ID_2=7186932 LEVEL_ENPC_ID_3=7309549",
        "3038|10|4|RankUp|Battle|60|0|MOUNT0=147 ACTION0=4585 LEVEL_ENPC_ID_0=7186845 LEVEL_ENPC_ID_1=7186985 LEVEL_ENPC_ID_2=7186987 LEVEL_ENPC_ID_3=7186988 LEVEL_ENPC_ID_4=7188681 LEVEL_ENPC_ID_5=7186508 LEVEL_ENPC_ID_6=7186942 LEVEL_ENPC_ID_7=7260395",
        "3039|10|5|RankUp|Battle|60|0|EVENTRANGE0=7186950 ENEMY0=7186951 ENEMY1=7186952 LEVEL_ENPC_ID_0=7186944 LEVEL_ENPC_ID_1=7186945 LEVEL_ENPC_ID_2=7186981 LEVEL_ENPC_ID_3=7186982 LEVEL_ENPC_ID_4=7186845 LEVEL_ENPC_ID_5=7186943",
        "3040|10|6|RankUp|Battle|60|0|TERRITORYTYPE0=760 QUESTBATTLE0=182 TERRITORYTYPE1=612 LEVEL_ENPC_ID_0=7186955 LEVEL_ENPC_ID_3=7186967 LEVEL_ENPC_ID_4=7186968 LEVEL_ENPC_ID_5=7186845",
        "3041|10|7|RankUp|Battle|60|0|LEVEL_ENPC_ID_0=7186845 LEVEL_ENPC_ID_1=7186508 LEVEL_ENPC_ID_2=7243871 LEVEL_ENPC_ID_3=7243872 LEVEL_ENPC_ID_4=7243873 LEVEL_ENPC_ID_5=7243874",
        "3098|11|3|RankUp|Either|60|0|QST_PRODUCT_ITEM=22721 QST_GATHERING_ITEM_MIN=22617 QST_GATHERING_ITEM_HRV=22643 QST_GATHERING_ITEM_FSH=22669 LEVEL_ENPC_ID_0=7386686 LEVEL_ENPC_ID_1=7386687",
        "3099|11|4|RankUp|Either|60|0|MOUNT0=165 ACTION0=11499 LEVEL_ENPC_ID_0=7386984 LEVEL_ENPC_ID_1=7386691 LEVEL_ENPC_ID_2=7386694 LEVEL_ENPC_ID_3=7386695 LEVEL_ENPC_ID_4=7386690 QST_PRODUCT_ITEM=22722 QST_GATHERING_ITEM_MIN=22618 QST_GATHERING_ITEM_HRV=22644 QST_GATHERING_ITEM_FSH=22670",
        "3100|11|5|RankUp|Either|60|0|LEVEL_ENPC_ID_0=7386853 LEVEL_ENPC_ID_1=7386856 LEVEL_ENPC_ID_2=7386859 LEVEL_ENPC_ID_3=7396209 LEVEL_ENPC_ID_4=7396210 QST_PRODUCT_ITEM=22723 QST_GATHERING_ITEM_MIN=22619 QST_GATHERING_ITEM_HRV=22645 QST_GATHERING_ITEM_FSH=22671 SNP0=24",
        "3101|11|6|RankUp|Either|60|0|QST_PRODUCT_ITEM=22724 QST_GATHERING_ITEM_MIN=22620 QST_GATHERING_ITEM_HRV=22646 QST_GATHERING_ITEM_FSH=22672 LEVEL_ENPC_ID_0=7396214 LEVEL_ENPC_ID_1=5851082 LEVEL_ENPC_ID_2=7396213",
        "3102|11|7|RankUp|Either|60|0|LEVEL_ENPC_ID_0=7386859 LEVEL_ENPC_ID_1=7386856 LEVEL_ENPC_ID_2=7386853",
        "3684|12|3|RankUp|Battle|70|0|EVENTRANGE0=8156325 ENEMY0=8142005 TERRITORYTYPE0=891",
        "3685|12|4|RankUp|Battle|70|0|EVENTRANGE0=8156341 ENEMY0=8141984",
        "3686|12|5|RankUp|Battle|70|0|EVENTRANGE0=8156361 ENEMY0=8142024",
        "3687|12|6|RankUp|Battle|70|0|TERRITORYTYPE0=894 QUESTBATTLE0=5036 TERRITORYTYPE1=892",
        "3688|12|7|RankUp|Battle|70|0|",
        "3795|13|3|RankUp|Gatherer|70|0|QST_GATHERING_ITEM_MIN=29513 QST_GATHERING_ITEM_HRV=29539 QST_GATHERING_ITEM_FSH=29565",
        "3796|13|4|RankUp|Gatherer|70|0|QST_GATHERING_ITEM_MIN=29514 QST_GATHERING_ITEM_HRV=29540 QST_GATHERING_ITEM_FSH=29566",
        "3797|13|5|RankUp|Gatherer|70|0|QST_GATHERING_ITEM_MIN=29515 QST_GATHERING_ITEM_HRV=29541 QST_GATHERING_ITEM_FSH=29567",
        "3798|13|6|RankUp|Gatherer|70|0|QST_GATHERING_ITEM_MIN=29516 QST_GATHERING_ITEM_HRV=29542 QST_GATHERING_ITEM_FSH=29568",
        "3799|13|7|RankUp|Gatherer|70|0|EVENT_PICTRUE_01=879 EVENT_PICTRUE_02=880",
        "3800|13|4|Side|Gatherer|70|0|",
        "3801|13|4|Side|Gatherer|70|0|",
        "3802|13|5|Side|Gatherer|70|0|",
        "3803|13|5|Side|Gatherer|70|0|",
        "3804|13|6|Side|Gatherer|70|0|",
        "3805|13|6|Side|Gatherer|70|0|",
        "3897|14|3|RankUp|Crafter|70|0|",
        "3898|14|4|RankUp|Crafter|70|0|",
        "3899|14|5|RankUp|Crafter|70|0|EVENT_PICTRUE_01=928 EVENT_PICTRUE_02=929",
        "3900|14|6|RankUp|Crafter|70|0|",
        "3901|14|7|RankUp|Crafter|70|0|",
        "4546|15|3|RankUp|Battle|80|0|EVENTRANGE0=9169227 ENEMY0=9169233 SEQEV_TSURE_01=132 BIND_LEAD_01=9169235 ET_DOUKOU=5",
        "4547|15|4|RankUp|Battle|80|0|ENEMY0=9171090 SEQEV_TSURE_01=133 SEQEV_TSURE_02=135 BIND_LEAD_01=9170747 BIND_LEAD_02=9170748 ET_DOUKOU=5",
        "4548|15|5|RankUp|Battle|80|0|ENEMY0=9171123 ENEMY1=9171124",
        "4549|15|6|RankUp|Battle|80|0|ENEMY0=9171704 ENEMY1=9171705 ENEMY2=9171706 ENEMY3=9171707",
        "4550|15|7|RankUp|Battle|80|0|",
        "4602|16|3|RankUp|Gatherer|80|0|TERRITORYTYPE0=960 QST_GATHERING_ITEM_MIN=38277 QST_GATHERING_ITEM_HRV=38301 QST_GATHERING_ITEM_FSH=38325",
        "4603|16|4|RankUp|Gatherer|80|0|TERRITORYTYPE0=960 QST_GATHERING_ITEM_MIN=38278 QST_GATHERING_ITEM_HRV=38302 QST_GATHERING_ITEM_FSH=38326",
        "4604|16|5|RankUp|Gatherer|80|0|TERRITORYTYPE0=960 TERRITORYTYPE1=398 QST_GATHERING_ITEM_MIN=38279 QST_GATHERING_ITEM_HRV=38303 QST_GATHERING_ITEM_FSH=38327",
        "4605|16|6|RankUp|Gatherer|80|0|TERRITORYTYPE0=960 QST_GATHERING_ITEM_MIN=38280 QST_GATHERING_ITEM_HRV=38304 QST_GATHERING_ITEM_FSH=38328",
        "4606|16|7|RankUp|Gatherer|80|0|TERRITORYTYPE0=960",
        "4682|17|3|RankUp|Crafter|80|0|",
        "4683|17|4|RankUp|Crafter|80|0|EVENTRANGE0=9620285 EVENTRANGE1=9620294 SEQEV_TSURE_01=161 BIND_LEAD_01=9620241 ET_DOUKOU=5",
        "4684|17|5|RankUp|Crafter|80|0|",
        "4685|17|6|RankUp|Crafter|80|0|",
        "4686|17|7|RankUp|Crafter|80|0|",
        "5194|18|3|RankUp|Battle|90|0|ENEMY0=10958311 ENEMY1=11005336 ENEMY2=11005340 ENEMY3=11005368",
        "5195|18|4|RankUp|Battle|90|0|",
        "5196|18|5|RankUp|Battle|90|0|EVENT_PICTRUE_01=1375 EVENT_PICTRUE_02=1376",
        "5197|18|6|RankUp|Battle|90|0|EVENT_PICTRUE_01=1377 EVENT_PICTRUE_02=1378",
        "5198|18|7|RankUp|Battle|90|0|",
        "5256|19|3|RankUp|Gatherer|90|0|",
        "5257|19|4|RankUp|Gatherer|90|0|",
        "5258|19|5|RankUp|Gatherer|90|0|EVENTRANGE0=11543796 SEQEV_00=311 SEQEV_01=263 ET_DOUKOU=5",
        "5259|19|6|RankUp|Gatherer|90|0|",
        "5260|19|7|RankUp|Gatherer|90|0|",
        "5331|20|3|RankUp|Crafter|90|0|EVENT_PICTRUE_01=1528",
        "5332|20|4|RankUp|Crafter|90|0|",
        "5333|20|5|RankUp|Crafter|90|0|",
        "5334|20|6|RankUp|Crafter|90|0|",
        "5335|20|7|RankUp|Crafter|90|0|",
    };

    private static TribeQuest Parse(string line)
    {
        var p = line.Split('|');
        var steps = StepKinds.None;
        // As the data reader: ClassJobCategory1 set is a step on another class.
        if (p[6] != "0") steps |= StepKinds.OtherClass;
        foreach (var arg in p[7].Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = arg.IndexOf('=');
            var name = arg[..eq];
            var value = uint.Parse(arg[(eq + 1)..], CultureInfo.InvariantCulture);
            steps |= QuestArgKinds.Of(name, value);
            if (QuestArgKinds.ScriptEmote(name)) steps |= StepKinds.Emote;
        }
        var number = ushort.Parse(p[0], CultureInfo.InvariantCulture);
        return new TribeQuest(0x10000u + number, uint.Parse(p[1], CultureInfo.InvariantCulture), "Quest " + number,
            Enum.Parse<TribeQuestKind>(p[3]), int.Parse(p[2], CultureInfo.InvariantCulture), 0, 1, 1, Enum.Parse<TribeKind>(p[4]),
            int.Parse(p[5], CultureInfo.InvariantCulture), 0, steps, null, Array.Empty<QuestGather>(), 0, Array.Empty<uint>(), (0, 0),
            Array.Empty<uint>(), Array.Empty<uint>(), Array.Empty<uint>());
    }

    private static readonly IReadOnlyList<TribeQuest> All = Sheet.Select(Parse).ToList();

    private static TribeQuest Q(ushort number) => All.Single(q => q.Number == number);

    private static TribeQuest Made(ushort number, StepKinds steps, TribeQuestKind kind = TribeQuestKind.RankUp)
        => Q(number) with { Steps = steps, Kind = kind };

    [Fact]
    public void TheSheetHas97RankQuestsAndSixStelae()
    {
        Assert.Equal(97, All.Count(q => q.Kind == TribeQuestKind.RankUp));
        Assert.Equal(RankQuestPolicy.Stelae.OrderBy(n => n), All.Where(q => q.Kind == TribeQuestKind.Side).Select(q => q.Number).OrderBy(n => n));
    }

    [Theory]
    [InlineData(2977)]
    [InlineData(3040)]
    [InlineData(3687)]
    public void TheSoloDutiesAreNeverPlayed(ushort number)
    {
        var v = RankQuestPolicy.Judge(Q(number));
        Assert.Equal(RankRule.QuestBattle, v.Rule);
        Assert.Contains("solo duty", v.Reason);
        // Even with its flags gone from the data, and with no script lines.
        Assert.False(RankQuestPolicy.Judge(Made(number, StepKinds.None), false, false).CanPlay);
    }

    [Fact]
    public void NoRankQuestHasAStepForAnotherClass()
        => Assert.DoesNotContain(All, q => q.Has(StepKinds.OtherClass));

    [Fact]
    public void OnlyTheThreeSoloDutiesHaveAQuestBattleInTheirScript()
        => Assert.Equal(new ushort[] { 2977, 3040, 3687 }, All.Where(q => q.Has(StepKinds.QuestBattle)).Select(q => q.Number).OrderBy(n => n));

    [Fact]
    public void EveryCheckedQuestIsARankOrStelaQuestWithNothingTheRunCantDo()
    {
        const StepKinds refused = StepKinds.QuestBattle | StepKinds.Escort | StepKinds.PrivateArea | StepKinds.Snipe
                                  | StepKinds.Stealth | StepKinds.Carry | StepKinds.Emote | StepKinds.Say | StepKinds.OtherClass;
        foreach (var n in RankQuestPolicy.Checked)
        {
            var q = Q(n);
            Assert.True(q.Kind is TribeQuestKind.RankUp or TribeQuestKind.Side, $"{n}");
            Assert.False(q.Has(refused), $"{n} has {q.Steps & refused}");
            Assert.True(RankQuestPolicy.Judge(q).CanPlay, $"{n}");
        }
    }

    [Fact]
    public void ThePlayableListHas75Quests()
    {
        Assert.Equal(13, RankQuestPolicy.TalkOnly.Count);
        Assert.Equal(33, RankQuestPolicy.CraftOrGather.Count);
        Assert.Equal(23, RankQuestPolicy.FightsAndMounts.Count);
        Assert.Equal(75, RankQuestPolicy.Checked.Count);
        Assert.Equal(75, All.Count(q => RankQuestPolicy.Judge(q).CanPlay));
    }

    [Fact]
    public void EveryQuestLeftToThePlayerHasAReason()
    {
        foreach (var q in All.Where(q => !RankQuestPolicy.Judge(q).CanPlay))
        {
            var v = RankQuestPolicy.Judge(q);
            Assert.False(string.IsNullOrWhiteSpace(v.Reason));
            Assert.False(v.Reason!.EndsWith('.'));
            Assert.True(char.IsUpper(v.Reason[0]));
        }
    }

    [Theory]
    [InlineData(2974, RankRule.Minigame)]
    [InlineData(3100, RankRule.Minigame)]
    [InlineData(1256, RankRule.Escort)]
    [InlineData(4546, RankRule.Escort)]
    [InlineData(4547, RankRule.Escort)]
    [InlineData(4683, RankRule.Escort)]
    [InlineData(5258, RankRule.Escort)]
    [InlineData(5259, RankRule.Escort)]
    [InlineData(1254, RankRule.StealthOrCarry)]
    [InlineData(1322, RankRule.PrivateArea)]
    [InlineData(1376, RankRule.PrivateArea)]
    [InlineData(3684, RankRule.PrivateArea)]
    [InlineData(4606, RankRule.PrivateArea)]
    [InlineData(2170, RankRule.Public)]
    [InlineData(1255, RankRule.NotChecked)]
    [InlineData(1323, RankRule.NotChecked)]
    [InlineData(4548, RankRule.NotChecked)]
    [InlineData(4549, RankRule.NotChecked)]
    public void EachQuestLeftToThePlayerGetsItsOwnReason(ushort number, RankRule rule)
        => Assert.Equal(rule, RankQuestPolicy.Judge(Q(number)).Rule);

    [Fact]
    public void TheDataFlagsKeepAQuestWithThePlayerWhateverTheList()
    {
        // 2225 is a talk-only final; made-up flags from a later patch's script take it off.
        Assert.True(RankQuestPolicy.Judge(Q(2225)).CanPlay);
        Assert.Equal(RankRule.QuestBattle, RankQuestPolicy.Judge(Made(2225, StepKinds.QuestBattle)).Rule);
        Assert.Equal(RankRule.Minigame, RankQuestPolicy.Judge(Made(2225, StepKinds.Snipe)).Rule);
        Assert.Equal(RankRule.Escort, RankQuestPolicy.Judge(Made(2225, StepKinds.Escort)).Rule);
        Assert.Equal(RankRule.StealthOrCarry, RankQuestPolicy.Judge(Made(2225, StepKinds.Carry)).Rule);
        Assert.Equal(RankRule.PrivateArea, RankQuestPolicy.Judge(Made(2225, StepKinds.PrivateArea)).Rule);
        Assert.Equal(RankRule.Public, RankQuestPolicy.Judge(Made(2225, StepKinds.Say)).Rule);
        // A step for another class partway through (the Ixal dailies have them): refused like the dailies' policy does.
        Assert.Equal(RankRule.OtherClass, RankQuestPolicy.Judge(Made(1488, StepKinds.Craft | StepKinds.OtherClass)).Rule);
        Assert.Contains("another class", RankQuestPolicy.Judge(Made(1488, StepKinds.OtherClass)).Reason);
        // A fight or a mount is fine on a checked quest.
        Assert.True(RankQuestPolicy.Judge(Made(2225, StepKinds.Combat | StepKinds.Mount)).CanPlay);
    }

    [Fact]
    public void ASayOrEmoteInTheScriptKeepsACheckedQuestWithThePlayer()
    {
        Assert.Equal(RankRule.Public, RankQuestPolicy.Judge(Q(2225), scriptSays: true, scriptEmotes: false).Rule);
        Assert.Equal(RankRule.Public, RankQuestPolicy.Judge(Q(2225), scriptSays: false, scriptEmotes: true).Rule);
        Assert.True(RankQuestPolicy.Judge(Q(2225), false, false).CanPlay);
        // The reason of a quest already refused stays its own.
        Assert.Equal(RankRule.QuestBattle, RankQuestPolicy.Judge(Q(2977), true, true).Rule);
    }

    [Fact]
    public void ADailyOrUnlockQuestIsntJudgedAsARankQuest()
    {
        Assert.Equal(RankRule.NotRankQuest, RankQuestPolicy.Judge(Made(2225, StepKinds.None, TribeQuestKind.Daily)).Rule);
        Assert.Equal(RankRule.NotRankQuest, RankQuestPolicy.Judge(Made(2225, StepKinds.None, TribeQuestKind.Unlock)).Rule);
    }

    [Fact]
    public void ARankQuestIsNeverDoneWithTheDailiesEvenWhenItCanBePlayed()
    {
        // The planner takes a quest in the journal into the day's batch when QuestPolicy says the run can do it.
        foreach (var q in All.Where(q => q.Kind == TribeQuestKind.RankUp))
        {
            var j = QuestPolicy.Judge(q);
            Assert.False(j.RunCanDo, $"{q.Number}");
            if (q.Number is 2974 or 3100) Assert.Equal(PolicyRule.Never, j.Rule);
            else Assert.Equal(PolicyRule.RankQuest, j.Rule);
        }
        Assert.Contains("Play the rank quest", QuestPolicy.Judge(Q(2225)).Reason);
        Assert.Contains("solo duty", QuestPolicy.Judge(Q(2977)).Reason);
    }

    [Fact]
    public void TheArgumentTableReadsTheKindsTheDataReaderUsedToRead()
    {
        Assert.Equal(StepKinds.Combat, QuestArgKinds.Of("ENEMY3", 1));
        Assert.Equal(StepKinds.None, QuestArgKinds.Of("ENEMY_LIST", 1));
        Assert.Equal(StepKinds.Carry, QuestArgKinds.Of("STATUS0", 404));
        Assert.Equal(StepKinds.Stealth, QuestArgKinds.Of("STATUS1", 416));
        Assert.Equal(StepKinds.None, QuestArgKinds.Of("STATUS0", 548));
        Assert.Equal(StepKinds.SubZone | StepKinds.PrivateArea, QuestArgKinds.Of("TERRITORYTYPE0", 180));
        Assert.Equal(StepKinds.None, QuestArgKinds.Of("TERRITORYTYPE0", 0));
        Assert.Equal(StepKinds.Snipe, QuestArgKinds.Of("SNIPE_0", 1));
        Assert.Equal(StepKinds.Escort, QuestArgKinds.Of("ET_GOEI", 10));
        Assert.Equal(StepKinds.Escort, QuestArgKinds.Of("SEQEV_TSURE_01", 132));
        Assert.Equal(StepKinds.QuestBattle, QuestArgKinds.Of("QUESTBATTLE0", 179));
        Assert.Equal(StepKinds.Mount, QuestArgKinds.Of("MOUNT0", 23));
        Assert.True(QuestArgKinds.ScriptEmote("EMOTE_DANCE_BANUBANU"));
    }
}
