using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Tribes.Data;
using Provenance.Modules.Tribes.Run;

namespace Provenance.Modules.Tribes;

/// <summary>The allied societies (Tribes) as a module: it owns the day's plan and the run and plugs them into the core.</summary>
internal sealed class TribesModule : IModule
{
    public TribesModule(Plugin plugin)
    {
        Planning = new TribePlanning(plugin);
        Loop = new TribeRun(plugin);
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
}
