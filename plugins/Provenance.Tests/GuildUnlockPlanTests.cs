using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Modules.Guilds.Logic;
using Xunit;

namespace Provenance.Tests;

public sealed class GuildUnlockPlanTests
{
    private const uint Carpenter = 8, Goldsmith = 11, Weaver = 13,
        Culinarian = 15, Miner = 16, Botanist = 17, Fisher = 18;

    private static readonly Dictionary<uint, int> AllUnlocked = Enumerable.Range(8, 11).ToDictionary(j => (uint)j, _ => 50);

    private static GuildUnlockInput Input(Dictionary<uint, int> levels, int combatLevel = 50, params GuildCity[] attuned)
        => new(job => levels.GetValueOrDefault(job), combatLevel, attuned.Length == 0 ? _ => true : city => attuned.Contains(city));

    private static Dictionary<uint, int> Missing(params uint[] jobs)
    {
        var levels = new Dictionary<uint, int>(AllUnlocked);
        foreach (var j in jobs) levels[j] = 0;
        return levels;
    }

    [Fact]
    public void Every_crafter_and_gatherer_has_its_guild_quests_and_city()
    {
        Assert.Equal(Enumerable.Range(8, 11).Select(j => (uint)j), GuildUnlockPlan.Guilds.Select(g => g.Job));
        var carpenter = GuildUnlockPlan.Guilds.Single(g => g.Job == Carpenter);
        Assert.Equal((65720u, 65674u, GuildCity.Gridania), (carpenter.IntroQuest, carpenter.WayQuest, carpenter.City));
        Assert.Equal(GuildCity.LimsaLominsa, GuildUnlockPlan.Guilds.Single(g => g.Job == Fisher).City);
        Assert.Equal(GuildCity.Uldah, GuildUnlockPlan.Guilds.Single(g => g.Job == Miner).City);
    }

    [Fact]
    public void Only_the_classes_not_yet_unlocked_are_offered()
    {
        var offer = GuildUnlockPlan.Offer(Input(Missing(Weaver, Botanist)));
        Assert.Equal(new[] { Weaver, Botanist }, offer.Select(e => e.Job));
        Assert.All(offer, e => Assert.Null(e.Why));
    }

    [Fact]
    public void Nothing_is_offered_when_every_class_is_unlocked()
        => Assert.Empty(GuildUnlockPlan.Offer(Input(AllUnlocked)));

    [Fact]
    public void A_class_in_a_city_whose_aetheryte_isnt_attuned_says_so()
    {
        var offer = GuildUnlockPlan.Offer(Input(Missing(Carpenter, Miner), 50, GuildCity.Uldah, GuildCity.LimsaLominsa));
        Assert.Contains("Gridania", offer.Single(e => e.Job == Carpenter).Why);
        Assert.Null(offer.Single(e => e.Job == Miner).Why);
    }

    [Fact]
    public void Without_a_combat_class_at_level_10_every_class_waits_for_it()
    {
        var offer = GuildUnlockPlan.Offer(Input(Missing(Carpenter, Miner), combatLevel: 9));
        Assert.All(offer, e => Assert.Contains("level 10", e.Why));
    }

    [Fact]
    public void The_trip_visits_one_city_at_a_time_starting_with_the_one_the_character_is_in()
    {
        var order = GuildUnlockPlan.Order(new[] { Carpenter, Miner, Fisher, Botanist, Goldsmith, Culinarian }, GuildCity.Uldah);
        Assert.Equal(new[] { Goldsmith, Miner, Carpenter, Botanist, Culinarian, Fisher }, order);
    }

    [Fact]
    public void Outside_the_three_cities_the_trip_goes_in_the_fixed_order()
    {
        var order = GuildUnlockPlan.Order(new[] { Fisher, Carpenter, Miner }, null);
        Assert.Equal(new[] { Carpenter, Fisher, Miner }, order);
    }

    [Theory]
    [InlineData(132u, GuildCity.Gridania)]
    [InlineData(133u, GuildCity.Gridania)]
    [InlineData(128u, GuildCity.LimsaLominsa)]
    [InlineData(129u, GuildCity.LimsaLominsa)]
    [InlineData(130u, GuildCity.Uldah)]
    [InlineData(131u, GuildCity.Uldah)]
    public void The_city_is_told_by_its_zones(uint territory, GuildCity city)
        => Assert.Equal(city, GuildUnlockPlan.CityOf(territory));

    [Fact]
    public void A_zone_outside_the_cities_is_none_of_them()
        => Assert.Null(GuildUnlockPlan.CityOf(155));

    [Fact]
    public void Only_a_question_from_the_quests_own_texts_is_answered()
    {
        var prompts = new[] { "Join the Carpenters' Guild?", "Take on the job?" };
        Assert.True(GuildUnlockPlan.OwnPrompt(prompts, "  join the carpenters' guild?"));
        Assert.False(GuildUnlockPlan.OwnPrompt(prompts, "Teleport to Ul'dah?"));
        Assert.False(GuildUnlockPlan.OwnPrompt(prompts, ""));
    }

    /// <summary>The guild quests write their Yes/No question under several key shapes (game data, all 22 quests).</summary>
    [Theory]
    [InlineData("TEXT_CLSGLD001_00187_Q1_000_1", "Join the Goldsmiths' Guild?")]
    [InlineData("TEXT_CLSGLD011_00608_A1_000_1", "Have you aspirations to become a goldsmith?")]
    [InlineData("TEXT_CLSALC001_00190_Q1_1", "Do you wish to join the Alchemists' Guild?")]
    [InlineData("TEXT_CLSWVR011_00534_SYSTEM_Q0", "Are you prepared to suffer?")]
    [InlineData("TEXT_CLSFSH011_01107_Q1_000_001", "Are you prepared to fish like you've never fished before?")]
    public void A_guild_quests_question_is_found_whatever_its_key(string key, string question)
    {
        var lines = new Dictionary<string, string>
        {
            [key] = question,
            ["TEXT_CLSGLD011_00608_SERENDIPITY_000_7"] = "Do you perchance have aspirations to become a goldsmith?",
            ["TEXT_CLSGLD011_00608_SEQ_00"] = "Jemime would have you reaffirm your desire to join the Goldsmiths' Guild.",
        };
        var questions = GuildUnlockPlan.Questions(lines);
        Assert.True(GuildUnlockPlan.OwnPrompt(questions, question));
        Assert.False(GuildUnlockPlan.OwnPrompt(questions, "Do you perchance have aspirations to become a goldsmith?"));
    }

    [Fact]
    public void After_a_class_left_to_the_player_the_trip_waits_for_its_open_question()
    {
        Assert.Equal(LeftClass.GoOn, GuildUnlockPlan.AfterLeaving(open: false, TimeSpan.Zero));
        Assert.Equal(LeftClass.Wait, GuildUnlockPlan.AfterLeaving(open: true, TimeSpan.Zero));
        Assert.Equal(LeftClass.Wait, GuildUnlockPlan.AfterLeaving(open: true, TimeSpan.FromSeconds(119)));
        Assert.Equal(LeftClass.GoOn, GuildUnlockPlan.AfterLeaving(open: false, TimeSpan.FromSeconds(119)));
        Assert.Equal(LeftClass.Stop, GuildUnlockPlan.AfterLeaving(open: true, TimeSpan.FromMinutes(2)));
    }
}
