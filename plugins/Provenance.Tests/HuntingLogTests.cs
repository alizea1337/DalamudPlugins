using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Provenance.Core.Logic.Combat;
using Provenance.Modules.Logbook.Logic;
using Xunit;

namespace Provenance.Tests;

public sealed class HuntingLogTests
{
    private static readonly HuntingBook Gladiator = new(0, "Gladiator");
    private static readonly HuntingBook Company = new(9, "Twin Adder");

    [Fact]
    public void A_stun_near_the_deadline_preserves_the_remaining_time_for_log_credit_and_defence()
    {
        var start = DateTimeOffset.UnixEpoch;
        var guard = new HuntingCredit(0, 3);
        guard.Check(0, 0, start, engaged: true);
        var now = start.AddSeconds(359);
        Assert.Equal(HuntingState.Unread, guard.Check(null, 0, now, engaged: true));
        guard.ResumeAfterStun(TimeSpan.FromSeconds(6));
        Assert.Equal(HuntingState.Unread, guard.Check(null, 0, now.AddSeconds(6)));
        Assert.Equal(HuntingState.Working, guard.Check(0, 0, now.AddSeconds(6)));
        Assert.Equal(HuntingState.Stalled, guard.Check(0, 0, now.AddSeconds(7)));

        var calm = new CombatCalm(TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(1));
        calm.Begin(start.UtcDateTime);
        calm.ResumeAfterStun(TimeSpan.FromSeconds(6));
        Assert.Equal(CalmState.Waiting, calm.Check(true, start.UtcDateTime.AddSeconds(65)));
        Assert.Equal(CalmState.TimedOut, calm.Check(true, start.UtcDateTime.AddSeconds(66)));
    }

    [Fact]
    public void Only_a_running_whole_log_on_the_equipped_job_can_handover_during_combat()
    {
        Assert.True(HuntingPlan.CanDefendBetweenEntries(true, 4, 4));
        Assert.False(HuntingPlan.CanDefendBetweenEntries(false, 4, 4));
        Assert.False(HuntingPlan.CanDefendBetweenEntries(true, 4, 22));
        Assert.False(HuntingPlan.CanDefendBetweenEntries(true, 0, 0));
    }

    [Fact]
    public void An_unrelated_enemy_and_a_FATE_enemy_are_only_ever_fought_in_defence()
    {
        var area = new HuntingArea("Greentear", HuntingPlace.Field, 148, Level: 5);
        Assert.Equal(HuntEnemy.Mark, area.Enemy(true, 0, 10, 148, 5, false));
        Assert.Equal(HuntEnemy.Other, area.Enemy(false, 0, 10, 148, 5, false));
        Assert.Equal(HuntEnemy.Mark, area.Enemy(true, 0, 10, 148, 6, false));
        Assert.Equal(HuntEnemy.Other, area.Enemy(true, 0, 10, 148, 9, false));
        Assert.Equal(HuntEnemy.Other, area.Enemy(true, 0, 10, 152, 5, false));
        foreach (var matches in new[] { false, true })
        {
            var fate = area.Enemy(matches, 0, 10, 148, 5, inFate: true);
            Assert.Equal(HuntEnemy.Other, fate);
            var fight = new HuntEngagement();
            var now = DateTime.UnixEpoch;
            Assert.NotNull(fight.DefenceRank(1, fate));
            fight.Select(1, true, now, eligible: fate == HuntEnemy.Mark);
            Assert.Equal(HuntContact.Fight, fight.Contact(fate, fighting: true, attackingUs: true, noTarget: false, struck: false, now));
            Assert.False(fight.CountLogFight(struck: true, deathSeen: true));
            // Once it leaves us alone it is left alone too.
            Assert.Equal(HuntContact.Leave, fight.Contact(fate, fighting: true, attackingUs: false, noTarget: false, struck: true, now));
            Assert.Equal(HuntContact.Leave, fight.Contact(fate, fighting: false, attackingUs: false, noTarget: true, struck: true, now));
        }
    }

