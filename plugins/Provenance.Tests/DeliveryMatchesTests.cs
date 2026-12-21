using Provenance.Modules.Deliveries.Logic;
using Xunit;

namespace Provenance.Tests;

public sealed class DeliveryMatchesTests
{
    private const uint Client = 5;

    [Fact]
    public void AWindowIsComparedOnceForACharacterWeekAndLevel()
    {
        var matches = new DeliveryMatches();
        Assert.Null(matches.For(Client, 123, 40, 3));
        Assert.True(matches.Due(Client, 123, 40, 3));
        matches.Note(Client, 123, 40, 3, true);
        Assert.False(matches.Due(Client, 123, 40, 3));
        Assert.True(matches.For(Client, 123, 40, 3));
    }

    [Fact]
    public void AnotherCharacterOrWeekIsComparedAfresh()
    {
        var matches = new DeliveryMatches();
        matches.Note(Client, 123, 40, 3, true);
        Assert.Null(matches.For(Client, 124, 40, 3));
        Assert.Null(matches.For(Client, 123, 41, 3));
        Assert.True(matches.Due(Client, 124, 40, 3));
        matches.Note(Client, 124, 40, 3, false);
        Assert.False(matches.For(Client, 124, 40, 3));
    }

    [Fact]
    public void NothingIsComparedWhileTheCharacterIsUnknown()
        => Assert.False(new DeliveryMatches().Due(Client, 0, 40, 3));

    [Fact]
    public void ALevelUpIsComparedInTheNextWindowNotTheOneStillOpen()
    {
        var matches = new DeliveryMatches();
        Assert.True(matches.Due(Client, 123, 40, 3));
        matches.Note(Client, 123, 40, 3, true);
        // The level went up with the window open: it can still show the old requests.
        Assert.False(matches.Due(Client, 123, 40, 4));
        Assert.Null(matches.For(Client, 123, 40, 4));
        // Closed, then opened again.
        Assert.False(matches.Due(null, 123, 40, 4));
        Assert.True(matches.Due(Client, 123, 40, 4));
    }
}
