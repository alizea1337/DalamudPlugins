using System.Buffers.Text;
using System.Globalization;

namespace MitReminder.Logic;

internal readonly record struct ActEntry(long UnixMs, uint ActorId, uint ActionId, int DurationMs)
{
    public ActSignal? Resolve(uint dataId, long now)
    {
        long age = now - UnixMs;
        return dataId != 0 && age is >= 0 and <= ActSignal.MaxAgeMs
            ? new ActSignal(ActionId, dataId, ActorId, (int)age, DurationMs) : null;
    }

    // Work on UTF-8 bytes. Never materialise a name, chat message, target or raw line as a string.
    public static ActEntry? Parse(ReadOnlySpan<byte> line)
    {
        if (line.Length < 4 || line[0] != '2' || line[1] is < (byte)'0' or > (byte)'2' || line[2] != '|')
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
