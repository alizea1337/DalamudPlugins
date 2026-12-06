using System;
using Provenance.Core;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Workbench.Data;
using Provenance.Modules.Workbench.Game;
using Provenance.Modules.Workbench.Run;
using Provenance.Modules.Workbench.UI;

namespace Provenance.Modules.Workbench;

/// <summary>
/// The Crafter page: the recipe open in the game's crafting log, crafted a number of times from the bags. It follows the
/// crafting log while nothing is under way, and looks at the recipe again while the page is in view.
/// </summary>
internal sealed class WorkbenchModule : IModule, IFrameObserver
{
    private readonly CoreContext core;
    private DateTime watchedUntil;

    public WorkbenchModule(CoreContext core)
    {
        this.core = core;
        Run = new WorkbenchRun(core);
        Preview = new WorkbenchPreview(core);
        Page = new CrafterPage(core, this);
    }

    public string Name => "Workbench";
    public WorkbenchRun Run { get; }
    public WorkbenchPreview Preview { get; }
    public CrafterPage Page { get; }
    public IActivity Activity => Run;
    public IFrameObserver Observer => this;
    public ICompactView CompactView => Page;

    /// <summary>The page is in view: the preview is worked out while it is (and a moment after).</summary>
    public void Watch() => watchedUntil = DateTime.UtcNow.AddSeconds(1);

    public void Observe()
    {
        if (!Services.ClientState.IsLoggedIn) return;
        // While anything runs, a crafter selects recipes in the log itself (this page's parts, an order's): the page keeps its own.
        if (!core.Activities.AnyActive && CraftingLog.SelectedRecipe() is var open and not 0 && open != core.Config.Workbench.Recipe)
        {
            core.Config.Workbench.Recipe = open;
            core.Config.Save();
        }
        if (DateTime.UtcNow < watchedUntil && !core.Activities.AnyActive) Preview.Refresh();
    }
}
