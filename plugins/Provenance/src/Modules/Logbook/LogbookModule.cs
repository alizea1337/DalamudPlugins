using System;
using System.Collections.Generic;
using Provenance.Core;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Logbook.Game;
using Provenance.Modules.Logbook.Logic;
using Provenance.Modules.Logbook.Run;
using Provenance.Modules.Logbook.UI;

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

    public LogbookModule(CoreContext core)
    {
        this.core = core;
        disciplines = new()
        {
            [LogKind.Crafting] = new CraftingLog(core),
            [LogKind.Gathering] = new GatheringLog(core),
            [LogKind.Fishing] = new FishingLog(core),
        };
        Run = new(core, disciplines);
        Page = new(core, this);
    }

    public string Name => "Logbook";
    public LogbookPage Page { get; }
    public LogbookRun Run { get; }
    public IActivity Activity => Run;
    public IFrameObserver Observer => this;
    public ICompactView CompactView => Page;
    public IPlanSection PlanSection => Page;
    public bool LoggedIn => character != 0;

    public void Watch(LogKind kind)
    {
        watched = kind;
        visibleUntil = DateTime.UtcNow.AddSeconds(1);
    }

    public LogProgress? Preview(LogKind kind) => snapshots.GetValueOrDefault(kind);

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
