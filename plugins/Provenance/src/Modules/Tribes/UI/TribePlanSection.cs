using System;
using Dalamud.Bindings.ImGui;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.UI;

namespace Provenance.Modules.Tribes.UI;

/// <summary>On the Plan page, with no order: today's allied society plan, when there is one (or the run is going).</summary>
internal sealed class TribePlanSection : IPlanSection
{
    private readonly Plugin plugin;

    public TribePlanSection(Plugin plugin) => this.plugin = plugin;

    public bool Shows => Game.Tribes.Ready && (plugin.TribeLoop.Active || plugin.TribePlanning.Current.Count > 0);

    public void Draw(GameCatalog catalog)
        => TribesPage.DrawPlan(plugin, MathF.Min(ImGui.GetContentRegionAvail().X, 760 * Ui.S), true);
}
