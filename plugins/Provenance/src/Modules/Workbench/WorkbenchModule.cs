using System;
using Provenance.Core;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Workbench.Data;
using Provenance.Modules.Workbench.Game;
using Provenance.Modules.Workbench.Logic;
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
    private readonly CraftingLogFollower follower = new();
    /// <summary>A recipe taken from the log waits this long before the settings are written, so clicking through the log writes once.</summary>
    private DateTime saveAt;
    private static readonly TimeSpan SaveAfter = TimeSpan.FromSeconds(3);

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
        var now = DateTime.UtcNow;
        if (saveAt != default && now >= saveAt)
        {
            saveAt = default;
            core.Config.Save();
        }
        if (!Services.ClientState.IsLoggedIn) return;
        // Only the player's own picks: a crafter selects recipes in the log itself while it runs (this page's parts, an
        // order's), and may leave the log on one of them when it ends (CraftingLogFollower).
        var busy = core.Activities.AnyActive;
        if (follower.Look(CraftingLog.SelectedRecipe(), busy) is { } picked && picked != core.Config.Workbench.Recipe)
        {
            core.Config.Workbench.Recipe = picked;
            saveAt = now + SaveAfter;
        }
        if (now < watchedUntil && !busy) Preview.Refresh();
    }
}
