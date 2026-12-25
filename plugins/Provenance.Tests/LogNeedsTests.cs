using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Planning;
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

    [Fact]
    public void ABookIsReadOnceHoweverManyEntriesNeedIt()
    {
        var scan = new LogNeedScan([Entry(1), Entry(2)], _ => [new(Dye, 1, 0, "Not learned", Once: true)]);
        Assert.Null(scan.Step());
        Assert.Null(scan.Step());
        Assert.Equal([new LogNeed(Dye, 1, 2, "Not learned", Once: true)], scan.Step()!);
    }

    [Fact]
    public void WhatGoesIntoAPartAlreadyMadeIsNotAskedFor()
    {
        // A robe from one cloth, and the cloth from two hides.
        const uint cloth = 81;
        static Plan With(IReadOnlyDictionary<uint, int> held) => held.GetValueOrDefault(cloth) > 0 ? Plan.Empty
            : new Plan(new() { [Hide] = new PlanLine { ItemId = Hide, Supply = Supply.Manual, Needed = 2 } }, [], []);
        Assert.Equal(Hide, Assert.Single(LogNeed.Of(With, new Dictionary<uint, int>(), "")).ItemId);
        Assert.Empty(LogNeed.Of(With, new Dictionary<uint, int> { [cloth] = 1 }, ""));
        // Copies of the item itself don't drop it here: they are shared by all entries and taken off once, later.
        Assert.Equal(2, Assert.Single(LogNeed.Of(With, new Dictionary<uint, int> { [Hide] = 5 }, "")).Amount);
    }

    [Fact]
    public void AFinishedPartCoversOneEntryNotEveryOne()
    {
        // Three robes, each from one cloth of two hides, and a single cloth made so far.
        const uint cloth = 81;
        static Plan With(IReadOnlyDictionary<uint, int> held)
        {
            var part = new PlanLine { ItemId = cloth, Supply = Supply.Craft, Needed = 1, FromStock = held.GetValueOrDefault(cloth) > 0 ? 1 : 0 };
            return new Plan(part.FromStock > 0 ? new() { [cloth] = part }
                : new() { [cloth] = part, [Hide] = new PlanLine { ItemId = Hide, Supply = Supply.Manual, Needed = 2 } }, [], []);
        }
        var left = new Dictionary<uint, int> { [cloth] = 1 };
        var scan = new LogNeedScan([Entry(1), Entry(2), Entry(3)], _ => LogNeed.Of(With, left, "drop", (id, n) => left[id] -= n));
        for (var i = 0; i < 3; i++) Assert.Null(scan.Step());
        Assert.Equal([new LogNeed(Hide, 4, 2, "drop")], scan.Step()!);
    }

    [Theory]
    [InlineData(0, 5)]
    [InlineData(3, 2)]
    [InlineData(5, 0)]
    [InlineData(9, 0)]
    public void WhatIsAtHandIsTakenOff(int held, int left) => Assert.Equal(left, new LogNeed(Hide, 5, 2, "").Short(held));
}
