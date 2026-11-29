using System.Linq;
using Provenance.Core.Logic.Search;
using Xunit;

namespace Provenance.Tests;

public class SettingMatcherTests
{
    private static readonly SearchEntry[] Entries =
    {
        new("Buy bait", "Buys the bait each fish needs before fishing."),
        new("High quality by default", "New items in the order start with HQ on."),
        new("Reduce motion", "Pages, the sidebar and switches change in place instead of sliding."),
    };

    private static string[] Names(string query, params SearchEntry[] entries)
        => SettingMatcher.Find(query, entries.Length > 0 ? entries : Entries).Select(h => h.Entry.Name).ToArray();

    [Fact]
    public void A_word_in_the_name_finds_the_setting_and_marks_the_word()
    {
        var hit = Assert.Single(SettingMatcher.Find("motion", Entries));
        Assert.Equal("Reduce motion", hit.Entry.Name);
        Assert.Equal(new[] { new Highlight(7, 6) }, hit.InName);
    }

    [Fact]
    public void Words_can_come_in_any_order_but_each_one_has_to_match()
    {
        Assert.Equal(new[] { "High quality by default" }, Names("default high"));
        Assert.Empty(Names("high motion"));
    }

    [Fact]
    public void A_word_only_in_the_explanation_still_finds_the_setting_and_marks_it_there()
    {
        var hit = Assert.Single(SettingMatcher.Find("sliding", Entries));
        Assert.Equal("Reduce motion", hit.Entry.Name);
        Assert.Empty(hit.InName);
        Assert.Equal(new[] { new Highlight(59, 7) }, hit.InText);
    }

    [Theory]
    [InlineData("motoin", "Reduce motion", 7, 6)] // two letters swapped
    [InlineData("qualty", "High quality by default", 5, 7)] // a letter left out
    [InlineData("hihg", "High quality by default", 0, 4)]
    [InlineData("reduse", "Reduce motion", 0, 6)] // a wrong letter
    [InlineData("qualiti def", "High quality by default", 5, 7)] // the start of a word, with a typo
    public void Small_typos_are_forgiven_and_the_whole_word_is_marked(string query, string name, int start, int length)
    {
        var hit = SettingMatcher.Find(query, Entries).First();
        Assert.Equal(name, hit.Entry.Name);
        Assert.Equal(new Highlight(start, length), hit.InName[0]);
    }

    [Theory]
    [InlineData("bat")] // too short to guess at: "bait"
    [InlineData("motorn")] // two letters off in a six-letter word
    public void Short_words_and_bigger_slips_find_nothing(string query)
        => Assert.Empty(Names(query));

    [Fact]
    public void Name_matches_rank_above_explanation_matches_and_a_page_above_a_setting()
    {
        var entries = new SearchEntry[]
        {
            new("Buy bait", "Buys the bait each fish needs before fishing."),
            new("Fish for aetherial reduction", "Many items from aetherial reduction come from a fish."),
            new("Fisher", "Takes its own missions."),
            new("Fishing", "Fish are caught from recorded places to stand.", Page: true),
        };
        Assert.Equal(new[] { "Fishing", "Fish for aetherial reduction", "Fisher", "Buy bait" }, Names("fish", entries));
    }

    [Fact]
    public void A_name_with_every_word_ranks_above_one_that_needs_its_explanation()
    {
        var entries = new SearchEntry[]
        {
            new("Drink cordials instead of waiting", "Uses a cordial to fill the GP gap."),
            new("Use fishing buffs", "Patience and Chum, when the catch needs them and there's GP."),
            new("Drink cordials for GP", "Uses a cordial when a buff the catch needs is short of GP."),
        };
        Assert.Equal(new[] { "Drink cordials for GP", "Drink cordials instead of waiting" }, Names("cordials gp", entries));
    }

    [Fact]
    public void An_explanation_is_cut_to_start_a_few_words_before_its_first_match()
    {
        const string text = "Buys the bait each fish needs before fishing.";
        var (cut, marks) = SettingMatcher.Snippet(text, new[] { new Highlight(37, 7) }, lead: 12);
        Assert.Equal("…before fishing.", cut);
        Assert.Equal(new[] { new Highlight(8, 7) }, marks);

        // A match near the start: the explanation as it is.
        var (whole, same) = SettingMatcher.Snippet(text, new[] { new Highlight(9, 4) }, lead: 12);
        Assert.Equal(text, whole);
        Assert.Equal(new[] { new Highlight(9, 4) }, same);
    }

    [Fact]
    public void Equal_matches_keep_the_order_of_the_pages_and_at_most_eight_come_back()
    {
        var entries = Enumerable.Range(1, 12).Select(i => new SearchEntry($"Stop {i}")).ToArray();
        Assert.Equal(Enumerable.Range(1, 8).Select(i => $"Stop {i}"), Names("stop", entries));
    }
}

public class SearchGlowTests
{
    [Fact]
    public void The_glow_pulses_twice_then_is_gone_after_a_second_and_a_half()
    {
        Assert.Equal(1f, SearchGlow.Strength(SearchGlow.FirstPeak, reduceMotion: false), 3);
        var dip = SearchGlow.Strength((SearchGlow.FirstPeak + SearchGlow.SecondPeak) / 2, false);
        var second = SearchGlow.Strength(SearchGlow.SecondPeak, false);
        Assert.True(dip < 0.5f && second > 0.8f, $"dip {dip}, second peak {second}");
        Assert.True(SearchGlow.Strength(1.2, false) < second);
        Assert.Equal(0f, SearchGlow.Strength(SearchGlow.Seconds, false));
        Assert.Equal(0f, SearchGlow.Strength(5, false));
        Assert.Equal(1.5, SearchGlow.Seconds);
    }

    [Fact]
    public void With_reduce_motion_it_only_fades_out()
    {
        var last = 2f;
        for (var t = 0.1; t < SearchGlow.Seconds + 0.05; t += 0.1)
        {
            var now = SearchGlow.Strength(t, reduceMotion: true);
            Assert.True(now <= last, $"brighter again at {t}");
            last = now;
        }
        Assert.Equal(0f, last, 3);
    }
}