    [Fact]
    public void A_credited_kill_gives_the_trip_five_more_minutes_when_less_was_left()
    {
        var start = DateTimeOffset.UnixEpoch;
        var end = start.AddMinutes(10);
        var guard = new HuntingCredit(0, 8);
        guard.Check(0, 0, start.AddMinutes(9), engaged: true);
        Assert.Equal(end, guard.Deadline(end, 0, start.AddMinutes(9)));
        guard.Check(1, 0, start.AddMinutes(9), engaged: true);
        Assert.Equal(start.AddMinutes(14), guard.Deadline(end, 0, start.AddMinutes(9)));
        Assert.Equal(end, guard.Deadline(end, 1, start.AddMinutes(9)));
        // An early kill takes nothing away.
        Assert.Equal(end, guard.Deadline(end, 0, start.AddMinutes(2)));
    }

    [Theory]
    [InlineData(2u)]
    [InlineData(142u)]
    [InlineData(149u)]
    [InlineData(201u)]
    [InlineData(5803u)]
    public void Stun_waits_for_control_then_resumes_but_zero_HP_still_ends_the_hunt(uint effect)
    {
        Assert.True(HuntHealth.IsStun(effect));
        Assert.False(HuntHealth.IsStun(18)); // Poison
        Assert.Equal(HuntControl.Wait, HuntHealth.Check(80, dead: false, stunned: true));
        Assert.Equal(HuntControl.Wait, HuntHealth.Check(80, dead: true, stunned: true));
        Assert.Equal(HuntControl.Ready, HuntHealth.Check(80, dead: false, stunned: false));
        Assert.Equal(HuntControl.KnockedOut, HuntHealth.Check(0, dead: true, stunned: true));
        Assert.Equal(HuntControl.KnockedOut, HuntHealth.Check(0, dead: false, stunned: false));
        Assert.Equal(HuntControl.KnockedOut, HuntHealth.Check(80, dead: true, stunned: false));
    }

    [Theory]
    [InlineData(0, 0, 10001, 5)]
    [InlineData(7, 3, 260031, 5)]
    [InlineData(11, 4, 290041, 5)]
    [InlineData(9, 2, 2000021, 3)]
    public void RowsForClassArcanistRogueOrCompany(int slot, int rank, uint first, int ranks)
    {
        var book = new HuntingBook(slot, "");
        Assert.Equal(first, book.First(rank));
        Assert.Equal(ranks, book.Ranks);
    }

    [Fact]
    public void UnloadedOrMismatchedSlotsNeverShowFortyMissingTargets()
    {
        Assert.Null(Gladiator.Snapshot(false, 0, 0, new byte[40]));
        Assert.Null(Company.Snapshot(true, 8, 0, new byte[40]));
        Assert.Null(Company.Snapshot(true, 9, 4, new byte[40]));
        Assert.Null(Gladiator.Snapshot(true, 0, -1, new byte[40]));
        Assert.Null(Gladiator.Snapshot(true, 0, 1, new byte[39]));
    }

    [Fact]
    public void BlankUnselectedSlotsAreAllowedButInconsistentDataDisablesTheSnapshot()
    {
        var slots = new (int Index, int Rank, bool Any)[12];
        Assert.False(HuntingBook.Ready(slots));
        slots[6] = (6, 2, true);
        Assert.True(HuntingBook.Ready(slots));
        slots[7] = (0, 0, true);
        Assert.False(HuntingBook.Ready(slots));
        slots[7] = (1, 0, false);
        Assert.False(HuntingBook.Ready(slots));
        slots[7] = (7, 0, false);
        slots[8] = (8, 4, true);
        Assert.False(HuntingBook.Ready(slots));
    }

    [Fact]
    public void JoinUsesBothEntryAndTargetAndDoesNotReuseLastRanksCounters()
    {
        var counts = new byte[40];
        counts[0] = 4;
        counts[6] = 2;
        var slot = Gladiator.Snapshot(true, 0, 1, counts)!;
        var targets = new HuntingTarget[]
        {
            new(10001, 0, 123, "old", "enemy", 5, []),
            new(10011, 0, 123, "current", "enemy", 4, []),
            new(10012, 2, 234, "current", "other", 3, []),
            new(10021, 0, 123, "later", "enemy", 3, []),
        };
        var current = slot.Open(targets);
        var mark = Assert.Single(current);
        Assert.Equal(234u, mark.Target.Npc);
        Assert.Equal(1, mark.Remaining);
        Assert.Equal(5, slot.Credit(targets[0]));
        Assert.Null(slot.Credit(targets[3]));
        Assert.Null(Company.Snapshot(true, 9, 1, counts)!.Credit(targets[1]));
        Assert.Equal(3, Gladiator.Snapshot(true, 0, 2, new byte[40])!.Credit(mark.Target));
        Assert.Empty(Gladiator.Snapshot(true, 0, 5, counts)!.Open(targets));
    }

