using System;
using Dalamud.Bindings.ImGui;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.UI;

namespace Provenance.Modules.Tribes.UI;

/// <summary>On the Plan page, with no order: today's allied society plan, when there is one (or the run is going).</summary>
internal sealed class TribePlanSection : IPlanSection
{
    private readonly CoreContext core;
    private readonly TribesModule module;

    public TribePlanSection(CoreContext core, TribesModule module)
    {
        this.core = core;
        this.module = module;
    }

    public bool Shows => Game.Tribes.Ready && (module.Loop.Active || module.Planning.Current.Count > 0);

    public void Draw(GameCatalog catalog)
        => TribesPage.DrawPlan(core, module, MathF.Min(ImGui.GetContentRegionAvail().X, 760 * Ui.S), true);
}
