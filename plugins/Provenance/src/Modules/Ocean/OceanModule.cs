using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Ocean.Data;
using Provenance.Modules.Ocean.Run;
using Provenance.Modules.Ocean.UI;

namespace Provenance.Modules.Ocean;

internal sealed class OceanModule : IModule, IFrameObserver
{
    public OceanModule(CoreContext core)
    {
        Run = new OceanRun(core);
        Page = new OceanPage(core, Run);
    }

    public static CatalogPart GameData => CatalogPart.FromCatalog(catalog => OceanData.Read(catalog.Gather));
    public string Name => "Ocean";
    public OceanRun Run { get; }
    public OceanPage Page { get; }
    public IActivity Activity => Run;
    public ICompactView CompactView => Page;
    public IFrameObserver Observer => this;
    public ISelfCheckPart SelfCheck { get; } = new OceanChecks();
    public void Observe() => Page.ObserveAchievements();
}
