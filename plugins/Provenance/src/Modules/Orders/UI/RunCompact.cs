using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Estimating;
using Provenance.Core.Logic.Run;
using Provenance.Core.UI.Pages;
using Provenance.Core.UI.Theme;
using Provenance.Core.Workers;
using Provenance.Modules.Orders.Run;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Orders.UI;

/// <summary>
/// The compact strip for the order run: what it is doing and how far along it is, with the Run page's buttons. It
/// shows while the run is going and while its result still stands, and whenever no other strip has anything to show.
/// </summary>
internal sealed class RunCompact : ICompactView
{
    private readonly CoreContext core;
    private readonly OrdersModule module;

    public RunCompact(CoreContext core, OrdersModule module)
    {
        this.core = core;
        this.module = module;
    }

    /// <summary>None: the order run's page is the Run page itself.</summary>
    public Page? Home => null;

    public CompactClaim Claim => new(module.Runs.Active, Holds: module.Runs.Phase != RunPhase.Idle, LastLoop: null, SetUp: true);

    public CompactState State
    {
        get
        {
            var runs = module.Runs;
            var catalog = core.Plans.Catalog;
            var plan = core.Plans.Plan;
            if (runs.Phase == RunPhase.Idle)
            {
                var order = core.Config.Order;
                return new(Palette.TextFaint, L("Not running"), order.IsEmpty ? L("the order is empty") : order.Name,
                    null, order.IsEmpty ? "" : order.AllDone ? L("Everything on this order is done") : plan.Missing.Count > 0 ? L($"{plan.Missing.Count} items to get yourself first")
                        : L($"{plan.CraftSteps.Sum(l => l.Crafts)} crafts planned, {Estimator.Describe(core.Plans.Estimate.Total)}"));
            }

            var dot = runs.Phase switch
            {
                RunPhase.Running => Palette.Accent,
                RunPhase.Pausing or RunPhase.Paused or RunPhase.Stopping => Palette.Warn,
                RunPhase.Finished => Palette.Accent,
                _ => Palette.Danger,
            };
            if (runs.Crafting && runs.Crafter.CraftsTotal > 0)
            {
                var c = runs.Crafter;
                var detail = c.Current is { } cur && catalog != null
                    ? catalog.ItemName(cur.Recipe.ItemId) + ", " + CraftOf(c, cur)
                    : runs.Detail;
                return new(dot, runs.Headline, detail, c.CraftsDone / (float)c.CraftsTotal, L($"{c.CraftsDone} of {c.CraftsTotal} crafts") + TimeLeftText());
            }
            var targets = runs.Targets;
            // A scrip round, in scrips as the Run page reads it; the kinds in so far as the detail.
            if (runs.ScripRoundProgress() is { } scrips)
                return new(dot, runs.Headline, scrips.Detail.Length > 0 ? scrips.Detail : runs.Detail, scrips.Fraction, scrips.Main + TimeLeftText());
            if (targets.Count > 0)
            {
                // Items, as the Run page counts them: "6 of 159 gathered", "3 of 10 caught". Read each frame, so it moves as items come in.
                var p = GatherTargets.Progress(targets, runs.Left);
                return new(dot, runs.Headline, runs.Detail, p.Fraction, L($"{p.Got:N0} of {p.Total:N0} {RunEngine.GotWord(targets)}") + TimeLeftText());
            }
            return new(dot, runs.Headline, runs.Detail, null, "");
        }
    }

    private string TimeLeftText()
        => module.Runs.TimeLeft() is { } left && left > TimeSpan.Zero ? L($", {Estimator.Describe(left).Replace("about ", "")} left") : "";

    /// <summary>"Craft 2 of 5", with the step being worked on after a comma.</summary>
    private static string CraftOf(Crafter c, CraftJob cur)
        => L($"Craft {Math.Min(c.DoneThisRecipe + 1, cur.Crafts)} of {cur.Crafts}") + (c.CurrentAction.Length > 0 ? ", " + c.CurrentAction : "");

    private (DateTime At, string Text) timing;

    /// <summary>
    /// The craft under way and the crafts queued after it; while gathering, the material being worked on and the ones
    /// still short. The run's own log, and its time left (worked out at most once a second: it runs a simulation).
    /// </summary>
    public CompactDetails Details
    {
        get
        {
            var runs = module.Runs;
            var catalog = core.Plans.Catalog;
            if (runs.Phase == RunPhase.Idle || catalog == null) return CompactDetails.Empty with { Glyph = Dalamud.Interface.FontAwesomeIcon.Hammer };
            var log = CompactText.Latest(runs.Log, newestFirst: true, 4, l => new CompactLine(l.Time, l.Text, l.Problem));
            var now = DateTime.UtcNow;
            if (now - timing.At >= TimeSpan.FromSeconds(1))
            {
                // The run's start and end are in local time.
                TimeSpan? elapsed = runs.StartedAt is { } at ? (runs.EndedAt ?? DateTime.Now) - at : null;
                timing = (now, CompactText.Timing(runs.Active ? runs.TimeLeft() : null, elapsed));
            }
            CompactNow? current = null;
            IReadOnlyList<CompactStep> next = [];
            if (runs.Crafting && runs.Crafter.Current is { } cur)
            {
                var c = runs.Crafter;
                var item = cur.Recipe.ItemId;
                var action = CraftOf(c, cur);
                current = new(catalog.ItemName(item), action, catalog.ItemIcon(item), cur.Recipe.Job.ClassJobId(), cur.Hq);
                next = CompactText.First(c.Upcoming.Select(j => new CompactStep(catalog.ItemName(j.Recipe.ItemId),
                    j.Crafts == 1 ? L("1 craft") : L($"{j.Crafts} crafts"), catalog.ItemIcon(j.Recipe.ItemId), j.Recipe.Job.ClassJobId())), 3);
            }
            else
            {
                var open = runs.Targets.Where(t => runs.Left(t) > 0).ToList();
                if (open.Count > 0)
                {
                    var t = open[0];
                    current = new(catalog.ItemName(t.ItemId), L($"{runs.Left(t)} still to get"), catalog.ItemIcon(t.ItemId));
                    next = CompactText.First(open.Skip(1).Select(o => new CompactStep(catalog.ItemName(o.ItemId), L($"{runs.Left(o)} to go"), catalog.ItemIcon(o.ItemId))), 3);
                }
            }
            return new(Dalamud.Interface.FontAwesomeIcon.Hammer, current, next, log, timing.Text);
        }
    }

    /// <summary>The same buttons the Run page offers.</summary>
    public IReadOnlyList<FooterAction> Actions => module.RunPage.Actions.ToList();
}
