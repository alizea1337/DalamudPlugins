using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Logic.Diagnostics;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Tribes.Data;
using Provenance.Modules.Tribes.Run;
using Provenance.Modules.Tribes.UI;

namespace Provenance.Modules.Tribes;

/// <summary>The allied societies (Tribes) as a module: it owns the day's plan and the run and plugs them into the core.</summary>
internal sealed class TribesModule : IModule, IFrameObserver
{
    private readonly Plugin plugin;

    public TribesModule(Plugin plugin)
    {
        this.plugin = plugin;
        Planning = new TribePlanning(plugin);
        Loop = new TribeRun(plugin);
        ReportSection = new TribesReport(plugin);
        CompactView = new TribeCompact(plugin);
        PlanSection = new TribePlanSection(plugin);
    }

    /// <summary>The day's allied society plan (for the pages and the run).</summary>
    public TribePlanning Planning { get; }

    /// <summary>The allied society run.</summary>
    public TribeRun Loop { get; }

    /// <summary>
    /// The allied societies' game data: a part of the catalogue that is read on its own once the catalogue is ready
    /// (asked of a catalogue as <c>catalog.Tribes()</c> and <c>catalog.TribesRead()</c>).
    /// </summary>
    public static CatalogPart GameData => CatalogPart.Of(() => new TribeCatalog(), later: part => part.ReadLater());

    public string Name => "Tribes";
    public IActivity Activity => Loop;
    public IFrameObserver Observer => this;
    public IReportSection ReportSection { get; }
    public ICompactView CompactView { get; }
    public IPlanSection PlanSection { get; }

    /// <summary>
    /// Every frame: a society giver's list of dailies, when open, is compared with the offers worked out for today;
    /// then the watch over society quests done by hand.
    /// </summary>
    public void Observe()
    {
        Game.Tribes.Observe(plugin.Plans.Catalog?.Tribes());
        Game.QuestWatch.Observe(plugin);
    }
}