    [Fact]
    public void PrefersEquippedJobForThisClassAndRespectsCompanyMembership()
    {
        Assert.Equal(19u, Gladiator.Job(19, 21, _ => true));
        Assert.Equal(19u, Gladiator.Job(21, 21, job => job == 19));
        Assert.Equal(0u, Gladiator.Job(21, 21, job => job == 21));
        Assert.Equal(28u, new HuntingBook(7, "").Job(28, 27, _ => true));
        Assert.Equal(30u, new HuntingBook(11, "").Job(19, 27, _ => true));
        Assert.Equal(21u, Company.Job(21, 19, _ => true));
        Assert.Equal(19u, Company.Job(8, 19, job => job == 19));
    }

    [Fact]
    public void TravelAndHuntingUseDifferentEvidence()
    {
        var flag = new HuntingArea("area", HuntingPlace.Flag, 140, new(1, 2));
        Assert.True(flag.CanVisit);
        Assert.False(flag.CanHunt(0, 100));
        foreach (var place in new[] { HuntingPlace.Duty, HuntingPlace.Fate, HuntingPlace.Unknown })
            Assert.False((flag with { Place = place }).CanVisit);
        var field = flag with { Place = HuntingPlace.Field, Level = 14 };
        Assert.False(field.CanHunt(1, 13));
        Assert.False(field.CanHunt(2, 19));
        Assert.True(field.CanHunt(1, 16));
        Assert.False((field with { Level = 0 }).CanHunt(1, 16));
        Assert.False((field with { Position = new(float.NaN, 1) }).CanHunt(1, 16));
    }

    [Theory]
    [InlineData(195, 148, 69, 8)] // Hoglet
    [InlineData(120, 148, 69, 9)] // Anole
    [InlineData(47, 148, 68, 4)] // Forest Funguar
    [InlineData(197, 148, 68, 7)] // Bog Yarzon
    [InlineData(225, 152, 73, 11)] // Goblin Hunter, its FATE is in Western La Noscea
    [InlineData(251, 145, 252, 27)] // Amalj'aa Ranger
    [InlineData(436, 154, 86, 47)] // Ixali Windtalon
    public void Field_targets_can_be_hunted_but_never_their_FATE_counterparts(int npc, uint territory, uint location, int level)
    {
        using var json = ShippedPlaces();
        var pin = Assert.Single(json.RootElement.GetProperty(npc.ToString()).EnumerateArray());
        Assert.Equal(location, pin.GetProperty("Location").GetUInt32());
        var area = ReadArea(pin);
        Assert.True(area.CanHunt(0, level + 2));
        Assert.False(area.CanHunt(0, level + 1));
        Assert.True(area.CanEngage(0, level + 2, territory, level, false));
        Assert.False(area.CanEngage(0, 100, territory, level, true));
    }

    [Fact]
    public void The_arbor_buzzard_needs_a_floor_above_the_water_only_in_Western_La_Noscea()
    {
        using var json = ShippedPlaces();
        var pins = json.RootElement.GetProperty("13").EnumerateArray().ToArray();
        Assert.Equal(3, pins.Length);
        var western = Assert.Single(pins, p => p.GetProperty("Territory").GetUInt32() == 138);
        Assert.Equal(3.3f, western.GetProperty("Height").GetSingle());
        Assert.All(pins.Where(p => p.GetProperty("Territory").GetUInt32() != 138),
            p => Assert.False(p.TryGetProperty("Height", out _)));
    }

