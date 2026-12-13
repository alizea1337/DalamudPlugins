using Provenance.Core.Logic.Character;
using Xunit;

namespace Provenance.Tests;

public sealed class BookNamesTests
{
    [Fact]
    public void Master_books_share_their_job_prefix_once_and_keep_game_order()
    {
        var split = BookNames.Split(new[]
        {
            "Master Blacksmith I", "Master Blacksmith: Glamours", "Master Blacksmith: Demimateria", "Master Blacksmith II",
        });
        Assert.Equal("Master Blacksmith", split.Prefix);
        Assert.Equal(new[] { "I", "Glamours", "Demimateria", "II" }, split.Short);
    }

    [Fact]
    public void Folklore_tomes_drop_the_dash_after_the_shared_prefix()
    {
        var split = BookNames.Split(new[] { "Tome of Botanical Folklore - Gyr Abania", "Tome of Botanical Folklore - Othard" });
        Assert.Equal("Tome of Botanical Folklore", split.Prefix);
        Assert.Equal(new[] { "Gyr Abania", "Othard" }, split.Short);
    }

    [Fact]
    public void A_name_that_is_the_whole_prefix_keeps_full_names()
    {
        var names = new[] { "Master Weaver", "Master Weaver II" };
        var split = BookNames.Split(names);
        Assert.Equal("", split.Prefix);
        Assert.Equal(names, split.Short);
    }

    [Fact]
    public void Names_with_nothing_in_common_or_a_single_name_stay_whole()
    {
        Assert.Equal("", BookNames.Split(new[] { "Alpha One", "Beta Two" }).Prefix);
        var one = BookNames.Split(new[] { "Master Alchemist I" });
        Assert.Equal("", one.Prefix);
        Assert.Equal(new[] { "Master Alchemist I" }, one.Short);
        Assert.Empty(BookNames.Split(new string[0]).Short);
    }

    [Fact]
    public void Shorten_cuts_the_prefix_from_one_name_or_keeps_it_whole()
    {
        Assert.Equal("Glamours", BookNames.Shorten("Master Blacksmith: Glamours", "Master Blacksmith"));
        Assert.Equal("Something Else", BookNames.Shorten("Something Else", "Master Blacksmith"));
        Assert.Equal("Master Blacksmith I", BookNames.Shorten("Master Blacksmith I", ""));
    }
}
