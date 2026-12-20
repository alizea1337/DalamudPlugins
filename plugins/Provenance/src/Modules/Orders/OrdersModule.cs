using Provenance.Core;
using Provenance.Core.Logic.Diagnostics;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Orders.Run;
using Provenance.Modules.Orders.UI;

namespace Provenance.Modules.Orders;

/// <summary>
/// The order run as a module: it owns the run and its pages (Browse, Plan, Run) and plugs them into the core. The
/// module's own classes get the core object and this one, for their siblings.
/// </summary>
internal sealed class OrdersModule : IModule
{
    private readonly CoreContext core;
    private BrowsePage? browsePage;
    private PlanPage? planPage;
    private RunPage? runPage;

    public OrdersModule(CoreContext core)
    {
        this.core = core;
        Runs = new RunEngine(core, core.Angler);
        core.Plans.CountOwnedTargets = order => core.Config.OrderQueue.CountFinished(order, core.Config.Stock.CountFinishedItems, Runs.Checkpoint);
        ReportSection = new OrdersReport(core, this);
        CompactView = new RunCompact(core, this);
    }

    // The pages are made when they are first asked for: Plugin.cs does, where it lists the window's pages.
    public BrowsePage BrowsePage => browsePage ??= new BrowsePage(core);
    public PlanPage PlanPage => planPage ??= new PlanPage(core, this);
    public RunPage RunPage => runPage ??= new RunPage(core, this);

    /// <summary>The order run.</summary>
    public RunEngine Runs { get; }

    public string Name => "Orders";
    public IActivity Activity => Runs;
    public IReportSection ReportSection { get; }
    public ICompactView CompactView { get; }

    /// <summary>The Run page follows the activity under way, for its summary once it ends.</summary>
    public IFrameObserver Observer => RunPage;
}
