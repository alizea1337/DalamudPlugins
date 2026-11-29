using Provenance.Core;
using Provenance.Core.Game.Fishing;
using Provenance.Core.Logic.Diagnostics;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Orders.Run;

namespace Provenance.Modules.Orders;

/// <summary>The order run as a module: it owns the run and plugs it into the core.</summary>
internal sealed class OrdersModule : IModule
{
    public OrdersModule(Plugin plugin, Angler angler)
    {
        Runs = new RunEngine(plugin, angler);
        ReportSection = new OrdersReport(plugin);
    }

    /// <summary>The order run.</summary>
    public RunEngine Runs { get; }

    public string Name => "Orders";
    public IActivity Activity => Runs;
    public IReportSection ReportSection { get; }
}
