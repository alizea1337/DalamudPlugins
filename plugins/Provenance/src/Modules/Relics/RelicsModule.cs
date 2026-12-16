using System;
using Provenance.Core;
using Provenance.Core.Data;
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
    private ulong character;
    private DateTime nextRead;
    private volatile RelicSnapshot? snapshot;

    public RelicsModule(CoreContext core)
    {
        this.core = core;
        Page = new RelicsPage(core, this);
    }

    public static CatalogPart GameData => CatalogPart.Of(RelicCatalogue.Read);
    public string Name => "Relics";
    public RelicsPage Page { get; }
    public IActivity? Activity => null;
    public IFrameObserver Observer => this;
    public DateTime PageShown { get; set; }
    public bool LoggedIn => character != 0;
    // An earlier observer can fail before we get a turn. Don't keep displaying old stock in that case.
    public RelicSnapshot? Snapshot => snapshot is { } current && DateTime.UtcNow < nextRead.AddSeconds(2) ? current : null;

    public void Observe()
    {
        try { Refresh(); }
        catch
        {
            snapshot = null;
            throw;
        }
    }

    private void Refresh()
    {
        var who = Services.ClientState.IsLoggedIn && Services.PlayerState.IsLoaded ? Services.PlayerState.ContentId : 0;
        var now = DateTime.UtcNow;
        var shown = core.Main.IsOpen && now - PageShown < TimeSpan.FromSeconds(2);
        if (character != who)
        {
            character = who;
            snapshot = null;
            // The first frames after login can have an empty journal even with a loaded player.
            nextRead = now.AddSeconds(3);
        }
        if (!shown || who == 0 || Services.Objects.LocalPlayer == null || core.Plans.Catalog is not { } catalog)
        {
            snapshot = null;
            return;
        }
        if (now < nextRead) return;
        nextRead = now.AddSeconds(1);
        snapshot = RelicReader.Read(catalog.Part<RelicCatalogue>());
    }
}
