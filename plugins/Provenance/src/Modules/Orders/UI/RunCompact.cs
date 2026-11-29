using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core;
using Provenance.Core.Logic.Estimating;
using Provenance.Core.Logic.Run;
using Provenance.Core.UI.Pages;
using Provenance.Core.UI.Theme;
using Provenance.Modules.Orders.Run;

namespace Provenance.Modules.Orders.UI;

/// <summary>
/// The compact strip for the order run: what it is doing and how far along it is, with the Run page's buttons. It
/// shows while the run is going and while its result still stands, and whenever no other strip has anything to show.
/// </summary>
internal sealed class RunCompact : ICompactView
{
    private readonly Plugin plugin;
    private readonly Func<RunPage> page;

    /// <param name="page">The Run page: the strip has the same buttons.</param>
    public RunCompact(Plugin plugin, Func<RunPage> page)
    {
        this.plugin = plugin;
        this.page = page;
    }

    public CompactClaim Claim => new(plugin.Runs.Active, Holds: plugin.Runs.Phase != RunPhase.Idle, LastLoop: null, SetUp: true);

    public CompactState State
    {
        get
        {
            var runs = plugin.Runs;
            var catalog = plugin.Plans.Catalog;
            var plan = plugin.Plans.Plan;
            if (runs.Phase == RunPhase.Idle)
            {
                var order = plugin.Config.Order;
                return new(Palette.TextFaint, "Not running", order.IsEmpty ? "the order is empty" : order.Name,
                    null, order.IsEmpty ? "" : plan.Missing.Count > 0 ? $"{plan.Missing.Count} items to get yourself first"
                        : $"{plan.CraftSteps.Sum(l => l.Crafts)} crafts planned, " + Estimator.Describe(plugin.Plans.Estimate.Total));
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
                    ? $"{catalog.ItemName(cur.Recipe.ItemId)}, craft {Math.Min(c.DoneThisRecipe + 1, cur.Crafts)} of {cur.Crafts}" + (c.CurrentAction.Length > 0 ? ", " + c.CurrentAction : "")
                    : runs.Detail;
                return new(dot, runs.Headline, detail, c.CraftsDone / (float)c.CraftsTotal, $"{c.CraftsDone} of {c.CraftsTotal} crafts" + TimeLeftText());
            }
            var targets = runs.Targets;
            if (targets.Count > 0)
            {
                // Kinds of materials done: "2 of 3 gathered", "1 of 2 caught", "3 of 5 gathered or caught".
                var got = targets.Count(t => runs.Left(t) == 0);
                return new(dot, runs.Headline, runs.Detail, got / (float)targets.Count, $"{got} of {targets.Count} {RunEngine.GotWord(targets)}" + TimeLeftText());
            }
            return new(dot, runs.Headline, runs.Detail, null, "");
        }
    }

    private string TimeLeftText()
        => plugin.Runs.TimeLeft() is { } left && left > TimeSpan.Zero ? ", " + Estimator.Describe(left).Replace("about ", "") + " left" : "";

    public IReadOnlyList<FooterAction> Actions => page().Actions.ToList();
}
