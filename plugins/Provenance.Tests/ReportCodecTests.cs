using System;
using System.Linq;
using System.Text;
using Provenance.Core.Logic.Diagnostics;
using Xunit;

namespace Provenance.Tests;

public class ReportCodecTests
{
    private static string BigReport()
    {
        var sb = new StringBuilder("Provenance bug report\nVersion 0.25.5\n");
        for (var i = 0; i < 5000; i++)
            sb.Append($"19:{i / 60 % 60:00}:{i % 60:00}.{i % 1000:000} [travel] Zhloe Aliapoh: walking to -7,207,61, {i % 113} yalms from 63,207,-28 (mounted, flight: MountedButCannotFly) — ü\n");
        return sb.ToString();
    }

    [Fact]
    public void AReportLargerThanTheLimitIsRefusedWithoutUnpackingItWhole()
    {
        var plain = BigReport();
        var packed = ReportCodec.Encode(plain, "0.25.5");
        var bytes = Encoding.UTF8.GetByteCount(plain);

        Assert.Equal(plain, ReportCodec.Decode(packed, maxBytes: bytes));
        Assert.Throws<FormatException>(() => ReportCodec.Decode(packed, maxBytes: bytes - 1));
    }

    [Fact]
    public void ARoundTripGivesBackTheWholeReportMuchShorter()
    {
        var plain = BigReport();
        var packed = ReportCodec.Encode(plain, "0.25.5");
        Assert.StartsWith("Provenance 0.25.5 bug report (compressed).", packed);
        Assert.Contains("\n" + ReportCodec.Tag, packed);
        Assert.Equal(2, packed.Split('\n').Length);
        Assert.True(packed.Length * 5 < plain.Length, $"{packed.Length} vs {plain.Length}");
        Assert.Equal(plain, ReportCodec.Decode(packed));
    }

    [Fact]
    public void ItIsFoundInsideAPastedMessageWithLineBreaksAdded()
    {
        var plain = BigReport();
        var packed = ReportCodec.Encode(plain, "0.25.5");
        var at = packed.IndexOf(ReportCodec.Tag, StringComparison.Ordinal) + ReportCodec.Tag.Length;
        var blob = packed[at..];
        var wrapped = string.Join("\r\n", Enumerable.Range(0, (blob.Length + 75) / 76).Select(i => blob.Substring(i * 76, Math.Min(76, blob.Length - i * 76))));
        var message = "Masado: here's my report\n" + packed[..at] + wrapped + "\n\nthanks!";
        Assert.Equal(plain, ReportCodec.Decode(message));
        // A word on the very next line looks like base64 too: it's left out.
        Assert.Equal(plain, ReportCodec.Decode(packed + "\nthanks"));
    }

    [Fact]
    public void ABrokenPasteSaysSo()
    {
        var packed = ReportCodec.Encode(BigReport(), "0.25.5");
        Assert.Throws<FormatException>(() => ReportCodec.Decode("no report here"));
        Assert.Throws<FormatException>(() => ReportCodec.Decode(packed[..(packed.Length / 2)] + "x"));
        Assert.Throws<FormatException>(() => ReportCodec.Decode(packed[..(packed.Length - 400)]));
    }
}
