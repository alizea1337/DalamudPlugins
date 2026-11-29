using Provenance.Core;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Deliveries.Data;
using Provenance.Modules.Deliveries.Run;

namespace Provenance.Modules.Deliveries;

/// <summary>The custom deliveries as a module: it owns the week's plan and the run and plugs them into the core.</summary>
internal sealed class DeliveriesModule : IModule
{
    public DeliveriesModule(Plugin plugin)
    {
        Planning = new DeliveryPlanning(plugin);
        Loop = new DeliveryRun(plugin);
    }

    /// <summary>The week's custom-delivery plan (for the page and the run).</summary>
    public DeliveryPlanning Planning { get; }

    /// <summary>The custom-delivery run.</summary>
    public DeliveryRun Loop { get; }

    public string Name => "Deliveries";
    public IActivity Activity => Loop;
}
