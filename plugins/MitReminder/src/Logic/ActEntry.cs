using System.Buffers.Text;
using System.Globalization;
using System.Text.Json;

namespace MitReminder.Logic;

internal readonly record struct ActEntry(long UnixMs, uint ActorId, uint ActionId, int DurationMs)
{
    private const int MaxLine = 8192;

    public ActSignal? Resolve(uint dataId, long now)
    {
        long age = now - UnixMs;
        return dataId != 0 && age is >= 0 and <= ActSignal.MaxAgeMs
            ? new ActSignal(ActionId, dataId, ActorId, (int)age, DurationMs) : null;
    }

    // Both servers publish LogLine with rawLine and its split fields. Prefer the original UTF-8.
    public static ActEntry? FromMessage(ReadOnlySpan<byte> message)
    {
        try
        {
            var json = new Utf8JsonReader(message, new JsonReaderOptions { MaxDepth = 8 });
            if (!json.Read() || json.TokenType != JsonTokenType.StartObject)
                return null;
            bool log = false, raw = false;
            ActEntry? entry = null;
            ReadOnlySpan<byte> fields = default;
            while (json.Read() && json.TokenType == JsonTokenType.PropertyName)
            {
                if (json.ValueTextEquals("type"u8))
                {
                    if (log || !json.Read() || json.TokenType != JsonTokenType.String || !json.ValueTextEquals("LogLine"u8))
                        return null;
                    log = true;
                }
                else if (json.ValueTextEquals("rawLine"u8))
                {
                    if (raw || !json.Read() || json.TokenType != JsonTokenType.String || json.ValueSpan.Length > MaxLine)
                        return null;
                    raw = true;
                    entry = json.ValueIsEscaped ? Unescape(ref json) : Parse(json.ValueSpan);
                }
                else if (json.ValueTextEquals("line"u8))
                {
                    if (!fields.IsEmpty || !json.Read() || json.TokenType != JsonTokenType.StartArray)
                        return null;
                    int start = (int)json.TokenStartIndex;
                    json.Skip();
                    fields = message[start..(int)json.BytesConsumed];
                }
                else if (json.ValueTextEquals("isImported"u8) || json.ValueTextEquals("isImport"u8))
                {
                    if (!json.Read() || json.TokenType != JsonTokenType.False)
                        return null;
                }
                else
                    json.Skip();
            }
            if (!log || json.TokenType != JsonTokenType.EndObject || json.Read())
                return null;
            return raw ? entry : ParseArray(fields);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static ActEntry? Unescape(ref Utf8JsonReader json)
    {
        Span<byte> bytes = stackalloc byte[json.ValueSpan.Length];
        return Parse(bytes[..json.CopyString(bytes)]);
    }

    private static ActEntry? ParseArray(ReadOnlySpan<byte> fields)
    {
        if (fields.IsEmpty)
            return null;
        var json = new Utf8JsonReader(fields);
        json.Read();
        Span<byte> bytes = stackalloc byte[MaxLine];
        int length = 0;
        while (json.Read() && json.TokenType != JsonTokenType.EndArray)
        {
            if (json.TokenType != JsonTokenType.String || json.ValueSpan.Length >= MaxLine - length)
                return null;
            int n = json.CopyString(bytes[length..]);
            if (bytes.Slice(length, n).Contains((byte)'|'))
                return null;
            length += n;
            bytes[length++] = (byte)'|';
        }
        return length == 0 ? null : Parse(bytes[..(length - 1)]);
    }

    // Work on UTF-8 bytes. Never materialise a name, chat message, target or raw line as a string.
    public static ActEntry? Parse(ReadOnlySpan<byte> line)
    {
        if (line.Length < 4 || line[0] != '2' || line[1] is < (byte)'0' or > (byte)'2' || line[2] != '|')
            return null;
        // One event represents one record. A second line must not complete a truncated cast.
        line = line.TrimEnd("\r\n"u8);
        if (line.ContainsAny((byte)'\r', (byte)'\n'))
            return null;
        bool cast = line[1] == '0';
        Span<Range> first = stackalloc Range[9];
        int count = 0;
        foreach (var range in line.Split((byte)'|'))
        {
            if (count < first.Length)
                first[count] = range;
            count++;
        }
        if (count < (cast ? 14 : 47))
            return null;

        var time = line[first[1]];
        var source = line[first[2]];
        var action = line[first[4]];
        if (source.Length != 8 || source[0] != '4' || action.Length is < 1 or > 8 ||
            !uint.TryParse(source, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint actor) ||
            !uint.TryParse(action, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint id) || id == 0 ||
            !Utf8Parser.TryParse(time, out DateTimeOffset when, out int used, 'O') || used != time.Length)
            return null;

        int duration = 0;
        if (cast)
        {
            var seconds = line[first[8]];
            if (!Utf8Parser.TryParse(seconds, out double value, out int n) || n != seconds.Length ||
                !(value is >= .001 and < 180))
                return null;
            duration = (int)Math.Round(value * 1000);
        }
        return new(when.ToUnixTimeMilliseconds(), actor, id, duration);
    }
}
