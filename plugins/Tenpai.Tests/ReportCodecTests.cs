using TableUI.Logic;
using Xunit;

public class ReportCodecTests
{
    private const string Tag = "TEN1:";

    private static byte[] Packed(string encoded) =>
        Convert.FromBase64String(encoded[(encoded.IndexOf(Tag, StringComparison.Ordinal) + Tag.Length)..]);

    [Fact]
    public void AReportComesBackWholeAfterEncoding()
    {
        var plain = "Tenpai bug report\nVersion 0.1.0.0, game language German\n## Debug log\n12:00:00.000 [table] Ström ✓\n";
        var encoded = ReportCodec.Encode(plain, Tag, "Tenpai 0.1.0.0");
        Assert.Equal(plain, ReportCodec.Decode(encoded, Tag));
    }

    [Fact]
    public void TheFirstLineIsReadableAndTheBlockFollowsTheTag()
    {
        var lines = ReportCodec.Encode("x", Tag, "Tenpai 0.1.0.0").Split('\n');
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("Tenpai 0.1.0.0 bug report (compressed).", lines[0]);
        Assert.StartsWith(Tag, lines[1]);
    }

    [Fact]
    public void TheBlockStartsWithTheLengthAndTheFirstFourBytesOfTheSha256()
    {
        // SHA-256("abc") = ba7816bf 8f01cfea ...
        var packed = Packed(ReportCodec.Encode("abc", Tag, "Tenpai"));
        Assert.Equal(new byte[] { 0, 0, 0, 3, 0xba, 0x78, 0x16, 0xbf }, packed[..8]);
    }

    [Fact]
    public void ABlockBrokenOverLinesAndFollowedByAMessageStillReads()
    {
        var plain = string.Join("\n", Enumerable.Range(0, 200).Select(i => $"line {i} with some words"));
        var encoded = ReportCodec.Encode(plain, Tag, "Tenpai");
        var block = encoded[(encoded.IndexOf(Tag, StringComparison.Ordinal) + Tag.Length)..];
        var broken = string.Join("\r\n", block.Chunk(60).Select(c => new string(c)));
        Assert.Equal(plain, ReportCodec.Decode("Here it is:\n" + Tag + broken + "\nthanks", Tag));
    }

    [Fact]
    public void ACutOffBlockIsRejected()
    {
        var encoded = ReportCodec.Encode(new string('a', 5000) + "the end", Tag, "Tenpai");
        Assert.Throws<FormatException>(() => ReportCodec.Decode(encoded[..^12], Tag));
    }

    [Fact]
    public void AChangedBlockIsRejected()
    {
        var encoded = ReportCodec.Encode("Tenpai bug report\nsome text to change", Tag, "Tenpai");
        var at = encoded.Length - 6;
        var changed = encoded[..at] + (encoded[at] == 'A' ? 'B' : 'A') + encoded[(at + 1)..];
        Assert.Throws<FormatException>(() => ReportCodec.Decode(changed, Tag));
    }

    [Fact]
    public void AnotherPluginsBlockIsNotReadAsThisOne()
    {
        var gambit = ReportCodec.Encode("Gambit bug report", "GAM1:", "Gambit");
        Assert.Throws<FormatException>(() => ReportCodec.Decode(gambit, Tag));
    }

    [Fact]
    public void AHeaderPromisingMoreThanTheLimitIsRejected()
    {
        var packed = Packed(ReportCodec.Encode("abc", Tag, "Tenpai"));
        packed[0] = 0x7f;
        Assert.Throws<FormatException>(() => ReportCodec.Decode(Tag + Convert.ToBase64String(packed), Tag));
    }
}
