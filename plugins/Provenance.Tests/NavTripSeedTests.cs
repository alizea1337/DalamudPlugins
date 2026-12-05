using System.Linq;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// A trip's seed hands out one stream of draws per kind of variation: the same seed always gives the same draws, each kind
/// has its own, and drawing from one kind (or adding a new kind) never shifts another, so a logged seed replays.
/// </summary>
public class NavTripSeedTests
{
    private static double[] Draws(TripRandom stream, int count = 8) => Enumerable.Range(0, count).Select(_ => stream.NextDouble()).ToArray();

    [Fact]
    public void TheSameSeedGivesTheSameDrawsForEachKind()
    {
        var a = new TripVariation(424242);
        var b = new TripVariation(424242);
        Assert.Equal(Draws(a.Stream(TripStream.Bows)), Draws(b.Stream(TripStream.Bows)));
        Assert.Equal(Draws(a.Stream(TripStream.EndSpot)), Draws(b.Stream(TripStream.EndSpot)));
    }

    [Fact]
    public void EachKindOfVariationDrawsItsOwnValues()
    {
        var trip = new TripVariation(7);
        var kinds = new[] { TripStream.Draw, TripStream.WallOffsets, TripStream.Bows, TripStream.CruiseHeight, TripStream.Landing, TripStream.EndSpot, TripStream.GroundRun };
        var firsts = kinds.Select(k => trip.Stream(k).NextDouble()).ToArray();
        Assert.Equal(kinds.Length, firsts.Distinct().Count());
    }

    [Fact]
    public void DrawingFromOneKindOrAddingAKindNeverShiftsAnother()
    {
        var alone = Draws(new TripVariation(99).Stream(TripStream.Landing));

        var trip = new TripVariation(99);
        Draws(trip.Stream(TripStream.Draw), 50);
        Draws(trip.Stream(TripStream.WallOffsets), 13);
        // A kind of variation a later version adds.
        Draws(trip.Stream((TripStream)1000), 21);
        Assert.Equal(alone, Draws(trip.Stream(TripStream.Landing)));
    }

    [Fact]
    public void AnotherSeedGivesOtherDraws()
        => Assert.NotEqual(Draws(new TripVariation(1).Stream(TripStream.Bows)), Draws(new TripVariation(2).Stream(TripStream.Bows)));

    [Fact]
    public void DrawsStayInsideTheirRanges()
    {
        var stream = new TripVariation(-5).Stream(TripStream.WallOffsets);
        for (var i = 0; i < 2000; i++)
        {
            Assert.InRange(stream.NextDouble(), 0.0, 0.9999999999);
            Assert.InRange(stream.Between(0.8f, 2f), 0.8f, 2f);
            Assert.InRange(stream.Next(3), 0, 2);
        }
    }

    [Fact]
    public void ALoggedSeedKeepsGivingTheDrawsItGaveWhenItWasLogged()
    {
        // Pinned once: a seed in an old bug report must replay with a newer build. Never change these to make a test pass.
        var stream = new TripVariation(123456789).Stream(TripStream.Draw);
        Assert.Equal(PinnedDraws, Draws(stream, 3).Select(d => d.ToString("R", System.Globalization.CultureInfo.InvariantCulture)).ToArray());
    }

    private static readonly string[] PinnedDraws = { "0.12672717934564326", "0.28114488261474024", "0.7556159386738942" };
}
