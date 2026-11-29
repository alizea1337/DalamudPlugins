using System;
using Provenance.Core.Logic.Text;
using Xunit;

namespace Provenance.Tests;

public class WordsTests
{
    [Theory]
    [InlineData(1, "1 place")]
    [InlineData(0, "0 places")]
    [InlineData(3, "3 places")]
    public void CountsTakeThePluralFromOneUp(int n, string expected) => Assert.Equal(expected, Words.Count(n, "place"));

    private static readonly DateTime Now = new(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void UnderAMinuteIsJustNow() => Assert.Equal("just now", Words.Ago(Now.AddSeconds(-20), Now));

    [Fact]
    public void MinutesThenHours()
    {
        Assert.Equal("5 min ago", Words.Ago(Now.AddMinutes(-5), Now));
        Assert.Equal("3 h ago", Words.Ago(Now.AddHours(-3).AddMinutes(-10), Now));
    }
}
