using System.Linq;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Logic.Diagnostics;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Deliveries.Data;
using Provenance.Modules.Deliveries.Run;
using Provenance.Modules.Deliveries.UI;

namespace Provenance.Modules.Deliveries;

/// <summary>
/// The custom deliveries as a module: it owns the week's plan, the run and the page, and plugs them into the core.
/// The module's own classes get the core object and this one, for their siblings.
/// </summary>
internal sealed class DeliveriesModule : IModule, IFrameObserver
{
    private readonly CoreContext core;
    private DeliveriesPage? page;

    public DeliveriesModule(CoreContext core)
    {
        this.core = core;
        Titles = new(core.Config);
        Planning = new DeliveryPlanning(core, Titles.Count);
        core.Recovery.Register(ActionKind.Delivery, action =>
        {
            if (!Game.Deliveries.Loaded || !Game.Deliveries.Known(action.Source) || core.Plans.Catalog is not { } catalog)
                return RequestEvidence.Unknown;
            var data = catalog.Deliveries();
            var client = data.Clients.FirstOrDefault(c => c.Id == action.Source);
            if (client == null) return RequestEvidence.Unknown;
            var week = Game.Deliveries.Week(data, client);
            return action.Client(week.Used, week.Requests.Any(request => request?.Item.ItemId == action.Item));
        });
        Loop = new DeliveryRun(core, this);
        ReportSection = new DeliveriesReport(core, this);
        CompactView = new DeliveryCompact(core, this);
        PlanSection = new DeliveryPlanSection(core, this);
    }

    /// <summary>The week's custom-delivery plan (for the page and the run).</summary>
    public DeliveryPlanning Planning { get; }

    public Game.DeliveryTitles Titles { get; }

    /// <summary>The custom-delivery run.</summary>
    public DeliveryRun Loop { get; }

    /// <summary>The Custom Deliveries page, made when it is first asked for: <c>Plugin.cs</c> does, where it lists the window's pages.</summary>
    public DeliveriesPage Page => page ??= new DeliveriesPage(core, this);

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
    public ISelfCheckPart SelfCheck { get; } = new DeliveryChecks();

    /// <summary>Every frame: a client's delivery window, when open, is compared with the requests worked out for the week.</summary>
    public void Observe()
    {
        var data = core.Plans.Catalog?.Deliveries();
        Titles.Observe(data, Loop.Active);
        Planning.Observe();
        Game.Deliveries.Observe(data);
    }
}
