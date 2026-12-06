using System.Linq;
using Provenance.Core.Logic.Updates;
using Xunit;

namespace Provenance.Tests;

public class UpdateNoticesTests
{
    // ---- versions

    [Theory]
    [InlineData("0.35.0", "0.34.1", 1)]
    [InlineData("0.35.0", "0.35.0.0", 0)]
    [InlineData("0.9.0", "0.10.0", -1)]
    [InlineData("1.0", "0.99.9", 1)]
    [InlineData("v0.36.0", "0.35.0", 1)]
    public void Versions_compare_by_their_numbers(string a, string b, int sign)
    {
        Assert.True(Releases.TryParse(a, out var va));
        Assert.True(Releases.TryParse(b, out var vb));
        Assert.Equal(sign, System.Math.Sign(va.CompareTo(vb)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("soon")]
    [InlineData("0.x.1")]
    public void Text_that_is_no_version_is_refused(string? text) => Assert.False(Releases.TryParse(text, out _));

    [Fact]
    public void A_version_is_shown_with_three_numbers() => Assert.Equal("0.35.0", Releases.Display("0.35.0.0"));

    // ---- after an update

    [Fact]
    public void The_very_first_install_only_remembers_the_version()
    {
        var notice = UpdateRules.AfterLoad("0.36.0", lastSeen: null, firstInstall: true, devBuild: false);
        Assert.False(notice.Announce);
        Assert.Equal("0.36.0", notice.Remember);
    }

    [Fact]
    public void An_update_is_announced_once_per_version()
    {
        var first = UpdateRules.AfterLoad("0.36.0", "0.35.0", firstInstall: false, devBuild: false);
        Assert.True(first.Announce);
        Assert.Equal("0.36.0", first.Remember);

        var again = UpdateRules.AfterLoad("0.36.0", first.Remember, firstInstall: false, devBuild: false);
        Assert.False(again.Announce);
    }

    [Fact]
    public void A_player_from_before_the_notices_hears_about_the_update()
    {
        // Settings saved by a version that didn't remember versions yet: not a first install.
        var notice = UpdateRules.AfterLoad("0.36.0", lastSeen: null, firstInstall: false, devBuild: false);
        Assert.True(notice.Announce);
        Assert.Equal("0.36.0", notice.Remember);
    }

    [Fact]
    public void Going_back_to_an_older_version_is_not_announced()
    {
        var notice = UpdateRules.AfterLoad("0.35.0", "0.36.0", firstInstall: false, devBuild: false);
        Assert.False(notice.Announce);
        Assert.Equal("0.35.0", notice.Remember);
    }

    [Fact]
    public void A_dev_build_neither_announces_nor_changes_what_was_seen()
    {
        var notice = UpdateRules.AfterLoad("0.36.0", "0.34.0", firstInstall: false, devBuild: true);
        Assert.False(notice.Announce);
        Assert.Equal("0.34.0", notice.Remember);
    }

    // ---- a newer version in the feed

    [Fact]
    public void A_newer_version_in_the_feed_is_announced_once()
    {
        Assert.True(UpdateRules.AnnounceAvailable("0.35.0", "0.36.0.0", lastAnnounced: null));
        Assert.False(UpdateRules.AnnounceAvailable("0.35.0", "0.36.0.0", lastAnnounced: "0.36.0"));
        // The next one is new again.
        Assert.True(UpdateRules.AnnounceAvailable("0.35.0", "0.37.0.0", lastAnnounced: "0.36.0"));
    }

    [Theory]
    [InlineData("0.35.0.0")]
    [InlineData("0.34.1.0")]
    [InlineData("garbage")]
    public void The_installed_version_or_an_older_one_is_never_announced(string feed)
        => Assert.False(UpdateRules.AnnounceAvailable("0.35.0", feed, lastAnnounced: null));

    // ---- the changelog

    private const string Changelog =
        "# Changelog\r\n\r\n## 0.35.0\r\n\r\n**Quicker trips**\r\n\r\n- **Routes.** Vary.\r\n- Sprint.\r\n\r\n" +
        "## 0.34.1\r\n\r\n**Bug reports**\r\n\r\n- Takes off.\r\n";

    [Fact]
    public void A_version_s_entry_runs_from_its_heading_to_the_next()
    {
        Assert.Equal("**Quicker trips**\n\n- **Routes.** Vary.\n- Sprint.", ChangelogText.Entry(Changelog, "0.35.0.0"));
        Assert.Equal("**Bug reports**\n\n- Takes off.", ChangelogText.Entry(Changelog, "0.34.1"));
    }

    [Fact]
    public void A_version_the_changelog_lacks_has_no_entry()
    {
        Assert.Null(ChangelogText.Entry(Changelog, "0.36.0"));
        Assert.Null(ChangelogText.Entry(Changelog, "0.3"));
    }

    // ---- the feed (repo.json)

    private const string Feed = """
        [
          { "InternalName": "Keystroke", "AssemblyVersion": "1.1.0.0", "Changelog": "Keys." },
          { "InternalName": "Provenance", "AssemblyVersion": "0.36.0.0", "Changelog": "**New**\n\n- Things.\r\n" }
        ]
        """;

    [Fact]
    public void The_feed_gives_the_plugin_s_version_and_notes()
    {
        var entry = FeedEntry.Read(Feed, "Provenance");
        Assert.NotNull(entry);
        Assert.Equal("0.36.0.0", entry!.Version);
        Assert.Equal("**New**\n\n- Things.", entry.Changelog);
    }

    [Theory]
    [InlineData("""[ { "InternalName": "Keystroke", "AssemblyVersion": "1.1.0.0" } ]""")]
    [InlineData("""{ "not": "a list" }""")]
    [InlineData("<html>rate limited</html>")]
    [InlineData("")]
    public void A_feed_without_the_plugin_gives_nothing(string json) => Assert.Null(FeedEntry.Read(json, "Provenance"));

    // ---- reading the notes

    [Fact]
    public void Notes_become_headings_paragraphs_and_bullets()
    {
        var blocks = Markdown.Parse("### Fixes\n\n**Quicker trips**\nfor everyone\n\n- **Routes.** Vary *a lot*.\n  Really.\n* `/prov nav` too");
        Assert.Equal(new[] { BlockKind.Heading, BlockKind.Paragraph, BlockKind.Bullet, BlockKind.Bullet }, blocks.Select(b => b.Kind));
        Assert.Equal(3, blocks[0].Level);
        Assert.Equal("Fixes", Plain(blocks[0]));
        Assert.Equal("Quicker trips for everyone", Plain(blocks[1]));
        Assert.Equal("Routes. Vary a lot. Really.", Plain(blocks[2]));
        Assert.Equal("/prov nav too", Plain(blocks[3]));
    }

    [Fact]
    public void Bold_italic_and_code_are_drawn_strong()
    {
        var bullet = Markdown.Parse("- **Routes.** Vary *a lot* with `/prov`.")[0];
        Assert.Equal(new[] { ("Routes.", true), (" Vary ", false), ("a lot", true), (" with ", false), ("/prov", true), (".", false) },
            bullet.Spans.Select(s => (s.Text, s.Strong)));
    }

    [Fact]
    public void A_lone_star_stays_as_written()
        => Assert.Equal("2 * 3 = 6", Plain(Markdown.Parse("2 * 3 = 6")[0]));

    private static string Plain(MarkdownBlock b) => string.Concat(b.Spans.Select(s => s.Text));
}
