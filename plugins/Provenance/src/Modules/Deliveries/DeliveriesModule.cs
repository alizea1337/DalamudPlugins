using Provenance.Core;
using Provenance.Core.Data;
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

    /// <summary>
    /// The custom deliveries' game data, read along with the catalogue (asked of a catalogue as <c>catalog.Deliveries()</c>).
    /// </summary>
    public static CatalogPart GameData => CatalogPart.Of(DeliveryData.Build);

    public string Name => "Deliveries";
    public IActivity Activity => Loop;
}
