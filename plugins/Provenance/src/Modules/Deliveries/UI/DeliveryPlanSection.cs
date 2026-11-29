using System;
using Dalamud.Bindings.ImGui;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.UI;

namespace Provenance.Modules.Deliveries.UI;

/// <summary>On the Plan page, with no order: this week's custom-delivery plan, when there is one (or the run is going).</summary>
internal sealed class DeliveryPlanSection : IPlanSection
{
    private readonly Plugin plugin;

    public DeliveryPlanSection(Plugin plugin) => this.plugin = plugin;

    public bool Shows => Game.Deliveries.Loaded && (plugin.DeliveryLoop.Active || plugin.DeliveryPlanning.Current.Count > 0);

    public void Draw(GameCatalog catalog)
        => DeliveriesPage.DrawPlan(plugin, MathF.Min(ImGui.GetContentRegionAvail().X, 760 * Ui.S), true);
}
