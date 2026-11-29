using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Diagnostics;
using Xunit;

namespace Provenance.Tests;

public class ReportWriterTests
{
    private static readonly string Nl = Environment.NewLine;

    private sealed class Fake(string name, int order, List<string>? written = null) : IReportSection
    {
        public string Name => name;
        public int Order => order;
        public string What => "The part of " + name;
        public bool FailsOutsideItsParts { get; init; }
        public bool FailsWithinAPart { get; init; }

        public void Write(ReportWriter report)
        {
            written?.Add(name);
            if (FailsOutsideItsParts) throw new InvalidOperationException("no data for " + name);
            report.Part(name, () =>
            {
                report.Section(name);
                if (FailsWithinAPart) throw new FormatException("bad state");
                report.Line("state of " + name);
            });
        }
    }

    [Fact]
    public void ASectionIsAHeadingAfterAnEmptyLine()
    {
        var report = new ReportWriter();
        report.Line("Provenance bug report");
        report.Section("Run");
        report.Line("phase Idle");
        report.Line();
        Assert.Equal($"Provenance bug report{Nl}{Nl}## Run{Nl}phase Idle{Nl}{Nl}", report.ToString());
    }

    [Fact]
    public void APartThatFailsSaysSoAndTheRestStillComes()
    {
        var report = new ReportWriter();
        report.Part("The run", () =>
        {
            report.Section("Run");
            throw new InvalidOperationException("boom");
        });
        report.Part("The fisher", () => report.Line("fishing"));
        Assert.Equal($"{Nl}## Run{Nl}(The run couldn't be written: InvalidOperationException: boom){Nl}fishing{Nl}", report.ToString());
    }

    [Fact]
    public void TheModulesPartsComeByTheirNumberWhateverOrderTheModulesWereAddedIn()
    {
        // Added in the order the activities tick; the report has the deliveries and the societies before Cosmic Exploration.
        var added = new[] { new Fake("run", 10), new Fake("cosmic", 40), new Fake("deliveries", 20), new Fake("tribes", 30) };
        Assert.Equal(new[] { "run", "deliveries", "tribes", "cosmic" }, ReportOrder.Of(added).Cast<Fake>().Select(s => s.Name));
    }

    [Fact]
    public void PartsWithTheSameNumberStayAsTheyWereGiven()
    {
        var added = new[] { new Fake("b", 20), new Fake("a", 20), new Fake("first", 10), new Fake("c", 20) };
        Assert.Equal(new[] { "first", "b", "a", "c" }, ReportOrder.Of(added).Cast<Fake>().Select(s => s.Name));
    }

    [Fact]
    public void AModulesPartThatFailsAsAWholeSaysSoAndTheOthersStillCome()
    {
        var report = new ReportWriter();
        report.Line("before");
        foreach (var section in ReportOrder.Of(new[] { new Fake("cosmic", 40), new Fake("tribes", 30) { FailsOutsideItsParts = true }, new Fake("run", 10) }))
            report.Write(section);
        report.Line("after");
        Assert.Equal($"before{Nl}{Nl}## run{Nl}state of run{Nl}(The part of tribes couldn't be written: InvalidOperationException: no data for tribes){Nl}"
                     + $"{Nl}## cosmic{Nl}state of cosmic{Nl}after{Nl}", report.ToString());
    }

    [Fact]
    public void AModulesPartThatGoesWellIsWrittenAsItWritesItself()
    {
        var direct = new ReportWriter();
        new Fake("run", 10).Write(direct);
        var through = new ReportWriter();
        through.Write(new Fake("run", 10));
        Assert.Equal(direct.ToString(), through.ToString());
    }

    [Fact]
    public void AFailureWithinOneOfItsOwnPartsIsSaidOnceByThatPart()
    {
        var report = new ReportWriter();
        report.Write(new Fake("tribes", 30) { FailsWithinAPart = true });
        Assert.Equal($"{Nl}## tribes{Nl}(tribes couldn't be written: FormatException: bad state){Nl}", report.ToString());
    }

    private sealed class Keeper(string line) : IReportSection
    {
        public int Order => 10;
        public string What => "The keeper's part";
        public void Write(ReportWriter report) { }
        public void WriteWithOrder(ReportWriter report) => report.Line(line);
    }

    [Fact]
    public void AModuleMayAddLinesToTheSectionAboutTheOrderAndMostAddNone()
    {
        var report = new ReportWriter();
        report.Part("The order", () =>
        {
            report.Section("Order \"Tools\"");
            report.Line("- 2x Pickaxe (1234)");
            foreach (var section in ReportOrder.Of(new IReportSection[] { new Fake("cosmic", 40), new Keeper("Favourite orders saved: 3") }))
                section.WriteWithOrder(report);
        });
        Assert.Equal($"{Nl}## Order \"Tools\"{Nl}- 2x Pickaxe (1234){Nl}Favourite orders saved: 3{Nl}", report.ToString());
    }

    [Fact]
    public void EachPartWritesIntoTheOneReportInOrder()
    {
        var written = new List<string>();
        var report = new ReportWriter();
        report.Line("before");
        foreach (var section in ReportOrder.Of(new[] { new Fake("cosmic", 40, written), new Fake("run", 10, written) })) section.Write(report);
        report.Line("after");
        Assert.Equal(new[] { "run", "cosmic" }, written);
        Assert.Equal($"before{Nl}{Nl}## run{Nl}state of run{Nl}{Nl}## cosmic{Nl}state of cosmic{Nl}after{Nl}", report.ToString());
    }
}
