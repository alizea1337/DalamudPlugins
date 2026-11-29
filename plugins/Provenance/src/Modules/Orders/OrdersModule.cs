using Provenance.Core;
using Provenance.Core.Game.Fishing;
using Provenance.Core.Logic.Diagnostics;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Orders.Run;
using Provenance.Modules.Orders.UI;

namespace Provenance.Modules.Orders;

/// <summary>The order run as a module: it owns the run and plugs it into the core.</summary>
internal sealed class OrdersModule : IModule
{
    private readonly Plugin plugin;
    private PlanPage? planPage;
    private RunPage? runPage;

    public OrdersModule(Plugin plugin, Angler angler)
    {
        this.plugin = plugin;
        Runs = new RunEngine(plugin, angler);
        ReportSection = new OrdersReport(plugin);
        CompactView = new RunCompact(plugin, () => RunPage);
    }

    // The pages are made when they are first asked for: Plugin.cs does, where it lists the window's pages.
    public PlanPage PlanPage => planPage ??= new PlanPage(plugin);
    public RunPage RunPage => runPage ??= new RunPage(plugin);

    /// <summary>The order run.</summary>
    public RunEngine Runs { get; }

    public string Name => "Orders";
    public IActivity Activity => Runs;
    public IReportSection ReportSection { get; }
    public ICompactView CompactView { get; }
}
