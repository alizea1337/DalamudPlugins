using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Logic.Run;
using Provenance.Core.Workers;
using Provenance.Modules.Levequests.Data;
using Provenance.Modules.Levequests.Game;
using Provenance.Modules.Levequests.Logic;
using Provenance.Modules.Levequests.Run;
using Provenance.Modules.Levequests.UI;
using static Provenance.Core.Logic.Text.Loc;
using Provenance.Core.Logic.Text;

namespace Provenance.Modules.Levequests;

/// <summary>
/// Delivery levequests for the crafting classes and Fisher: a page that reads the allowances, the journal, the counters'
/// unlocks and the bands, an offer on the Character page, and a run that does one leve from stock. It holds the leve's
/// hand-in items while a run is saved (<see cref="IReservationOwner"/>).
/// </summary>
internal sealed class LevequestsModule : IModule, IFrameObserver, IClassExperience, IReservationOwner
{
    private readonly CoreContext core;
    private ulong character;
    private DateTime nextRead;

    public LevequestsModule(CoreContext core)
    {
        this.core = core;
        Run = new LeveRun(core, this);
        Page = new LevequestsPage(core, this);
    }

    /// <summary>The delivery leves and their counters, read with the catalogue.</summary>
    public static CatalogPart GameData => CatalogPart.FromCatalog(LeveCatalogue.Read);

    public string Name => "Levequests";
    public LeveRun Run { get; }
    public LevequestsPage Page { get; }
    public IActivity Activity => Run;
    public ICompactView CompactView => Page;
    public IFrameObserver Observer => this;
    public IReservationOwner ReservationOwner => this;

    string IReservationOwner.Key => LeveRun.Owner;
    string IReservationOwner.Name => L("Levequests");

    /// <summary>Held items stay while a run is saved for this character and the item is one its leve asks for.</summary>
    public bool StillNeeds(Core.Logic.Inventory.ItemReservation entry)
    {
        if (Run.State is not { } state) return false;
        if (Catalogue?.Leve(state.Leve) is not { } leve) return true;
        return leve.Info.Slots.Any(s => s.ItemId == entry.ItemId);
    }

    private HashSet<string>? leveNames;
    private Dictionary<string, List<uint>>? levesByName;

    /// <summary>Every delivery leve's name in the client's language (plain), for reading the counter window.</summary>
    public IReadOnlySet<string> LeveNames => leveNames ??= Catalogue?.Leves.Select(l => GameText.Plain(l.Name)).Where(n => n.Length > 0).ToHashSet() ?? new HashSet<string>();

    /// <summary>The delivery leves with this name.</summary>
    public IReadOnlyList<uint> LevesNamed(string name)
    {
        levesByName ??= Catalogue?.Leves.GroupBy(l => GameText.Plain(l.Name)).ToDictionary(g => g.Key, g => g.Select(l => l.Info.Id).ToList());
        return levesByName?.GetValueOrDefault(GameText.Plain(name)) ?? (IReadOnlyList<uint>)Array.Empty<uint>();
    }

    /// <summary>When the current character came in (or the plugin started watching): the journal settles after it.</summary>
    public DateTime CharacterSince { get; private set; } = DateTime.UtcNow;

    /// <summary>The leve the page has picked to start (0: none), and the start check of it, read with the snapshot.</summary>
    public uint Picked { get; set; }

    /// <summary>The page class's leves a run can take now (level, counter, recipes), highest level first; read with the snapshot.</summary>
    public IReadOnlyList<LeveEntry> Pickable { get; private set; } = Array.Empty<LeveEntry>();
    public StartCheck? PickedCheck { get; private set; }
    public uint PickedCheckFor { get; private set; }
    /// <summary>What production would make for the picked leve's shortfall (null: nothing short, or not read yet).</summary>
    public ProductionPreview? PickedProduction { get; private set; }
    private DateTime nextProduction;

    /// <summary>What the page asked the run to do, done on the framework thread at the next frame.</summary>
    private Func<string?>? request;

