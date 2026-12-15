using System.Collections.Generic;
using Provenance.Core.Logic.Diagnostics;
using Xunit;

namespace Provenance.Tests;

public sealed class ProbeSnapshotTests
{
    [Fact]
    public void The_first_snapshot_lists_every_value()
    {
        var lines = ProbeSnapshot.Changes(null, new Dictionary<string, string> { ["allowances"] = "23", ["leve 1477"] = "seq 1" });

        Assert.Equal(["allowances = 23", "leve 1477 = seq 1"], lines);
    }

    [Fact]
    public void Later_snapshots_list_only_what_changed_appeared_or_went()
    {
        var before = new Dictionary<string, string> { ["allowances"] = "23", ["leve 1477"] = "seq 1", ["addon Request"] = "shown" };
        var after = new Dictionary<string, string> { ["allowances"] = "22", ["leve 1477"] = "seq 1", ["leve 918"] = "seq 0" };

        var lines = ProbeSnapshot.Changes(before, after);

        Assert.Equal(["allowances 23 -> 22", "leve 918 = seq 0", "addon Request gone (was shown)"], lines);
    }

    [Fact]
    public void An_unchanged_snapshot_lists_nothing()
    {
        var same = new Dictionary<string, string> { ["allowances"] = "23" };

        Assert.Empty(ProbeSnapshot.Changes(same, new Dictionary<string, string>(same)));
    }
}

public sealed class ProbeLogTests
{
    private static readonly System.TimeSpan Window = System.TimeSpan.FromSeconds(30);
    private static System.TimeSpan At(double seconds) => System.TimeSpan.FromSeconds(seconds);

    private static string? WindowOf(string key)
        => key.StartsWith("window ", System.StringComparison.Ordinal) && key.IndexOf(" value ", System.StringComparison.Ordinal) is > 0 and var at ? key[..at] : null;

    [Fact]
    public void A_closed_window_is_one_line_not_one_per_value()
    {
        var log = new ProbeLog(40, Window, WindowOf);
        log.Next(new Dictionary<string, string> { ["allowances"] = "23", ["window Request"] = "shown", ["window Request value 0"] = "3", ["window Request value 1"] = "\"Coffee Biscuit\"" }, At(0));

        var lines = log.Next(new Dictionary<string, string> { ["allowances"] = "22" }, At(1));

        Assert.Equal(["allowances 23 -> 22", "window Request gone (was shown)"], lines);
    }

    [Fact]
    public void A_value_that_changes_fast_is_muted_until_still_and_its_neighbours_still_log()
    {
        var log = new ProbeLog(3, Window, WindowOf);
        Dictionary<string, string> Reading(string seq, string bags) => new() { ["leve 1477"] = seq, ["leve 1477 slot 0 item 5"] = bags };
        log.Next(Reading("1", "bags 0"), At(0));

        Assert.Equal(["leve 1477 1 -> 2"], log.Next(Reading("2", "bags 0"), At(1)));
        Assert.Equal(["leve 1477 2 -> 3"], log.Next(Reading("3", "bags 0"), At(2)));
        Assert.Equal(["leve 1477 changes all the time: not logged until it is still for 30 s"], log.Next(Reading("4", "bags 0"), At(3)));
        Assert.Equal(["leve 1477 slot 0 item 5 bags 0 -> bags 1"], log.Next(Reading("5", "bags 1"), At(4)));
        Assert.Empty(log.Next(Reading("5", "bags 1"), At(20)));
        Assert.Equal(["leve 1477 is still again: 5"], log.Next(Reading("5", "bags 1"), At(40)));
    }

    [Fact]
    public void A_slow_value_is_never_muted_however_often_it_changes()
    {
        var log = new ProbeLog(40, Window, WindowOf);
        log.Next(new Dictionary<string, string> { ["allowances"] = "100" }, At(0));

        for (var i = 1; i <= 41; i++)
            Assert.Equal([$"allowances {101 - i} -> {100 - i}"], log.Next(new Dictionary<string, string> { ["allowances"] = $"{100 - i}" }, At(i * 60)));
    }

    [Fact]
    public void A_muted_window_header_still_closes_as_one_line()
    {
        var log = new ProbeLog(2, Window, WindowOf);
        Dictionary<string, string> Open(int n) => new() { ["window GuildLeve"] = $"shown, {n} values", ["window GuildLeve value 0"] = "1", ["window GuildLeve value 1"] = "2" };
        log.Next(Open(1), At(0));
        log.Next(Open(2), At(1));
        log.Next(Open(3), At(2));

        Assert.Equal(["window GuildLeve gone (was shown, 3 values)"], log.Next(new Dictionary<string, string>(), At(3)));
    }
}
