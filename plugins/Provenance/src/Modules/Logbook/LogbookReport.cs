using Provenance.Core;
using Provenance.Core.Logic.Diagnostics;
using Provenance.Modules.Logbook.Run;

namespace Provenance.Modules.Logbook;

/// <summary>The Logbook's part of the bug report: its settings, what the run is on, what it waits for, what it left out, and its log.</summary>
internal sealed class LogbookReport(CoreContext core, LogbookRun run) : IReportSection
{
    public int Order => 45;
    public string What => "The Logbook's part";

    public void Write(ReportWriter r) => r.Part("The Logbook run", () =>
    {
        r.Section("Logbook");
        r.Line($"Settings: crafting jobs [{string.Join(",", core.Config.LogbookCraftJobs)}], gathering jobs {core.Config.LogbookGatheringJobs}, sell when low {core.Config.LogbookSellWhenLow}, leave out voyages {core.Config.LogbookLeaveOutVoyages}, slots kept free {core.Config.Security.MinFreeSlots}");
        foreach (var line in run.Describe()) r.Line(line);
        foreach (var line in run.Lines) r.Line($"{line.At.ToLocalTime():HH:mm:ss} {(line.Problem ? "[!] " : "")}{line.Text}");
    });
}