    /// <summary>The reason the last request couldn't be done (shown on the page), or null.</summary>
    public string? RequestRefused { get; private set; }

    public void StartPicked(uint leve) => request = () => Run.Start(leve);
    public void ContinueRun() => request = Run.Continue;
    /// <summary>Runs every leve of the band the class can do.</summary>
    public void StartBand(uint job, int band) => request = () => Run.StartBand(job, band);
    /// <summary>Opens the next locked counter of the page's class.</summary>
    public void UnlockNext(CounterStatus? next) => request = () => Run.StartUnlock(next, id => Catalogue?.QuestName(id) ?? "", core.Config.Levequests.Job);
    /// <summary>Takes the player to the giver of a battle counter's quest.</summary>
    public void VisitGiver(CounterStatus status) => request = () => Run.StartVisit(status);
    public void ForgetRun() => request = () => { Run.Forget(); return null; };
    public void StopRun() => request = () => { Run.Stop(L("Stopped.")); return null; };

    /// <summary>When the last refusal was given: the page shows it for a while.</summary>
    public DateTime RequestRefusedAt { get; private set; }

    /// <summary>The latest reading of the game (about once a second while the window is open), or null.</summary>
    public LeveSnapshot? Snapshot { get; private set; }

    public LeveCatalogue? Catalogue => core.Plans.Catalog?.Part<LeveCatalogue>();

