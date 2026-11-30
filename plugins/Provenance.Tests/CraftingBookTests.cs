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
}
