using System;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Diadem.Data;
using Provenance.Modules.Diadem.Run;
using Provenance.Modules.Diadem.UI;

namespace Provenance.Modules.Diadem;

internal sealed class DiademModule : IModule, IFrameObserver
{
    private DateTime checkAfter;
    public DiademModule(CoreContext core)
    {
        Run = new(core);
        Page = new(core, this);
    }

    public static CatalogPart ShopData => CatalogPart.FromCatalog(RestorationShop.Read);
    public static CatalogPart SupplyData => CatalogPart.FromCatalog(RestorationSupplies.Read);
    public DiademRun Run { get; }
    public DiademPage Page { get; }
    public string Name => "Diadem";
    public IActivity Activity => Run;
    public ICompactView CompactView => Page;
    public IFrameObserver Observer => this;
    public int? Scrips { get; private set; }
    public ulong CurrentCharacter { get; private set; }

    public void Observe()
    {
        var character = Services.ClientState.IsLoggedIn && Services.PlayerState.IsLoaded ? Services.PlayerState.ContentId : 0;
        if (CurrentCharacter != character) { Scrips = null; checkAfter = default; CurrentCharacter = character; }
        if (character == 0) return;
        var now = DateTime.UtcNow;
        if (now < checkAfter) return;
        Scrips = Run.Scrips;
        checkAfter = now.AddSeconds(2);
    }
}
