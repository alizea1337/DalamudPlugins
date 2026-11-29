using System.Linq;
using Provenance.Core;
using Provenance.Core.Logic.Diagnostics;

namespace Provenance.Modules.Orders;

/// <summary>The order run's part of the bug report: what the run, its gatherer and its fisher are doing, and the run's log.</summary>
internal sealed class OrdersReport : IReportSection
{
    private readonly CoreContext core;
    private readonly OrdersModule module;

    public OrdersReport(CoreContext core, OrdersModule module)
    {
        this.core = core;
        this.module = module;
    }

    public int Order => 10;
    public string What => "The order run's part";

    public void WriteWithOrder(ReportWriter r) => r.Line($"Favourite orders saved: {core.Config.Favourites.Count}");

    public void Write(ReportWriter r)
    {
        var runs = module.Runs;
        r.Part("The run", () =>
        {
            r.Section("Run");
            foreach (var l in runs.Describe()) r.Line(l);
            // The crafting-spot test (Settings) makes its own trip, outside the order run: while it's under way, and how the last one ended.
            var test = core.SpotTest;
            if (test.Running || test.Status.Length > 0)
                r.Line($"trip: crafting-spot test {(test.Running ? "under way" : "ended")}: {test.Status}{(test.Failed ? " (failed)" : "")}");
        });
        r.Part("The gatherer", () =>
        {
            r.Section("Gatherer");
            foreach (var l in runs.Gather.Describe()) r.Line(l);
        });
        r.Part("The fisher", () =>
        {
            r.Section("Fisher");
            foreach (var l in runs.Fish.Describe()) r.Line(l);
        });
        r.Part("The run log", () =>
        {
            r.Section("Run log (newest first)");
            if (runs.Log.Count == 0) r.Line("Empty.");
            foreach (var e in runs.Log.Take(40)) r.Line($"{e.Time:HH:mm:ss} {(e.Problem ? "[!] " : "")}{e.Text}");
        });
    }
}