    [Theory]
    [InlineData(404, 134, 162, -59.9f, -124.9f, 26.7f)]
    [InlineData(117, 135, 166, 64.9f, 729.3f, 57f)]
    [InlineData(399, 135, 166, 84.9f, 714.3f, 56f)]
    [InlineData(409, 135, 166, -10f, 704.3f, 42.4f)]
    [InlineData(394, 138, 170, 524.5f, 299.7f, 25f)]
    [InlineData(400, 138, 170, 749.3f, 359.6f, 50.1f)]
    [InlineData(410, 138, 170, 619.4f, 379.6f, 26.2f)]
    [InlineData(420, 138, 170, 614.4f, 309.7f, 43f)]
    [InlineData(380, 139, 174, -379.6f, 30f, 38.8f)]
    [InlineData(217, 140, 245, -279.7f, -714.3f, 15.3f)]
    [InlineData(227, 140, 245, -369.6f, -624.4f, 17.7f)]
    [InlineData(278, 140, 245, -389.6f, -584.4f, 24.4f)]
    [InlineData(298, 140, 244, -184.8f, -274.7f, 15f)]
    [InlineData(309, 140, 245, -424.6f, -479.5f, 23.6f)]
    [InlineData(635, 140, 245, -219.8f, -304.7f, 15f)]
    [InlineData(636, 140, 245, -284.7f, -294.7f, 15f)]
    [InlineData(292, 141, 249, 50f, -79.9f, 29.5f)]
    [InlineData(272, 145, 252, 69.9f, 20f, -4.7f)]
    [InlineData(275, 145, 253, 399.6f, 254.8f, -20.9f)]
    [InlineData(301, 145, 252, 20f, -50f, 2.2f)]
    [InlineData(634, 145, 253, 479.5f, 264.7f, -6.7f)]
    [InlineData(10, 148, 70, -174.8f, -124.9f, 4f)]
    [InlineData(131, 148, 72, -524.5f, -224.8f, 23f)]
    [InlineData(45, 153, 80, 144.9f, 174.8f, 31.3f)]
    [InlineData(112, 153, 82, 364.6f, 74.9f, -3.8f)]
    [InlineData(658, 155, 381, 464.5f, -309.7f, 249.5f)]
    [InlineData(660, 155, 380, 469.5f, 324.7f, 233.2f)]
    [InlineData(793, 156, 410, 504.5f, -759.3f, -4.4f)]
    [InlineData(1832, 180, 238, 99.9f, -719.3f, 24.0f)]
    [InlineData(1833, 180, 238, 79.9f, -684.3f, 24.8f)]
    [InlineData(1834, 180, 238, 79.9f, -684.3f, 24.8f)]
    [InlineData(1835, 180, 238, 79.9f, -684.3f, 24.8f)]
    [InlineData(1836, 180, 238, 25f, -774.2f, 21.7f)]
    public void Stacked_areas_use_the_walkable_spawn_floor_from_NavLab(int npc, uint territory, uint location,
        float x, float z, float height)
    {
        using var json = ShippedPlaces();
        var pin = Assert.Single(json.RootElement.GetProperty(npc.ToString()).EnumerateArray());
        Assert.Equal(territory, pin.GetProperty("Territory").GetUInt32());
        Assert.Equal(location, pin.GetProperty("Location").GetUInt32());
        Assert.Equal(x, pin.GetProperty("X").GetSingle());
        Assert.Equal(z, pin.GetProperty("Z").GetSingle());
        Assert.True(pin.TryGetProperty("Height", out var y));
        Assert.Equal(height, y.GetSingle());
    }

    [Theory]
    [InlineData(60, 152, 539.5f, -59.9f)] // 3rd Cohort Secutor
    [InlineData(223, 152, -69.9f, 189.8f)] // Ziz Gorlin
    [InlineData(1850, 155, -874.1f, 30f)] // Baritine Croc
    public void Target_approaches_use_the_points_reached_on_foot_in_NavLab(int npc, uint territory, float x, float z)
    {
        using var json = ShippedPlaces();
        var pin = Assert.Single(json.RootElement.GetProperty(npc.ToString()).EnumerateArray());
        Assert.Equal(territory, pin.GetProperty("Territory").GetUInt32());
        Assert.Equal(x, pin.GetProperty("X").GetSingle());
        Assert.Equal(z, pin.GetProperty("Z").GetSingle());
        Assert.False(pin.TryGetProperty("Height", out _));
    }

