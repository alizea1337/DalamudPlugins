using System;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Diadem.Data;
using Provenance.Modules.Diadem.Run;
using Provenance.Modules.Diadem.UI;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Diadem;

internal sealed class DiademModule : IModule, IFrameObserver
{
    private DateTime checkAfter;
    private readonly CoreContext core;
    private DiademOrder? order;
    private IActivity? owner;
    public DiademModule(CoreContext core)
    {
        this.core = core;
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

    public DiademOrder GatherFor(IActivity activity, DiademRequest request)
    {
        if (!Services.Framework.IsInFrameworkUpdateThread || core.Activities.Current != activity || !activity.Working)
            return new(L("The expedition is no longer running."));
        if (order?.Result == DiademResult.Working) return new(Run.BusyMessage);
        if (!Stock.BagsReady()) return new(L("Wait for your bags to finish loading."));
        var trip = new DiademRun(core, activity);
        if (trip.Start(request) is { } why) return new(why);
        owner = activity;
        return order = new(request, trip);
    }

    public void Observe()
    {
        if (order?.Result == DiademResult.Working && (owner != core.Activities.Current || owner is not { Working: true }))
            order.Stop(now: true);
        var character = Services.ClientState.IsLoggedIn && Services.PlayerState.IsLoaded ? Services.PlayerState.ContentId : 0;
        Run.Scores.Observe(character, core.Plans.Catalog?.Part<RestorationSupplies>().Tiers, !core.Activities.AnyActive);
        if (CurrentCharacter != character) { Scrips = null; checkAfter = default; CurrentCharacter = character; }
        if (character == 0) return;
        var now = DateTime.UtcNow;
        if (now < checkAfter) return;
        Scrips = Run.Scrips;
        checkAfter = now.AddSeconds(2);
    }
}
