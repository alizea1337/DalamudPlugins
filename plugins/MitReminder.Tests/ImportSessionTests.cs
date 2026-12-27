namespace MitReminder.Tests;

public class ImportSessionTests
{
    [Fact]
    public async Task Starting_a_second_preview_suppresses_even_a_late_success_from_the_first()
    {
        using var session = new ImportSession();
        var delayed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = session.Begin("first", "M9S", "P1", (_, _) => delayed.Task);
        Assert.True(session.Busy);
        await session.Begin(ExchangeTests.Example(), "M12S", "P1");
        delayed.SetResult("00:12 M1 Feint");
        await first;
        var response = session.Take();
        Assert.Null(response?.Error);
        Assert.Equal("M12S", response?.Preview?.Plan.Fight);
        Assert.Null(session.Take());
        Assert.False(session.Busy);
    }

    [Fact]
    public async Task Cancellation_never_updates_a_closed_preview_and_fetch_errors_are_private()
    {
        using var session = new ImportSession();
        var request = session.Begin("secret", "M9S", "P1", (_, token) => Task.FromCanceled<string>(new CancellationToken(true)));
        session.Cancel();
        await request;
        Assert.Null(session.Take());
        Assert.False(session.Busy);
        await session.Begin("secret", "M9S", "P1", (_, _) => throw new HttpRequestException("secret"));
        var result = session.Take();
        Assert.Null(result?.Preview);
        Assert.DoesNotContain("secret", Assert.IsType<string>(result?.Error));
    }

    [Fact]
    public void A_cancelled_preview_stops_before_processing_sheet_rows()
    {
        using var source = new CancellationTokenSource();
        source.Cancel();
        var stopped = Assert.Throws<OperationCanceledException>(() =>
            Import.Read("Time,Event,M1\n00:15.200,The Fixer,Feint", "M12S", "P1", source.Token));
        Assert.Equal(source.Token, stopped.CancellationToken);
    }
}
