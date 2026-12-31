using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Logic.Diagnostics;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Logbook.Game;
using Provenance.Modules.Logbook.Logic;
using Provenance.Modules.Logbook.Run;
using Provenance.Modules.Logbook.UI;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Logbook;

internal sealed class LogbookModule : IModule, IFrameObserver
{
    private readonly CoreContext core;
    private readonly Dictionary<LogKind, ILogDiscipline> disciplines;
    private readonly Dictionary<LogKind, LogProgress> snapshots = [];
    private readonly Dictionary<LogKind, DateTime> readAfter = [];
    private LogScan? scan;
    private LogKind scanning, watched;
    private DateTime visibleUntil;
    private ulong character;
    private int added;

    private readonly Func<FishGuideVoyage, string?> startVoyage;

    public LogbookModule(CoreContext core, Func<FishGuideVoyage, string?> startVoyage)
    {
        this.core = core;
        this.startVoyage = startVoyage;
        Hunting = new(core);
        disciplines = new()
        {
            [LogKind.Crafting] = new CraftingLog(core),
            [LogKind.Gathering] = new GatheringLog(core),
            [LogKind.Fishing] = new FishingLog(core),
            [LogKind.Hunting] = Hunting,
        };
        Run = new(core, disciplines);
        Page = new(core, this);
        ReportSection = new LogbookReport(core, Run);
    }

    public string Name => "Logbook";
    public HuntingLog Hunting { get; }
    public ISelfCheckPart SelfCheck => Hunting;
    public LogbookPage Page { get; }
    public LogbookRun Run { get; }
    public IActivity Activity => Run;
    public IReportSection ReportSection { get; }
    public IFrameObserver Observer => this;
    public ICompactView CompactView => Page;
    public IPlanSection PlanSection => Page;
    public bool LoggedIn => character != 0;

    /// <summary>Hands the missing voyage entries to the expedition with the character's current Fish Guide.</summary>
    public string? StartVoyage()
    {
        if (!LogbookCharacter.Ready || character != Services.PlayerState.ContentId)
            return L("Wait for your Fish Guide to finish loading.");
        if (Preview(LogKind.Fishing) is not { MissingElsewhere: > 0 } progress)
            return L("There are no known missing voyage fish.");
        var missing = new HashSet<uint>();
        foreach (var entry in progress.Missing)
            if (entry.Expedition != null && FishingLog.RecordedFish(entry.Id) == false) missing.Add(entry.Id);
        return missing.Count == 0 ? L("Those voyage fish are already in your Fish Guide.") :
            startVoyage(new(missing, FishingLog.RecordedFish, ownsRod =>
                new FishGuideCatches(core, disciplines[LogKind.Crafting].Recorded, Run.GearBlocker, ownsRod)));
    }

    public string? StartHunt(HuntingView view, HuntingTarget target, HuntingArea area, bool fight)
    {
        if (Run.Active) return Run.BusyMessage;
        if (!LogbookCharacter.Ready || character != Services.PlayerState.ContentId)
            return L("Wait for your character to finish loading.");
        return Hunting.Pick(view, target, area, fight) ?? Run.Start(LogKind.Hunting);
    }

    /// <summary>Every target of the book's current rank the job can hunt, one after another.</summary>
    public string? StartHuntAll(HuntingView view)
    {
        if (Run.Active) return Run.BusyMessage;
        if (!LogbookCharacter.Ready || character != Services.PlayerState.ContentId)
            return L("Wait for your character to finish loading.");
        return Hunting.PickAll(view) ?? Run.Start(LogKind.Hunting);
    }

    public void Watch(LogKind kind)
    {
        watched = kind;
        visibleUntil = DateTime.UtcNow.AddSeconds(1);
    }

    public LogProgress? Preview(LogKind kind) => snapshots.GetValueOrDefault(kind);

    /// <summary>Reads a log again at the next look (its entries changed, e.g. voyages left out).</summary>
    public void Rescan(LogKind kind)
    {
        snapshots.Remove(kind);
        readAfter.Remove(kind);
        if (scanning == kind) scan = null;
    }

    private LogNeedScan? needScan;
    private IReadOnlyList<LogNeed> needs = [];
    private DateTime needsAgain;
    private string needsFor = "";
    private const double NeedsMillisecondsPerFrame = 2;

