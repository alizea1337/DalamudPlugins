using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Levequests.Data;
using Provenance.Modules.Levequests.Game;
using Provenance.Modules.Levequests.Logic;
using Provenance.Modules.Levequests.Run;
using Provenance.Modules.Levequests.UI;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Levequests;

/// <summary>
/// Delivery levequests for the crafting classes and Fisher: for now a page that reads the allowances, the journal, the
/// counters' unlocks and the bands, and an offer on the Character page. The run comes later.
/// </summary>
internal sealed class LevequestsModule : IModule, IFrameObserver, IClassExperience
{
    private readonly CoreContext core;
    private ulong character;
    private DateTime nextRead;

    public LevequestsModule(CoreContext core)
    {
        this.core = core;
        Page = new LevequestsPage(core, this);
    }

    /// <summary>The delivery leves and their counters, read with the catalogue.</summary>
    public static CatalogPart GameData => CatalogPart.FromCatalog(LeveCatalogue.Read);

    public string Name => "Levequests";
    public LeveRun Run { get; } = new();
    public LevequestsPage Page { get; }
    public IActivity Activity => Run;
    public IFrameObserver Observer => this;

    /// <summary>The latest reading of the game (about once a second while the window is open), or null.</summary>
    public LeveSnapshot? Snapshot { get; private set; }

    public LeveCatalogue? Catalogue => core.Plans.Catalog?.Part<LeveCatalogue>();

    /// <summary>When the page was last drawn: the band list is only built while it is shown.</summary>
    public DateTime PageShown { get; set; }

    /// <summary>The page's class changed: read again on the next frame.</summary>
    public void ReadSoon() => nextRead = default;

    public void Observe()
    {
        var who = Services.ClientState.IsLoggedIn && Services.PlayerState.IsLoaded ? Services.PlayerState.ContentId : 0;
        if (character != who)
        {
            character = who;
            Snapshot = null;
            nextRead = default;
        }
        if (who == 0 || !core.Main.IsOpen || DateTime.UtcNow < nextRead || Catalogue is not { } catalogue) return;
        nextRead = DateTime.UtcNow.AddSeconds(1);
        Snapshot = LeveReader.Read(who, catalogue, core.Config.Levequests.Job, DateTime.UtcNow - PageShown < TimeSpan.FromSeconds(2));
    }

    public ExperienceActivity? ForClass(uint job, int level)
    {
        if (Snapshot is not { } snapshot || snapshot.Character != Services.PlayerState.ContentId || Catalogue is not { } catalogue) return null;
        var books = new Dictionary<uint, bool>();
        return LeveOffer.Available(job, level, catalogue.Listings, snapshot.Access, leve => LeveReader.Recipe(catalogue.Leve(leve.Id), books),
                snapshot.Allowances, core.Config.Levequests.Reserve, snapshot.Journal.Select(e => e.Leve))
            ? new(L("Do levequests with this class."), Page, false) : null;
    }
}
