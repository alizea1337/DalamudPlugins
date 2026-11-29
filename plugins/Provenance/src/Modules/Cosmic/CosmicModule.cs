using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game.Fishing;
using Provenance.Core.Logic.Diagnostics;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Cosmic.Data;
using Provenance.Modules.Cosmic.Run;
using Provenance.Modules.Cosmic.UI;

namespace Provenance.Modules.Cosmic;

/// <summary>Cosmic Exploration as a module: it owns the plan and the mission loop and plugs them into the core.</summary>
internal sealed class CosmicModule : IModule
{
    public CosmicModule(Plugin plugin, Angler angler)
    {
        Planner = new CosmicPlanner(plugin);
        Loop = new CosmicRun(plugin, angler);
        ReportSection = new CosmicReport(plugin);
        CompactView = new CosmicCompact(plugin);
        PlanSection = new CosmicPlanSection(plugin);
    }

    /// <summary>The Cosmic Exploration plan: per ticked crafter, the missions it reliably golds.</summary>
    public CosmicPlanner Planner { get; }

    /// <summary>The Cosmic Exploration mission loop.</summary>
    public CosmicRun Loop { get; }

    /// <summary>
    /// Cosmic Exploration's game data, read along with the catalogue (asked of a catalogue as <c>catalog.Cosmic()</c>).
    /// </summary>
    public static CatalogPart GameData => CatalogPart.Of(CosmicData.Build);

    public string Name => "Cosmic";
    public IActivity Activity => Loop;
    public IReportSection ReportSection { get; }
    public ICompactView CompactView { get; }
    public IPlanSection PlanSection { get; }
}
