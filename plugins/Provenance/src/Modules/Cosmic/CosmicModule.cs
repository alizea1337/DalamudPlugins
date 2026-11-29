using Provenance.Core;
using Provenance.Core.Game.Fishing;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Cosmic.Data;
using Provenance.Modules.Cosmic.Run;

namespace Provenance.Modules.Cosmic;

/// <summary>Cosmic Exploration as a module: it owns the plan and the mission loop and plugs them into the core.</summary>
internal sealed class CosmicModule : IModule
{
    public CosmicModule(Plugin plugin, Angler angler)
    {
        Planner = new CosmicPlanner(plugin);
        Loop = new CosmicRun(plugin, angler);
    }

    /// <summary>The Cosmic Exploration plan: per ticked crafter, the missions it reliably golds.</summary>
    public CosmicPlanner Planner { get; }

    /// <summary>The Cosmic Exploration mission loop.</summary>
    public CosmicRun Loop { get; }

    public string Name => "Cosmic";
    public IActivity Activity => Loop;
}
