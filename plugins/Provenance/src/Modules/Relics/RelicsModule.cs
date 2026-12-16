using System;
using System.Linq;
using System.Threading;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Relics.Data;
using Provenance.Modules.Relics.Game;
using Provenance.Modules.Relics.Logic;
using Provenance.Modules.Relics.Run;
using Provenance.Modules.Relics.UI;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Relics;

/// <summary>Journal reads, inventory reads and page requests all run on the framework thread.</summary>
internal sealed class RelicsModule : IModule, IFrameObserver, IReservationOwner
{
    private readonly CoreContext core;
    private readonly RelicObserver observer;
    private Action? request;

    public RelicsModule(CoreContext core)
    {
        this.core = core;
        SelfCheck = new RelicChecks(core);
        Run = new RelicRun(core);
        observer = new RelicObserver(
            () => Run.Character, Read, error => DebugLog.Write("relics", $"Progress read stopped: {error.GetType().Name}"));
        Page = new RelicsPage(core, observer, this);
    }

    public static CatalogPart GameData => CatalogPart.Optional(RelicCatalogues.Read,
        error => DebugLog.Write("relics", $"Catalogue unavailable: {error.GetType().Name}: {error.Message}"));
    public string Name => "Relics";
    public RelicsPage Page { get; }
    public RelicRun Run { get; }
    public IActivity Activity => Run;
    public ISelfCheckPart SelfCheck { get; }
    public IReservationOwner ReservationOwner => this;
    string IReservationOwner.Key => RelicExchange.Owner;
    string IReservationOwner.Name => L("Relics");
    public bool StillNeeds(Core.Logic.Inventory.ItemReservation entry)
    {
        if (RelicRunState.ForReservation(core.Config.Reservations, core.Config.RelicRuns, entry) is not { } saved) return false;
        if (core.Plans.Catalog?.FindPart<RelicCatalogues>()?.For(saved.Series) is not { } data) return true;
        return data.Lines.TryGetValue(saved.Job, out var line) && line.Stages.Any(s => s.Quest == saved.Quest
            && s.Previous == saved.Previous && s.Tool == saved.Tool && saved.StillNeeds(entry, s));
    }
    public IFrameObserver Observer => this;

    public void Request(Action action)
    {
        var who = Run.Character;
        request = () => { if (who != 0 && who == Run.Character) action(); };
    }

    public void Observe()
    {
        Run.ObserveCharacter();
        Run.ObservePurchase(Environment.TickCount64);
        Interlocked.Exchange(ref request, null)?.Invoke();
        observer.Observe(core.Main.PageVisit(Page), Environment.TickCount64);
    }

    private RelicSnapshot? Read()
    {
        var ticked = core.Config.Relics.Classes;
        if (ticked.Count == 0 || core.Plans.Catalog?.FindPart<RelicCatalogues>()?.For(Run.Series) is not { } relics || Services.Objects.LocalPlayer == null)
            return null;
        return Run.Progress(relics);
    }
}
