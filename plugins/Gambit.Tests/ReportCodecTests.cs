using TableUI.Logic;
using Xunit;

public class ReportCodecTests
{
    [Fact]
    public void AGambitReportComesBackWholeUnderItsOwnTag()
    {
        var plain = "Gambit bug report\nVersion 0.1.0.0\n## Table\nrules AllOpen, Plus\n";
        var encoded = ReportCodec.Encode(plain, "GAM1:", "Gambit 0.1.0.0");
        Assert.Contains("\nGAM1:", encoded);
        Assert.Equal(plain, ReportCodec.Decode(encoded, "GAM1:"));
        Assert.Throws<FormatException>(() => ReportCodec.Decode(encoded, "TEN1:"));
    }
}
