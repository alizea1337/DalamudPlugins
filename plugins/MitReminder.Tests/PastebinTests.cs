using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace MitReminder.Tests;

public class PastebinTests
{
    [Theory]
    [InlineData("https://pastebin.com/aB0342")]
    [InlineData("https://pastebin.com/raw/aB0342")]
    [InlineData("https://PASTEBIN.com:443/aB0342")]
    public async Task Only_a_rebuilt_raw_address_is_requested(string link)
    {
        using var paste = new Pastebin(new Fake((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://pastebin.com/raw/aB0342", request.RequestUri!.AbsoluteUri);
            Assert.Null(request.Headers.Referrer);
            return Task.FromResult(Text("Zermürben"));
        }));
        Assert.Equal("Zermürben", await paste.Fetch(link, default));
    }

    private static HttpResponseMessage Text(string text) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(text, Encoding.UTF8, "text/plain")
    };

    private sealed class Fake(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            send(request, token);
    }

    [Theory]
    [InlineData("http://pastebin.com/X")]
    [InlineData("https://pastebin.com.example/X")]
    [InlineData("https://pastebin.com@evil.example/X")]
    [InlineData("https://u@pastebin.com/X")]
    [InlineData("https://pastebin.com:80/X")]
    [InlineData("https://pastebin.com/../X")]
    [InlineData("https://pastebin.com/x/../X")]
    [InlineData("https://pastebin.com/%2e/X")]
    [InlineData("https://pastebin.com/%2F")]
    [InlineData("https://pastebin.com/X?z")]
    [InlineData("https://pastebin.com/X#z")]
    [InlineData("https://pastebin.com/X\n")]
    [InlineData("https://pastebin.com/raw/")]
    public async Task Untrusted_links_never_reach_the_network(string link)
    {
        using var paste = new Pastebin(new Fake((_, _) => throw new InvalidOperationException("Request attempted")));
        await Assert.ThrowsAsync<InvalidDataException>(() => paste.Fetch(link, default));
    }

    [Theory]
    [InlineData("redirect")]
    [InlineData("html")]
    [InlineData("wrong-type")]
    [InlineData("too-large")]
    [InlineData("binary")]
    [InlineData("invalid-encoding")]
    [InlineData("empty")]
    public async Task Checks_content_even_without_a_length_header(string input)
    {
        using var paste = new Pastebin(new Fake((_, _) =>
        {
            byte[] data = input switch
            {
                "html" => " \n<!doctype html><html>"u8.ToArray(),
                "too-large" => Encoding.UTF8.GetBytes(new string('漢', 180000)),
                "binary" => [1, 0, 3],
                "invalid-encoding" => [0xE2, 0xFF],
                "empty" => [],
                _ => "proposal"u8.ToArray()
            };
            var reply = new HttpResponseMessage(input == "redirect" ? HttpStatusCode.Redirect : HttpStatusCode.OK)
            {
                Content = new StreamContent(new MemoryStream(data))
            };
            reply.Content.Headers.ContentType = new MediaTypeHeaderValue(input == "wrong-type" ? "text/html" : "text/plain");
            reply.Content.Headers.ContentLength = null;
            return Task.FromResult(reply);
        }));
        await Assert.ThrowsAsync<InvalidDataException>(() => paste.Fetch("https://pastebin.com/abc", default));
    }

    [Fact]
    public async Task Cancelling_while_reading_the_body_stops_the_fetch()
    {
        var stream = new SlowStream();
        using var paste = new Pastebin(new Fake((_, _) =>
        {
            var reply = new HttpResponseMessage { Content = new StreamContent(stream) };
            reply.Content.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
            return Task.FromResult(reply);
        }));
        using var stop = new CancellationTokenSource();
        var request = paste.Fetch("https://pastebin.com/AbC", stop.Token);
        await stream.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    private sealed class SlowStream : MemoryStream
    {
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
            return 0;
        }
    }
}