    private static JsonDocument ShippedPlaces()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "plugins", "Provenance"))) dir = dir.Parent;
        return JsonDocument.Parse(File.ReadAllBytes(Path.Combine(dir!.FullName, "plugins", "Provenance", "Resources", "hunting.json")));
    }

    private static HuntingArea ReadArea(JsonElement pin)
        => new("", Enum.Parse<HuntingPlace>(pin.GetProperty("Place").GetString()!),
            pin.GetProperty("Territory").GetUInt32(), new(pin.GetProperty("X").GetSingle(), pin.GetProperty("Z").GetSingle()),
            pin.GetProperty("Level").GetInt32());

    [Fact]
    public void ShippedPlacesAreKeyedByMonsterAndDoNotRouteIntoDutiesOrFates()
    {
        using var json = ShippedPlaces();
        var monsters = json.RootElement;
        Assert.Equal(362, monsters.EnumerateObject().Count());
        Assert.Equal("Duty", monsters.GetProperty("1188")[0].GetProperty("Place").GetString()); // doctore, Halatali
        // The duty names in MonsterNoteTarget are areas inside ordinary outdoor zones.
        string[] duty = ["35", "1188", "1189", "1190", "1194", "1196", "1354", "1548", "1549", "1557",
            "1559", "1565", "1567", "1569", "1574", "1575", "1580", "1585", "1592", "1594"];
        Assert.Equal(368, monsters.EnumerateObject().Sum(m => m.Value.GetArrayLength()));
        Assert.All(duty, id => Assert.True(monsters.TryGetProperty(id, out _)));
        foreach (var monster in monsters.EnumerateObject())
        foreach (var pin in monster.Value.EnumerateArray())
        {
            Assert.True(pin.GetProperty("Zone").GetUInt32() > 0);
            var area = ReadArea(pin);
            Assert.Equal(duty.Contains(monster.Name) ? HuntingPlace.Duty : HuntingPlace.Field, area.Place);
            Assert.False(area.CanEngage(0, 100, area.Territory, area.Level, inFate: true));
            Assert.Equal(area.Place == HuntingPlace.Field, area.CanHunt(4, 100));
            Assert.Equal(area.Place is HuntingPlace.Field or HuntingPlace.Flag, area.CanVisit);
            Assert.Equal(area.Place == HuntingPlace.Field, area.Level > 0);
            if (!area.CanVisit) Assert.Equal(0u, area.Territory);
        }
    }

    [Fact]
    public void MatchingNameAloneCannotStartCombat()
    {
        var area = new HuntingArea("zone", HuntingPlace.Field, 140, new(1, 2), 14);
        Assert.True(area.CanEngage(1, 16, 140, 14, false));
        Assert.False(area.CanEngage(1, 16, 140, 14, true));
        Assert.False(area.CanEngage(1, 16, 141, 14, false));
        Assert.False(area.CanEngage(1, 16, 140, 0, false));
        Assert.False(area.CanEngage(1, 16, 140, 15, false));
        Assert.False(area.CanEngage(1, 14, 140, 14, false));
    }

    [Fact]
    public void AMarkAboveTheTablesLevelIsFoughtFromTwoLevelsAbove()
    {
        var area = new HuntingArea("zone", HuntingPlace.Field, 140, new(1, 2), 14);
        Assert.True(area.CanEngage(1, 100, 140, 15, false));
        Assert.True(area.CanEngage(1, 20, 140, 18, false));
        Assert.False(area.CanEngage(1, 20, 140, 19, false));
        Assert.False(area.CanEngage(1, 100, 140, 15, true)); // a FATE's, however low
        Assert.False(area.CanEngage(1, 100, 141, 15, false));
    }

    [Fact]
    public void DefendingOnTheWayDoesNotConsumeTheTwoFightsWithoutCredit()
    {
        var now = DateTimeOffset.UnixEpoch;
        var guard = new HuntingCredit(0, 3);
        var engagement = new HuntEngagement();
        var fights = 0;
        HuntingState Defend(ulong id, bool eligible)
        {
            engagement.Select(id, true, now.UtcDateTime, eligible);
            if (engagement.CountLogFight(struck: true, deathSeen: true)) fights++;
            engagement.Clear();
            return guard.Check(0, fights, now);
        }

        Assert.Equal(HuntingState.Working, Defend(1, false));
        Assert.Equal(HuntingState.Working, Defend(2, false));
        Assert.Equal(0, fights);
        Assert.Equal(HuntingState.Working, Defend(3, true));
        Assert.Equal(HuntingState.Stalled, Defend(4, true));
    }

    [Fact]
    public void OnlyCountAnEligibleOpponentThatWasStruckAndSeenToDie()
    {
        var engagement = new HuntEngagement();
        var now = DateTime.UnixEpoch;
        engagement.Select(1, false, now, true);
        Assert.False(engagement.CountLogFight(struck: false, deathSeen: true));
        Assert.False(engagement.CountLogFight(struck: true, deathSeen: false));
        // A selected monster can turn on us without becoming a different fight.
        Assert.False(engagement.Select(1, true, now, false));
        Assert.True(engagement.CountLogFight(struck: true, deathSeen: true));
        engagement.Select(2, true, now, false);
        Assert.False(engagement.CountLogFight(struck: true, deathSeen: true));
        engagement.Clear();
        Assert.False(engagement.CountLogFight(struck: true, deathSeen: true));
    }

    [Fact]
    public void MissingOrRegressingCountsHaveOneFiveSecondGraceUntilAValidRead()
    {
        var now = DateTimeOffset.UnixEpoch;
        var guard = new HuntingCredit(1, 3);
        Assert.Equal(HuntingState.Unread, guard.Check(null, 0, now));
        Assert.Equal(HuntingState.Working, guard.Check(2, 1, now.AddSeconds(4)));
        Assert.Equal(HuntingState.Unread, guard.Check(1, 1, now.AddSeconds(5)));
        Assert.Equal(HuntingState.Unread, guard.Check(null, 1, now.AddSeconds(9)));
        Assert.Equal(HuntingState.Unavailable, guard.Check(1, 1, now.AddSeconds(10)));
    }

    [Fact]
    public void TravelAndUnrelatedFightsDoNotStartTheMissingCreditClock()
    {
        var now = DateTimeOffset.UnixEpoch;
        var guard = new HuntingCredit(0, 3);
        Assert.Equal(HuntingState.Working, guard.Check(0, 0, now.AddMinutes(6)));
        var engaged = now.AddMinutes(7);
        Assert.Equal(HuntingState.Working, guard.Check(0, 0, engaged, engaged: true));
        Assert.Equal(HuntingState.Working, guard.Check(0, 0, engaged.AddSeconds(359)));
        Assert.Equal(HuntingState.Stalled, guard.Check(0, 0, engaged.AddMinutes(6)));
    }

    [Fact]
    public void CreditJustBeforeTheCorpseIsSeenDoesNotUseOneOfTheTwoUncreditedFights()
    {
        var now = DateTimeOffset.UnixEpoch;
        var guard = new HuntingCredit(0, 3);
        Assert.Equal(HuntingState.Working, guard.Check(1, 0, now, engaged: true));
        Assert.Equal(HuntingState.Working, guard.Check(1, null, now, engaged: true));
        Assert.Equal(HuntingState.Working, guard.Check(1, 1, now));
        Assert.Equal(HuntingState.Working, guard.Check(1, 2, now));
        Assert.Equal(HuntingState.Stalled, guard.Check(1, 3, now));
        Assert.Equal(HuntingState.Working, guard.Check(1, 2, now.AddMinutes(6), engaged: true));
        Assert.Equal(HuntingState.Stalled, guard.Check(1, 2, now.AddMinutes(6)));
    }

    [Fact]
    public void CreditDuringLootAppliesToTheFightThatJustFinished()
    {
        var now = DateTimeOffset.UnixEpoch;
        var guard = new HuntingCredit(0, 3);
        Assert.Equal(HuntingState.Working, guard.Check(1, null, now));
        Assert.Equal(HuntingState.Working, guard.Check(1, 1, now));
        Assert.Equal(HuntingState.Working, guard.Check(1, 2, now));
        Assert.Equal(HuntingState.Stalled, guard.Check(1, 3, now));
    }

    [Fact]
    public void NoKillCreditStopsTheSelectedTargetAndGenuineCreditResetsTheLimit()
    {
        var now = DateTimeOffset.UtcNow;
        var guard = new HuntingCredit(1, 5);
        Assert.Equal(HuntingState.Working, guard.Check(1, 1, now));
        Assert.Equal(HuntingState.Working, guard.Check(2, 2, now));
        Assert.Equal(HuntingState.Working, guard.Check(2, 3, now));
        Assert.Equal(HuntingState.Stalled, guard.Check(2, 4, now));
        Assert.Equal(HuntingState.Stalled, guard.Check(2, 3, now.AddMinutes(6)));
        Assert.Equal(HuntingState.Unread, guard.Check(null, 3, now));
        Assert.Equal(HuntingState.Unread, guard.Check(1, 3, now));
        Assert.Equal(HuntingState.Credited, guard.Check(5, 4, now));
    }
}