    /// <summary>What the picked jobs' missing crafting entries need that a run can't get, less what is at hand.</summary>
    public IReadOnlyList<(LogNeed Need, int Short)> Needs { get; private set; } = [];

    /// <summary>A few entries a frame while the crafting log is on screen and no run works; the whole list again every minute.</summary>
    private void ScanNeeds(LogProgress progress, DateTime now)
    {
        var picked = string.Join(",", core.Config.LogbookCraftJobs);
        if (picked != needsFor) { needsFor = picked; needs = []; Needs = []; needScan = null; needsAgain = default; }
        if (needScan == null)
        {
            if (now < needsAgain || core.Plans.Catalog is not { } catalog) return;
            if (Stock.ForRecipes(core.Config) is not { } stock) return;
            // Bait too is planned as if none were at hand: what is, is taken off with the rest.
            var spent = new Dictionary<uint, long>();
            var options = core.Plans.OptionsForOwnRun(catalog, spent) with { BaitOnHand = _ => 0 };
            var held = new LogNeedStock(stock.Available, (item, amount) => core.Plans.CountScrips(spent, item, amount));
            needScan = new(LogJobs.Pick(progress.Missing, core.Config.LogbookCraftJobs), e => ((CraftingLog)disciplines[LogKind.Crafting]).CannotGet(e, options, held), held.Taken);
        }
        var started = Stopwatch.GetTimestamp();
        do
        {
            if (needScan.Step() is not { } list) continue;
            needs = list;
            needScan = null;
            needsAgain = now.AddMinutes(1);
            break;
        }
        while (Stopwatch.GetElapsedTime(started).TotalMilliseconds < NeedsMillisecondsPerFrame);
    }

    private DateTime needsCounted;

    private void CountNeeds(DateTime now)
    {
        if (now < needsCounted || Stock.ForRecipes(core.Config) is not { } stock) return;
        needsCounted = now.AddSeconds(1);
        Needs = needs.Select(n => (n, n.Short(stock.Available.GetValueOrDefault(n.ItemId)))).Where(n => n.Item2 > 0).ToList();
    }

    private (LogProgress? For, IReadOnlyList<JobTally> Tally) craftTally;

    /// <summary>Each crafter's share of the crafting log (worked out again only when the log has been read again).</summary>
    public IReadOnlyList<JobTally> CraftTally()
    {
        var progress = Preview(LogKind.Crafting);
        if (progress == null || core.Plans.Catalog is not { } catalog) return [];
        if (!ReferenceEquals(craftTally.For, progress))
            craftTally = (progress, LogJobs.Tally(disciplines[LogKind.Crafting].Entries(catalog), progress.Missing, LogJobs.Crafters, progress.UnreadEntries));
        return craftTally.Tally;
    }

    public void Observe()
    {
        var loggedIn = Services.ClientState.IsLoggedIn;
        // PlayerState is briefly unavailable during a zone transition. The same worker still owns that trip.
        if (loggedIn && (!Services.PlayerState.IsLoaded || Services.PlayerState.ContentId == 0)) return;
        var who = loggedIn ? Services.PlayerState.ContentId : 0;
        if (who != character)
        {
            foreach (var previous in disciplines.Values) previous.Reset();
            snapshots.Clear();
            readAfter.Clear();
            scan = null;
            needScan = null;
            needs = []; Needs = [];
            needsAgain = default;
            character = who;
        }
        if (who == 0 || !LogbookCharacter.Ready || core.Plans.Catalog is not { } catalog) return;
        var now = DateTime.UtcNow;
        if (added != Run.Added)
        {
            readAfter.Remove(Run.Kind);
            added = Run.Added;
        }
        var visible = now < visibleUntil;
        if (!visible && !Run.Active) { scan = null; return; }
        var kind = visible ? watched : Run.Kind;
        if (scan != null && kind != scanning) scan = null;
        if (kind == LogKind.Hunting) { Hunting.Observe(now); return; }
        if (kind == LogKind.Crafting && !core.Activities.AnyActive && Preview(kind) is { } known) { ScanNeeds(known, now); CountNeeds(now); }
        if (now < readAfter.GetValueOrDefault(kind)) return;
        var discipline = disciplines[kind];
        scanning = kind;
        scan ??= new LogScan(discipline.Entries(catalog));
        if (scan.Advance(96, discipline.Recorded) is not { } progress) return;
        snapshots[kind] = progress;
        readAfter[kind] = now.AddSeconds(10);
        scan = null;
    }
}
