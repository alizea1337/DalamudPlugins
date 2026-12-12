using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Logic.Diagnostics;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Cosmic.Data;
using Provenance.Modules.Cosmic.Run;
using Provenance.Modules.Cosmic.Logic;
using Provenance.Modules.Cosmic.UI;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Cosmic;

/// <summary>
/// Cosmic Exploration as a module: it owns the plan, the mission loop and the page, and plugs them into the core.
/// The module's own classes get the core object and this one, for their siblings.
/// </summary>
internal sealed class CosmicModule : IModule, IFrameObserver, IClassExperience
{
    private readonly CoreContext core;
    private CosmicPage? page;

    public CosmicModule(CoreContext core)
    {
        this.core = core;
        ToolJournal = new(core.Config);
        Planner = new CosmicPlanner(core, ToolJournal);
        Loop = new CosmicRun(core, this, core.Angler);
        ReportSection = new CosmicReport(core, this);
        CompactView = new CosmicCompact(core, this);
        PlanSection = new CosmicPlanSection(core, this);
        SelfCheck = new CosmicChecks(core);
    }

    /// <summary>The Cosmic Exploration plan: per ticked crafter, the missions it reliably golds.</summary>
    public CosmicPlanner Planner { get; }

    /// <summary>The Cosmic Exploration mission loop.</summary>
    public CosmicRun Loop { get; }

    /// <summary>The Cosmic Exploration page, made when it is first asked for: <c>Plugin.cs</c> does, where it lists the window's pages.</summary>
    public CosmicPage Page => page ??= new CosmicPage(core, this);

    /// <summary>
    /// Cosmic Exploration's game data, read along with the catalogue (asked of a catalogue as <c>catalog.Cosmic()</c>).
    /// </summary>
    public static CatalogPart GameData => CatalogPart.FromCatalog(CosmicExchange.Read);

    public ExperienceActivity? ForClass(uint job, int level)
        => job is >= 8 and <= 18 && level >= CosmicGoals.FirstLevel && Game.Cosmic.Newest is { } planet
            ? new(L($"Take stellar missions on {planet.Name()} with this class."), Page, false) : null;

    public string Name => "Cosmic";
    public IActivity Activity => Loop;
    public IFrameObserver Observer => this;
    public Game.CosmicToolJournal ToolJournal { get; }
    public void Observe()
    {
        Planner.ObserveCharacter();
        var settings = core.Config.Cosmic;
        if (!settings.Selection.MasteryImported && !Game.StellarPlayer.LoggedOut && Game.StellarPlayer.PlayerLoaded
            && Planner.CurrentCharacter != 0 && core.Plans.Catalog is { } catalog
            && settings.Selection.ImportMastery(Planner.CurrentCharacter, catalog.Cosmic().Missions, settings.Records))
            core.Config.Save();
        ToolJournal.Observe(Planner.CurrentCharacter);
        Planner.ObserveClassPreview(ToolJournal.Live);
        Planner.ObserveSelection();
        SettleTicks();
    }

    private System.DateTime nextSettle;

    /// <summary>
    /// "Selected missions" ticks set off the planet are settled the first time the game says which missions are on gold
    /// (about every two seconds while some wait), before a gold earned by hand could blur which they were.
    /// </summary>
    private void SettleTicks()
    {
        var selection = core.Config.Cosmic.Selection;
        if (selection.TickedBeforeKnown.Count == 0 || System.DateTime.UtcNow < nextSettle) return;
        nextSettle = System.DateTime.UtcNow.AddSeconds(2);
        if (!Game.Cosmic.MissionReadable) return;
        var before = selection.TickedBeforeKnown.Count;
        selection.Settle(id => Planner.DoneInFull(id));
        if (selection.TickedBeforeKnown.Count != before) core.Config.Save();
    }
    public IReportSection ReportSection { get; }
    public ICompactView CompactView { get; }
    public IPlanSection PlanSection { get; }
    public ISelfCheckPart SelfCheck { get; }
}
