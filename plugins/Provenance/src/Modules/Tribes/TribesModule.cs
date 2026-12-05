using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Logic.Diagnostics;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Tribes.Data;
using Provenance.Modules.Tribes.Run;
using Provenance.Modules.Tribes.UI;

namespace Provenance.Modules.Tribes;

/// <summary>
/// The allied societies (Tribes) as a module: it owns the day's plan, the run and the page, and plugs them into the
/// core. The module's own classes get the core object and this one, for their siblings.
/// </summary>
internal sealed class TribesModule : IModule, IFrameObserver
{
    private readonly CoreContext core;
    private TribesPage? page;

    public TribesModule(CoreContext core)
    {
        this.core = core;
        Planning = new TribePlanning(core, this);
        Loop = new TribeRun(core, this);
        ReportSection = new TribesReport(core, this);
        CompactView = new TribeCompact(core, this);
        PlanSection = new TribePlanSection(core, this);
    }

    public ISelfCheckPart SelfCheck { get; } = new TribeChecks();

    /// <summary>The day's allied society plan (for the pages and the run).</summary>
    public TribePlanning Planning { get; }

    /// <summary>The allied society run.</summary>
    public TribeRun Loop { get; }

    /// <summary>The Tribes page, made when it is first asked for: <c>Plugin.cs</c> does, where it lists the window's pages.</summary>
    public TribesPage Page => page ??= new TribesPage(core, this);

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
        Game.Tribes.Observe(core.Plans.Catalog?.Tribes());
        Game.QuestWatch.Observe(core);
    }
}
