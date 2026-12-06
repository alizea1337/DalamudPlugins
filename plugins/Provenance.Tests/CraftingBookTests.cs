using System.Linq;
using Provenance.Modules.Logbook.Logic;
using Xunit;

namespace Provenance.Tests;

public sealed class CraftingBookTests
{
    [Fact]
    public void The_log_counts_real_recipe_rows_once_and_keeps_each_jobs_bronze_ingot()
    {
        var smith = new LogEntry(1, 5056, 9, 1, "Bronze Ingot");
        var armourer = smith with { Id = 170, JobId = 10 };
        var book = new CraftingBook([
            smith, armourer, smith, smith with { Id = 0 }, smith with { Id = 30_000 },
            new(30_241, 8373, 10, 50, "Heavy Wolfram Helm")
        ]);

        Assert.Equal(new[] { 1u, 170u }, book.Entries.Select(e => e.Id));
    }

    [Fact]
    public void Housing_results_are_left_out_of_the_log_and_everything_else_stays()
    {
        const uint window = 6_301, awning = 6_401, bracelet = 9_001;
        var book = new CraftingBook([
            new(101, window, 8, 50, "Glade Classical Window"),
            new(102, awning, 8, 50, "Oasis Wooden Awning"),
            new(103, bracelet, 8, 50, "Ginseng Bracelet"),
        ], new[] { window, awning }.ToHashSet());

        Assert.Equal(["Ginseng Bracelet"], book.Entries.Select(e => e.Name));
    }

    // The values are the game's own: Item.FilterGroup and the market board section (ItemSearchCategory.Category)
    // of a real item of each kind.
    [Theory]
    [InlineData(14, 4, true)]   // Glade Chair and Glade Classical Window: furnishings and exterior parts
    [InlineData(14, 0, true)]   // a furnishing that can't be sold on the market board
    [InlineData(22, 4, true)]   // Fish Meal, a gardening fertiliser
    [InlineData(25, 4, true)]   // Grade 1 Wheel of Swiftness, for a company's wheel stand
    [InlineData(4, 2, false)]   // Ginseng Bracelet
    [InlineData(12, 3, false)]  // Bronze Ingot, a material
    [InlineData(15, 3, false)]  // a dye
    [InlineData(16, 3, false)]  // Magic Broom, a minion
    [InlineData(32, 3, false)]  // an orchestrion roll
    [InlineData(1, 1, false)]   // Bronze Saw, a tool
    public void Housing_is_what_the_game_files_as_housing(byte filterGroup, byte marketSection, bool housing)
        => Assert.Equal(housing, HousingItems.Is(filterGroup, marketSection));
}
