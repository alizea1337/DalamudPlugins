using System;
using System.Collections.Generic;
using System.IO;
using Provenance.Core.Logic.Quests;
using Xunit;

namespace Provenance.Tests;

/// <summary>The day's book of /say and emotes: one per character, kept in a file across a reload, never in a run's way.</summary>
public sealed class PublicAttemptStoreTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 21, 18, 0, 0, DateTimeKind.Utc);
    private const string Say = "68000:Say:0:1:00000000";
    private readonly string folder = Path.Combine(Path.GetTempPath(), "prov-public-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
    }

    private string FileOf(ulong character) => Path.Combine(folder, $"{character}.json");

    [Fact]
    public void One_characters_say_isnt_counted_against_another()
    {
        PublicAttemptStore.For(1, folder).Note(Say, Now);
        Assert.Null(PublicAttemptStore.For(2, folder).Get(Say, Now));
        // The first one's still stands, for a new stepper too.
        Assert.Equal(1, PublicAttemptStore.For(1, folder).Get(Say, Now)!.Count);
    }

    [Fact]
    public void What_was_sent_today_is_still_known_after_a_reload()
    {
        var before = PublicAttemptStore.Load(FileOf(1));
        before.Note(Say, Now);
        before.Note(Say, Now.AddMinutes(1));

        var after = PublicAttemptStore.Load(FileOf(1));
        var kept = after.Get(Say, Now.AddMinutes(5));
        Assert.Equal((2, Now.AddMinutes(1)), (kept!.Count, kept.Last));
        Assert.Equal(3, after.Note(Say, Now.AddMinutes(6)).Count);
    }

    [Fact]
    public void A_file_from_an_earlier_game_day_is_forgotten()
    {
        PublicAttemptStore.Load(FileOf(1)).Note(Say, Now);
        // The daily reset is at 15:00 UTC.
        Assert.NotNull(PublicAttemptStore.Load(FileOf(1)).Get(Say, Now.AddHours(20)));
        Assert.Null(PublicAttemptStore.Load(FileOf(1)).Get(Say, Now.AddHours(21)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"v\":1}")]
    [InlineData("{\"v\":1,\"day\":\"yesterday\",\"sent\":{}}")]
    [InlineData("{\"v\":1,\"day\":\"2026-12-21T00:00:00Z\",\"sent\":{\"68000:Say:0:1:00000000\":null}}")]
    [InlineData("{\"v\":99,\"day\":\"2026-12-21T00:00:00Z\",\"sent\":{}}")]
    public void A_file_that_cant_be_used_starts_a_fresh_day(string content)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(FileOf(1), content);
        var book = PublicAttemptStore.Load(FileOf(1));
        Assert.Null(book.Get(Say, Now));
        Assert.Equal(1, book.Note(Say, Now).Count);
        Assert.Equal(1, book.Get(Say, Now)!.Count);
    }

    [Fact]
    public void A_book_that_cant_be_saved_still_counts_and_says_so()
    {
        // A file stands where the folder should be, so nothing can be written under it.
        Directory.CreateDirectory(folder);
        var inTheWay = Path.Combine(folder, "taken");
        File.WriteAllText(inTheWay, "");
        var said = new List<string>();
        var book = PublicAttemptStore.Load(Path.Combine(inTheWay, "1.json"), said.Add);
        Assert.Equal(1, book.Note(Say, Now).Count);
        Assert.Equal(1, book.Get(Say, Now)!.Count);
        Assert.Contains("couldn't be saved", Assert.Single(said));
        Assert.DoesNotContain(folder, said[0]);
    }

    [Fact]
    public void Nobody_logged_in_leaves_no_file()
    {
        Assert.Equal(1, PublicAttemptStore.For(0, folder).Note(Say, Now).Count);
        Assert.Equal(1, PublicAttemptStore.For(0, folder).Get(Say, Now)!.Count);
        Assert.False(File.Exists(FileOf(0)));
    }
}
