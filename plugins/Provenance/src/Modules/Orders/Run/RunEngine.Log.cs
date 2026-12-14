using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Interface.ImGuiNotification;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Estimating;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;
using Provenance.Core.Workers;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Orders.Run;

// The order run: what the run says: the log, the headlines, the lines for a bug report, the reduction sources for the Run page.
internal sealed partial class RunEngine
{
    /// <summary>"gathered", "caught" or "gathered or caught", for progress lines about these targets.</summary>
    public static string GotWord(IReadOnlyCollection<GatherTarget> targets)
    {
        var fish = targets.Count(t => t.Supply == Supply.Fish);
        return fish == 0 ? L("gathered") : fish == targets.Count ? L("caught") : L("gathered or caught");
    }

    /// <summary>What the run is doing and knows, line by line, for a bug report (the workers' own lines follow it).</summary>
    public IEnumerable<string> Describe()
    {
        yield return $"phase {Phase}, stage {Stage}, worker {worker}{(switchingTo is { } to ? $" (switching to {to})" : "")}, crafting meanwhile {craftingBetween}";
        yield return $"headline \"{Headline}\", detail \"{Detail}\"";
        if (StartedAt is { } began) yield return $"started {began:HH:mm:ss}{(EndedAt is { } ended ? $", ended {ended:HH:mm:ss}" : "")}";
        yield return $"scrip phase {scripPhase}, book stop {bookStop}, scrip rounds {scripRounds}, crafting place tried {placeTried}, going to craft at a place {placeBetween}";
        foreach (var t in Targets) yield return $"target: {ItemName(t.ItemId)} ({t.ItemId}), {t.Supply}, {Left(t)} of {t.Remaining} left, bags up to {t.Target}";
        foreach (var t in workTargets.Where(w => reduceFor.ContainsKey(w.ItemId)))
            yield return $"reduce from: {ItemName(t.ItemId)} ({t.ItemId}), {t.Supply}, {WorkLeft(t)} left, {GameState.Collectables(t.ItemId).Count} waiting, for {ItemName(reduceFor[t.ItemId].ItemId)}";
        if (tripSpot is { } trip) yield return $"travelling ahead to {ItemName(tripItem)}'s spawn area in territory {trip.TerritoryId} at {trip.Position.X:0}, {trip.Position.Y:0}";
        if (NextWindow is { } next) yield return $"next window in {Short(next)}";
        foreach (var (id, wait) in fishWaits) yield return $"fish wait: {ItemName(id)} ({id}) {(wait is { } w ? w == TimeSpan.MaxValue ? "not within the forecast" : Short(w) : "any time")}";
        if (Crafter.Status.Length > 0) yield return $"crafter: {Crafter.Status}, {Crafter.CraftsDone} of {Crafter.CraftsTotal} crafts";
        if (Crafter.LastSolve.Length > 0) yield return "last rotation: " + Crafter.LastSolve;
        if (Stage is RunStage.Return or RunStage.ToPlace) yield return $"trip: {Home.Status}{(Home.Failure is { } f ? ", failed: " + f : "")}";
    }

