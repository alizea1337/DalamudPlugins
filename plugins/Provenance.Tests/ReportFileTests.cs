using System;
using System.Text;
using Provenance.Core.Logic.Diagnostics;
using Xunit;

namespace Provenance.Tests;

public class ReportFileTests
{
    [Fact]
    public void TheNameHoldsVersionAndTimeSoNoTwoReportsShareOne()
    {
        var a = ReportFile.Name("0.39.3", new DateTime(2026, 12, 9, 12, 57, 29));
        var b = ReportFile.Name("0.39.3", new DateTime(2026, 12, 9, 12, 57, 30));
        Assert.Equal("Provenance-bugreport-0.39.3-20261209-125729.txt", a);
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void TheClipboardFileListIsAWideDropFilesBlockWithOneDoubleNulTerminatedPath()
    {
        var bytes = ReportFile.DropFiles(@"C:\logs\r.txt");
        Assert.Equal(20, BitConverter.ToInt32(bytes, 0));           // pFiles: where the names start
        Assert.Equal(1, BitConverter.ToInt32(bytes, 16));           // fWide: UTF-16 names
        var names = Encoding.Unicode.GetString(bytes, 20, bytes.Length - 20);
        Assert.Equal(@"C:\logs\r.txt" + "\0\0", names);
    }
}
