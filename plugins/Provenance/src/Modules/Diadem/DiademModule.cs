using System;
using System.Collections.Generic;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Logic.Diagnostics;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Diadem.Data;
using Provenance.Modules.Diadem.Game;
using Provenance.Modules.Diadem.Logic;
using Provenance.Modules.Diadem.Run;
using Provenance.Modules.Diadem.UI;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Diadem;

internal sealed class DiademModule : IModule, IFrameObserver, ISelfCheckPart, IDiademSupply
{
    private DateTime checkAfter;
    private readonly CoreContext core;
    private DiademOrder? order;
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
    public ISelfCheckPart SelfCheck => this;
    public string Feature => "The Diadem";

    public IEnumerable<CheckItem> Check()
    {
        var tiers = RestorationSupplies.ReadTiers();
        for (uint job = 8; job <= 18; job++)
        {
            var what = $"Skyward achievements for class {job}";
            yield return tiers.ContainsKey(job) ? CheckItem.Ok(Feature, CheckKind.Data, what)
                : CheckItem.Broken(Feature, CheckKind.Data, what, "the achievement data could not be read",
                    "the skyward score for this class cannot be checked");
        }
    }
    public int? Scrips { get; private set; }
    public ulong CurrentCharacter { get; private set; }

    public string? Refusal(DiademRequest request)
    {
        if (core.Plans.Catalog is not { } catalog) return L("The game data is still loading.");
        var item = request.Inspected ? DiademInspection.RawFor(request.ItemId) : request.ItemId;
        var data = catalog.Part<DiademResources>();
        return SkysteelRoute.For(request, data.RelicPoints, catalog.ItemName) != null ? null : DiademNodes.Refusal(data.Unconfirmed, item);
    }

    public DiademOrder GatherFor(IActivity activity, DiademRequest request)
    {
        bool Owned() => core.Activities.Current == activity && activity.Working;
        if (!Services.Framework.IsInFrameworkUpdateThread || !Owned())
            return new(L("The expedition is no longer running."), DiademResult.Interrupted);
        order?.Observe(DateTime.UtcNow);
        if (order?.Result == DiademResult.Working) return new(Run.BusyMessage);
        var trip = new DiademRun(core, activity);
        return order = new(request, trip, Owned, Stock.BagsReady, () => trip.Start(request));
    }

    public void Observe()
    {
        order?.Observe(DateTime.UtcNow);
        if (order is { Result: not DiademResult.Working }) order = null;
        var character = Services.ClientState.IsLoggedIn && Services.PlayerState.IsLoaded ? Services.PlayerState.ContentId : 0;
        Run.Scores.Observe(character, core.Plans.Catalog?.Part<RestorationSupplies>().Tiers,
            !core.Activities.AnyActive, core.Config.Diadem.SkywardClasses);
        if (CurrentCharacter != character) { Scrips = null; checkAfter = default; CurrentCharacter = character; }
        if (character == 0) return;
        var now = DateTime.UtcNow;
        if (now < checkAfter) return;
        Scrips = Run.Scrips;
        checkAfter = now.AddSeconds(2);
    }
}
