using System;
using Dalamud.Bindings.ImGui;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.UI;
using Provenance.Modules.Deliveries.Logic;

namespace Provenance.Modules.Deliveries.UI;

/// <summary>On the Plan page, with no order: this week's custom-delivery plan, when there is one (or the run is going).</summary>
internal sealed class DeliveryPlanSection : IPlanSection
{
    private readonly CoreContext core;
    private readonly DeliveriesModule module;

    public DeliveryPlanSection(CoreContext core, DeliveriesModule module)
    {
        this.core = core;
        this.module = module;
    }

    public bool Shows => Game.Deliveries.Loaded && (module.Loop.Active || core.Config.Deliveries.Goal == DeliveryGoal.Achievements || module.Planning.Current.Count > 0);

    public void Draw(GameCatalog catalog)
        => DeliveriesPage.DrawPlan(core, module, MathF.Min(ImGui.GetContentRegionAvail().X, 760 * Ui.S), true);
}
