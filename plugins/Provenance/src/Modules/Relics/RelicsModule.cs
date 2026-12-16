using System;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Relics.Data;
using Provenance.Modules.Relics.Game;
using Provenance.Modules.Relics.Logic;
using Provenance.Modules.Relics.UI;

namespace Provenance.Modules.Relics;

/// <summary>Read-only tool progress. The page never reads the journal or inventory itself.</summary>
internal sealed class RelicsModule : IModule, IFrameObserver
{
    private readonly CoreContext core;
    private readonly RelicObserver observer;

    public RelicsModule(CoreContext core)
    {
        this.core = core;
        observer = new RelicObserver(
            () => Services.ClientState.IsLoggedIn && Services.PlayerState.IsLoaded ? Services.PlayerState.ContentId : 0,
            Read, error => DebugLog.Write("relics", $"Progress read stopped: {error.GetType().Name}: {error.Message}"));
        Page = new RelicsPage(core, observer);
    }

    public static CatalogPart GameData => CatalogPart.Optional(RelicCatalogue.Read,
        error => DebugLog.Write("relics", $"Catalogue unavailable: {error.GetType().Name}: {error.Message}"));
    public string Name => "Relics";
    public RelicsPage Page { get; }
    public IActivity? Activity => null;
    public IFrameObserver Observer => this;

    public void Observe() => observer.Observe(core.Main.PageVisit(Page), Environment.TickCount64);

    private RelicSnapshot? Read()
    {
        var ticked = core.Config.Relics.Classes;
        if (ticked.Count == 0 || core.Plans.Catalog?.FindPart<RelicCatalogue>() is not { } relics || Services.Objects.LocalPlayer == null)
            return null;
        return RelicReader.Read(relics, ticked);
    }
}
