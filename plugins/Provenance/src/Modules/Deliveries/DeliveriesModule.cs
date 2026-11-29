using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Logic.Diagnostics;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Deliveries.Data;
using Provenance.Modules.Deliveries.Run;
using Provenance.Modules.Deliveries.UI;

namespace Provenance.Modules.Deliveries;

/// <summary>The custom deliveries as a module: it owns the week's plan and the run and plugs them into the core.</summary>
internal sealed class DeliveriesModule : IModule, IFrameObserver
{
    private readonly Plugin plugin;

    public DeliveriesModule(Plugin plugin)
    {
        this.plugin = plugin;
        Planning = new DeliveryPlanning(plugin);
        Loop = new DeliveryRun(plugin);
        ReportSection = new DeliveriesReport(plugin);
        CompactView = new DeliveryCompact(plugin);
        PlanSection = new DeliveryPlanSection(plugin);
    }

    /// <summary>The week's custom-delivery plan (for the page and the run).</summary>
    public DeliveryPlanning Planning { get; }

    /// <summary>The custom-delivery run.</summary>
    public DeliveryRun Loop { get; }

    /// <summary>
    /// The custom deliveries' game data, read along with the catalogue (asked of a catalogue as <c>catalog.Deliveries()</c>).
    /// </summary>
    public static CatalogPart GameData => CatalogPart.Of(DeliveryData.Build);

    public string Name => "Deliveries";
    public IActivity Activity => Loop;
    public IFrameObserver Observer => this;
    public IReportSection ReportSection { get; }
    public ICompactView CompactView { get; }
    public IPlanSection PlanSection { get; }

    /// <summary>Every frame: a client's delivery window, when open, is compared with the requests worked out for the week.</summary>
    public void Observe() => Game.Deliveries.Observe(plugin.Plans.Catalog?.Deliveries());
}
