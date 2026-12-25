using System.Collections.Generic;
using System.Linq;
using Provenance.Modules.Logbook.Logic;
using Xunit;

namespace Provenance.Tests;

public sealed class LogNeedsTests
{
    private const uint Hide = 70, Dye = 71;

    private static LogEntry Entry(uint id) => new(id, 1000 + id, 9, 1, "Entry " + id);

    [Fact]
    public void TheListAddsUpWhatEveryEntryNeedsAndPutsWhatHoldsBackTheMostFirst()
    {
        var scan = new LogNeedScan([Entry(1), Entry(2), Entry(3), Entry(4)], e => e.Id switch
        {
            1 => [new(Dye, 1, 0, "Bought with tomestones")],
            2 => [new(Hide, 2, 0, "Only dropped in a duty")],
            3 => [new(Hide, 3, 0, "Only dropped in a duty")],
            _ => null, // above the character's level: nothing to get for it yet
        });
        IReadOnlyList<LogNeed>? list = null;
        for (var i = 0; i < 4; i++) Assert.Null(scan.Step());
        list = scan.Step();
        Assert.Equal([new LogNeed(Hide, 5, 2, "Only dropped in a duty"), new LogNeed(Dye, 1, 1, "Bought with tomestones")], list!);
    }

    [Theory]
    [InlineData(0, 5)]
    [InlineData(3, 2)]
    [InlineData(5, 0)]
    [InlineData(9, 0)]
    public void WhatIsAtHandIsTakenOff(int held, int left) => Assert.Equal(left, new LogNeed(Hide, 5, 2, "").Short(held));
}
