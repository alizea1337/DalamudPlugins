using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace MitReminder.Logic;

internal sealed class Pastebin : IDisposable
{
    private readonly HttpClient client;

    public Pastebin(HttpMessageHandler? handler = null)
    {
        client = new HttpClient(handler ?? new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseDefaultCredentials = false,
            AutomaticDecompression = DecompressionMethods.All
        });
    }

    public async Task<string> Fetch(string link, CancellationToken token)
    {
        var match = Regex.Match(link, @"\A(?i:https://pastebin\.com)(?::443)?/(?:raw/)?([a-zA-Z0-9]{1,64})\z",
            RegexOptions.CultureInvariant);
        if (!match.Success)
            throw new InvalidDataException("Use https://pastebin.com/key or https://pastebin.com/raw/key.");
        var uri = new Uri("https://pastebin.com/raw/" + match.Groups[1].Value);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        using var reply = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
        if (reply.StatusCode != HttpStatusCode.OK)
            throw new InvalidDataException("Pastebin could not provide this text. Paste it manually.");
        var headers = reply.Content.Headers;
        if (!string.Equals(headers.ContentType?.MediaType, "text/plain", StringComparison.OrdinalIgnoreCase) ||
            headers.ContentEncoding.Count != 0 || headers.ContentLength > Exchange.Limit)
            throw new InvalidDataException("Expected plain text up to 512 KiB. Paste a smaller section.");

        // ResponseHeadersRead only bounds the wait for headers. The same token covers the decompressed body.
        await using var stream = await reply.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
        var bytes = new byte[Exchange.Limit + 1];
        int size = 0;
        while (size < bytes.Length)
        {
            int n = await stream.ReadAsync(bytes.AsMemory(size), limit.Token).ConfigureAwait(false);
            if (n == 0)
                break;
            size += n;
        }
        limit.Token.ThrowIfCancellationRequested();
        if (size > Exchange.Limit)
            throw new InvalidDataException("Use at most 512 KiB of text.");
        try
        {
            var text = new UTF8Encoding(false, true).GetString(bytes, 0, size).TrimStart('\uFEFF');
            if (string.IsNullOrWhiteSpace(text) || text.TrimStart().StartsWith('<') ||
                text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
                throw new InvalidDataException("This paste is empty or contains non-text data.");
            return text;
        }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidDataException("Paste the plan as UTF-8 text.", ex);
        }
    }

    public void Dispose() => client.Dispose();
}
