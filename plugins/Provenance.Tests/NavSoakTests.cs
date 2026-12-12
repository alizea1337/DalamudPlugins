using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

public class NavSoakTests
{
    private static SoakRun Ok(int n, double seconds, params string[] causes) => new(n, true, seconds, causes, 0.5f, n * 10, null);
    private static SoakRun Bad(int n, double seconds, params string[] causes) => new(n, false, seconds, causes, null, n * 10, "why");

    [Fact]
    public void No_runs_say_so()
    {
        var s = SoakSummary.Of(System.Array.Empty<SoakRun>());
        Assert.Equal(0, s.Total);
        Assert.Null(s.Median);
        Assert.Null(s.P90);
        Assert.Equal("Soak: no runs finished.", s.Line);
    }

    [Fact]
    public void All_success()
    {
        var s = SoakSummary.Of(new[] { Ok(1, 10), Ok(2, 20), Ok(3, 30) });
        Assert.Equal(3, s.Succeeded);
        Assert.Equal(20, s.Median);
        Assert.Equal(30, s.P90);
        Assert.Empty(s.Causes);
        Assert.Equal("Soak: 3 of 3 ok (100%), median 20.0 s, p90 30.0 s.", s.Line);
    }

    [Fact]
    public void One_run()
    {
        var s = SoakSummary.Of(new[] { Ok(1, 12.34) });
        Assert.Equal(12.34, s.Median);
        Assert.Equal(12.34, s.P90);
    }

    [Fact]
    public void Even_count_median_is_the_middle_pair_and_times_ignore_failures()
    {
        var s = SoakSummary.Of(new[] { Ok(1, 10), Ok(2, 20), Ok(3, 30), Ok(4, 40), Bad(5, 999, "timed out") });
        Assert.Equal(25, s.Median);
        Assert.Equal(40, s.P90);
        Assert.Equal(4, s.Succeeded);
        Assert.Equal(5, s.Total);
    }

    [Fact]
    public void Mixed_counts_causes_most_first_ties_by_name()
    {
        var s = SoakSummary.Of(new[]
        {
            Bad(1, 5, "no headway"), Bad(2, 5, "timed out"), Bad(3, 5, "no headway", "stepped aside first"),
            Ok(4, 9, "stepped aside (recovered)"), Bad(5, 5, "landing refused"),
        });
        Assert.Equal(new[] { ("no headway", 2), ("landing refused", 1), ("stepped aside (recovered)", 1), ("stepped aside first", 1), ("timed out", 1) },
            s.Causes.Select(c => (c.Cause, c.Count)).ToArray());
        Assert.Equal("Soak: 1 of 5 ok (20%), median 9.0 s, p90 9.0 s; causes: no headway x2, landing refused x1, stepped aside (recovered) x1, stepped aside first x1, timed out x1.", s.Line);
    }

    [Fact]
    public void All_failed_has_no_times()
    {
        var s = SoakSummary.Of(new[] { Bad(1, 5, "timed out") });
        Assert.Null(s.Median);
        Assert.Equal("Soak: 0 of 1 ok (0%); causes: timed out x1.", s.Line);
    }

    [Fact]
    public void Run_lines()
    {
        Assert.Equal("run 3/10: ok in 14.2 s, 0.5 yalms off, seed 30", SoakSummary.RunLine(Ok(3, 14.2), 10));
        Assert.Equal("run 4/10: FAILED after 30.0 s (no headway, timed out), seed 40: why", SoakSummary.RunLine(Bad(4, 30, "no headway", "timed out"), 10));
        Assert.Equal("run 1/2: ok in 3.0 s, seed 10", SoakSummary.RunLine(new SoakRun(1, true, 3, System.Array.Empty<string>(), null, 10, null), 2));
    }

    [Fact]
    public void Causes_of_an_end()
    {
        Assert.Empty(SoakCauses.Of(new NavEnd(true, null)));
        Assert.Equal(new[] { "stepped aside (recovered)" }, SoakCauses.Of(new NavEnd(true, null, 0, 1)));
        Assert.Equal(new[] { "no headway", "stepped aside first" }, SoakCauses.Of(new NavEnd(false, new NavFailure("x", NoHeadway: true, SteppedAside: true))));
        Assert.Equal(new[] { "landing refused" }, SoakCauses.Of(new NavEnd(false, new NavFailure("x", LandingRefused: true))));
        Assert.Equal(new[] { "take-off refused" }, SoakCauses.Of(new NavEnd(false, new NavFailure("x", TakeOffRefused: true))));
        Assert.Equal(new[] { "no way on the map" }, SoakCauses.Of(new NavEnd(false, new NavFailure("x", MapAnswer: true))));
        Assert.Equal(new[] { "map not ready" }, SoakCauses.Of(new NavEnd(false, new NavFailure("x", Retryable: true))));
        Assert.Equal(new[] { "other" }, SoakCauses.Of(new NavEnd(false, new NavFailure("x"))));
    }

    [Fact]
    public void Arguments_two_points()
    {
        var (a, error) = SoakArgs.Parse("5 1 2 3 4.5 -6 7.25".Split(' '));
        Assert.Null(error);
        Assert.Equal(5, a!.Runs);
        Assert.Equal(new Vector3(1, 2, 3), a.From);
        Assert.Equal(new Vector3(4.5f, -6, 7.25f), a.To);
        Assert.False(a.KeepGoing);
    }

    [Fact]
    public void Arguments_here_and_keep_going_anywhere()
    {
        var (a, error) = SoakArgs.Parse("--keep-going 3 here 1 2 3".Split(' '));
        Assert.Null(error);
        Assert.Null(a!.From);
        Assert.Equal(new Vector3(1, 2, 3), a.To);
        Assert.True(a.KeepGoing);
    }

    [Fact]
    public void Arguments_cap_the_count()
    {
        var (a, _) = SoakArgs.Parse("500 here 1 2 3".Split(' '));
        Assert.Equal(SoakArgs.MaxRuns, a!.Runs);
    }

    [Theory]
    [InlineData("")]
    [InlineData("0 here 1 2 3")]
    [InlineData("x here 1 2 3")]
    [InlineData("3 here 1 2")]
    [InlineData("3 1 2 3 4 5")]
    [InlineData("3 here 1 2 q")]
    [InlineData("3 here 1 2 3 4")]
    [InlineData("3 here 1 2 3 --nope")]
    [InlineData("3 here 1 2 NaN")]
    public void Arguments_bad_are_refused_with_the_usage(string text)
    {
        var (a, error) = SoakArgs.Parse(text.Split(' ', System.StringSplitOptions.RemoveEmptyEntries));
        Assert.Null(a);
        Assert.Contains("soak", error);
    }

    [Fact]
    public void Runs_alternate_from_the_start()
    {
        var from = new Vector3(1, 1, 1);
        var to = new Vector3(2, 2, 2);
        Assert.Equal(to, SoakArgs.Goal(1, from, to));
        Assert.Equal(from, SoakArgs.Goal(2, from, to));
        Assert.Equal(to, SoakArgs.Goal(3, from, to));
    }
}