    /// <summary>
    /// The leves the saved band run is likely to take after its current one (<see cref="LeveRunView.Upcoming"/>), for the
    /// compact card; read with the snapshot, empty for a single leve or an unlock.
    /// </summary>
    public IReadOnlyList<LeveEntry> RunUpcoming { get; private set; } = Array.Empty<LeveEntry>();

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
            CharacterSince = DateTime.UtcNow;
            Snapshot = null;
            Pickable = Array.Empty<LeveEntry>();
            Picked = 0;
            RunUpcoming = Array.Empty<LeveEntry>();
            nextRead = default;
        }
        if (request is { } asked)
        {
            request = null;
            RequestRefused = who == 0 ? L("Log in first.") : asked();
            RequestRefusedAt = DateTime.UtcNow;
        }
        if (who == 0 || !core.Main.IsOpen || DateTime.UtcNow < nextRead || Catalogue is not { } catalogue) return;
        nextRead = DateTime.UtcNow.AddSeconds(1);
        var shown = DateTime.UtcNow - PageShown < TimeSpan.FromSeconds(2);
        Snapshot = LeveReader.Read(who, catalogue, core.Config.Levequests.Job, shown, core.Config.Levequests.LargeScale);
        RunUpcoming = !Run.Unlocking && Run.State is { Band: > 0 } band && Snapshot is { } now ? Upcoming(catalogue, now, band) : Array.Empty<LeveEntry>();
        PickedCheck = shown && catalogue.Leve(Picked) is { } picked ? Run.CheckStart(picked.Info, LeveGame.InJournal(Picked) ? 1 : picked.Info.Sets) : null;
        if (PickedCheckFor != Picked || PickedCheck is not { Producible: true }) { PickedProduction = null; nextProduction = default; }
        PickedCheckFor = Picked;
        // The planner runs every few seconds at most, only while the page shows a leve the bags are short for.
        if (PickedCheck is { Producible: true } && catalogue.Leve(Picked) is { } shortLeve && DateTime.UtcNow >= nextProduction)
        {
            nextProduction = DateTime.UtcNow.AddSeconds(3);
            var sets = LeveGame.InJournal(Picked) ? 1 : shortLeve.Info.Sets;
            PickedProduction = Run.Shortfall(shortLeve.Info, sets) is { } items ? LevePreparation.Preview(core, items) : null;
        }
        if (shown && Snapshot is { } read)
        {
            var job = read.Job;
            var level = read.Levels.GetValueOrDefault(job);
            var books = new Dictionary<uint, bool>();
            Pickable = catalogue.Leves.Where(l => l.Info.Job == job
                    && LeveDoable.Of(new LeveListing(l.Info, l.Listing.Counter), level, read.Access, _ => LeveReader.Recipe(l, books), core.Config.Levequests.LargeScale) == LeveDoability.Doable)
                .OrderByDescending(l => l.Info.Level).ThenBy(l => l.Name).ToList();
        }
    }

    /// <summary>The band run's likely next leves from this reading: the same rules and budget as its own pick, without the bags.</summary>
    private IReadOnlyList<LeveEntry> Upcoming(LeveCatalogue catalogue, LeveSnapshot snapshot, LeveRunState state)
    {
        var settings = core.Config.Levequests;
        var plan = core.Plans.Profile?.LevelPlan;
        var target = plan != null && plan.Job == state.Job ? plan.Target : 0;
        var journal = snapshot.Journal.Select(e => e.Leve).ToList();
        var spendable = LeveRunView.SpendableAfter(state, snapshot.Allowances, settings.Reserve, journal.Any(j => j.Id == state.Leve));
        var books = new Dictionary<uint, bool>();
        return LeveRunView.Upcoming(state.Job, state.Band, snapshot.Levels.GetValueOrDefault(state.Job), target, catalogue.Listings, snapshot.Access,
                leve => LeveReader.Recipe(catalogue.Leve(leve.Id), books), journal, spendable, settings.LargeScale, state.FinishedLeves.Append(state.Leve).ToHashSet())
            .Select(l => catalogue.Leve(l.Id)).OfType<LeveEntry>().ToList();
    }

    public ExperienceActivity? ForClass(uint job, int level)
    {
        if (Snapshot is not { } snapshot || snapshot.Character != Services.PlayerState.ContentId || Catalogue is not { } catalogue) return null;
        var books = new Dictionary<uint, bool>();
        return LeveOffer.Available(job, level, catalogue.Listings, snapshot.Access, leve => LeveReader.Recipe(catalogue.Leve(leve.Id), books),
                snapshot.Allowances, core.Config.Levequests.Reserve, snapshot.Journal.Select(e => e.Leve), core.Config.Levequests.LargeScale)
            ? new(NextLeveText(catalogue, snapshot, job, level, books), Page, false) : null;
    }

    /// <summary>The offer's line: the leve with the most experience per allowance in the class's band, with its experience as an estimate.</summary>
    private string NextLeveText(LeveCatalogue catalogue, LeveSnapshot snapshot, uint job, int level, Dictionary<uint, bool> books)
    {
        var band = LeveBands.BandOf(level);
        var best = LeveChoice.ByExperience(catalogue.Listings.Where(l => l.Leve.Job == job && LeveDoable.InBand(l.Leve, band)
                && LeveDoable.Of(l, level, snapshot.Access, leve => LeveReader.Recipe(catalogue.Leve(leve.Id), books), core.Config.Levequests.LargeScale) == LeveDoability.Doable)
            .Select(l => l.Leve)).FirstOrDefault();
        // No allowances to spend: only a leve of the class already in the journal makes the offer, so it is named.
        // The same rule as the band run's (LeveBandRun.Adoptable): only a leve it would take over is named.
        if (snapshot.Allowances - core.Config.Levequests.Reserve <= 0
            && snapshot.Journal.FirstOrDefault(j => j.Leve.Job == job && catalogue.Leve(j.Leve.Id) is { } e
                && LeveBandRun.Adoptable(e.Info, band, level, core.Config.Levequests.LargeScale, leve => LeveReader.Recipe(catalogue.Leve(leve.Id), books))) is { } held)
            return L($"Levequests: finish {held.Name} from your journal (no allowance needed).");
        if (best == null || catalogue.Leve(best.Id) is not { } entry) return L("Do levequests with this class.");
        // The sheet's experience for every set; the game may give less to a character above the leve's level (not checked yet).
        return L($"Levequests: next {entry.Name}, about {best.Exp * (uint)best.Sets:N0} EXP (an estimate).");
    }
}