    /// <summary>
    /// The collectables an item from aetherial reduction comes from, with their state now (for the Run page): those
    /// this run gathers or fishes for it, or before gathering starts every one a run can get.
    /// </summary>
    public IReadOnlyList<ReductionSource> SourcesOf(GatherTarget target)
    {
        var catalog = core.Plans.Catalog;
        if (catalog == null || target.Supply != Supply.Reduce) return Array.Empty<ReductionSource>();
        var ids = reduceFor.Where(kv => kv.Value.ItemId == target.ItemId).Select(kv => kv.Key).ToList();
        if (ids.Count == 0) ids = Reduction.Sources(catalog, target.ItemId, core.Config.Fishing.FishForReduction).ToList();
        var now = GameState.ScheduleNow;
        var list = new List<ReductionSource>();
        foreach (var id in ids)
        {
            var waiting = GameState.Collectables(id).Count;
            if (catalog.Sources(id).Has(Obtain.Fish))
            {
                var spot = catalog.Gather.Fish(id)?.Spots.Select(catalog.Gather.Spot).OfType<Core.Logic.Fishing.FishingSpotInfo>().FirstOrDefault();
                var zone = spot != null ? FishAccess.Zone(spot.TerritoryId) : "";
                if (Fish.Unreachable.Contains(id)) { list.Add(new ReductionSource(id, FishAccess.Fisher, zone, L("the fisher can't get it (see the log)"), true, waiting)); continue; }
                var wait = fishWaits.TryGetValue(id, out var w) ? w : Fish.WaitFor(id);
                var state = wait switch
                {
                    null => L("bites any time"),
                    { } x when x == TimeSpan.MaxValue => L("doesn't bite within the weather forecast"),
                    { } x when x <= TimeSpan.Zero => L("bites now"),
                    { } x => L($"bites in {Short(x)}"),
                };
                list.Add(new ReductionSource(id, FishAccess.Fisher, zone, state, false, waiting));
                continue;
            }
            var points = catalog.GatherPoints(id);
            var job = points.Select(p => p.ClassJobId).FirstOrDefault();
            var where = points.Count > 0 ? FishAccess.Zone(points[0].TerritoryId) : "";
            if (Gather.Unreachable.Contains(id)) { list.Add(new ReductionSource(id, job, where, L("no node the run can reach (see the log)"), true, waiting)); continue; }
            var mask = catalog.TimedMask(id);
            if (mask == 0 || catalog.Sources(id).Has(Obtain.Gather)) { list.Add(new ReductionSource(id, job, where, L("regular nodes"), false, waiting)); continue; }
            var opens = Core.Logic.Timing.Eorzea.UntilOpen(mask, now);
            var text = opens is not { } o ? L("never up") : o <= TimeSpan.Zero ? L("node up now") : L($"node opens in {Short(o)}");
            list.Add(new ReductionSource(id, job, where, L($"{text} ({Hours(mask)} ET)"), opens == null, waiting));
        }
        return list;
    }

    /// <summary>"00:00–04:00", "04:00–08:00 and 20:00–24:00": the Eorzea hours of an uptime mask.</summary>
    private static string Hours(uint mask)
    {
        var spans = new List<string>();
        for (var h = 0; h < 24; h++)
        {
            if ((mask & (1u << h)) == 0 || (h > 0 && (mask & (1u << (h - 1))) != 0)) continue;
            var end = h;
            while (end < 24 && (mask & (1u << end)) != 0) end++;
            spans.Add($"{h:00}:00–{end:00}:00");
        }
        // A window across midnight reads as one: 20:00–04:00.
        if (spans.Count > 1 && spans[0].StartsWith("00:00") && spans[^1].EndsWith("24:00"))
        {
            spans[^1] = spans[^1][..5] + spans[0][5..];
            spans.RemoveAt(0);
        }
        if (spans.Count <= 1) return spans.FirstOrDefault() ?? "";
        var head = string.Join(", ", spans.Take(spans.Count - 1));
        var last = spans[^1];
        return L($"{head} and {last}");
    }

    /// <summary>"Levinchrome Aethersand comes from reducing Levin Quartz (MIN, Living Memory, node 00:00–04:00 ET), ...".</summary>
    private void LogReductionSources(IEnumerable<GatherTarget> targets)
    {
        foreach (var t in targets.Where(t => t.Supply == Supply.Reduce))
        {
            var parts = SourcesOf(t).Select(src =>
            {
                var job = Core.Logic.Character.ClassJobs.Abbreviation(src.ClassJobId);
                var where = src.Zone.Length > 0 ? ", " + src.Zone : "";
                var mask = core.Plans.Catalog!.TimedMask(src.ItemId);
                var how = src.ClassJobId == FishAccess.Fisher ? L("fished")
                    : mask != 0 && !core.Plans.Catalog!.Sources(src.ItemId).Has(Obtain.Gather) ? L($"node {Hours(mask)} ET") : L("regular nodes");
                return $"{ItemName(src.ItemId)} ({job}{where}, {how})";
            }).ToList();
            if (parts.Count > 0)
                {
                var sources = string.Join(", ", parts);
                Add(L($"{ItemName(t.ItemId)} comes from reducing {sources}. Whichever is up is gathered or fished as a collectable and reduced."), false);
            }
        }
    }

    /// <summary>While the fisher works: "Fishing", "Spearfishing", or "Waiting for Sculptor (bites in 12 min)".</summary>
    private string FishingHeadline()
    {
        var view = Fish.View;
        if (!Fish.Busy && view is { Fish: not 0 } v && FishWait(v.Fish) is { } w && w > TimeSpan.Zero && w != TimeSpan.MaxValue)
            return L($"Waiting for {ItemName(v.Fish)} (bites in {Short(w)})");
        if (Fish.Waiting) return WaitingHeadline();
        return view is { Spear: true } ? L("Spearfishing") : L("Fishing");
    }

    /// <summary>Nothing to do right now: the window that comes first, a fish's or a timed node's.</summary>
    private string WaitingHeadline()
    {
        var land = LandNextWindow();
        if (SoonestFishWindow() is { } fish && (land is not { } l || fish.Wait <= l))
            return fish.Wait > TimeSpan.Zero ? L($"Waiting for {ItemName(fish.ItemId)} (bites in {Short(fish.Wait)})") : L($"Waiting for {ItemName(fish.ItemId)}");
        if (land is { } next)
            return next > TimeSpan.Zero ? L($"Waiting for a timed node (opens in {Short(next)})") : L("Waiting for a timed node");
        // A node that couldn't be landed at or opened, given up on for a few minutes.
        if (Gather.WaitingToRetry) return L("Waiting to try a node again");
        // Only fish whose weather isn't in the forecast yet (fish the fisher can't get at all are reported, not waited for).
        foreach (var (id, wait) in fishWaits)
            if (wait == TimeSpan.MaxValue && !Fish.Unreachable.Contains(id)) return L($"Waiting for {ItemName(id)}'s weather");
        if (worker == Worker.Fish)
            return Fish.NextWindow is { } n && n > TimeSpan.Zero ? L($"Waiting for a fish window (opens in {Short(n)})") : L("Waiting for a fish window");
        return L("Waiting for a timed node");
    }

    /// <summary>"Crafting while timed nodes are closed (next opens in 12 min)" or "Crafting while waiting for Sculptor (bites in 12 min)".</summary>
    private string CraftingWhile()
    {
        if (orderSpace.Active) return L("Crafting to free up bag space");
        var land = LandNextWindow();
        if (SoonestFishWindow() is { } fish && (land is not { } l || fish.Wait <= l))
            return L($"Crafting while waiting for {ItemName(fish.ItemId)} (bites in {Short(fish.Wait)})");
        return land is { } w ? L($"Crafting while timed nodes are closed (next opens in {Short(w)})") : L("Crafting while timed nodes are closed");
    }

    /// <summary>The log line's first part when crafting starts between windows.</summary>
    private string CraftMeanwhileReason(TimeSpan next)
    {
        var timed = LandNextWindow() != null;
        var fish = SoonestFishWindow();
        if (fish is { } f && !timed) return L($"Only fish with time or weather windows left and {ItemName(f.ItemId)} bites in {Short(f.Wait)}");
        return fish != null ? L($"Only timed nodes and fish with time or weather windows left and the next opens in {Short(next)}") : L($"Only timed nodes left and the next opens in {Short(next)}");
    }

    private string ItemName(uint itemId) => core.Plans.Catalog?.ItemName(itemId) ?? L($"item {itemId}");

    /// <summary>"12 min", "under a minute": <see cref="Estimator.Describe"/> without "about".</summary>
    private static string Short(TimeSpan span) => Estimator.Describe(span).Replace(L("about "), "").Trim();

    private void Add(string text, bool problem)
    {
        DebugLog.Write("run", (problem ? "[!] " : "") + text);
        log.Insert(0, new RunLogEntry(DateTime.Now, text, problem));
        if (log.Count > 80) log.RemoveAt(log.Count - 1);
    }

    private void Notify(string text, bool problem)
    {
        if (hosted) return;
        Services.Notifications.AddNotification(new Notification
        {
            Title = "Provenance",
            Content = text,
            Type = problem ? NotificationType.Warning : NotificationType.Info,
        });
        var line = new SeStringBuilder().AddUiForeground("[Provenance] ", 62).AddText(text).Build();
        // Problems always reach the chat; plain updates follow Settings, General, "Updates in the chat".
        if (problem) Services.Chat.Print(line);
        else Core.Game.Echo.Print(line);
    }
}
