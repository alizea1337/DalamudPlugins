using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Interface;
using Provenance.Core;
using Provenance.Core.Logic.Run;
using Provenance.Core.UI;
using Provenance.Core.UI.Pages;
using Provenance.Core.UI.Theme;
using Provenance.Modules.Deliveries.Logic;
using Provenance.Modules.Deliveries.Run;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Deliveries.UI;

/// <summary>The compact strip for the custom deliveries. It shows while they're going, or when they were run last and nothing else is going.</summary>
internal sealed class DeliveryCompact : ICompactView
{
    private readonly CoreContext core;
    private readonly DeliveriesModule module;

    public DeliveryCompact(CoreContext core, DeliveriesModule module)
    {
        this.core = core;
        this.module = module;
    }

    public Page? Home => module.Page;

    public CompactClaim Claim => new(module.Loop.Active, Holds: false, LastLoop: "deliveries", SetUp: false);

    /// <summary>The week's count is left out while the game's data can't be read (a loading screen, logged out): it would read as none used.</summary>
    public CompactState State
    {
        get
        {
            var loop = module.Loop;
            if (!loop.Active)
                return new(Palette.TextFaint, L("Custom Deliveries"), L("not running"), null,
                    Game.Deliveries.Loaded ? L($"{Game.Deliveries.Remaining} of {Game.Deliveries.WeeklyAllowance} left this week") : "");
            var detail = loop.Stopping ? L("stopping after this craft") : loop.Paused ? L("paused") : loop.Pausing ? L("pausing after this craft") : loop.Visiting is { } c ? c.Name : loop.Status;
            float? fraction = loop.Planned > 0 ? Math.Clamp(loop.DeliveredThisRound / (float)loop.Planned, 0f, 1f) : null;
            var title = loop.PursuingTitles ? $"{L("Custom Deliveries")} · {DeliveryRun.GoalName(DeliveryGoal.Achievements)}" : L("Custom Deliveries");
            return new(loop.Paused || loop.Pausing || loop.Stopping ? Palette.Warn : Palette.Accent, title, detail, fraction,
                Game.Deliveries.Loaded ? L($"{loop.Delivered} delivered, {Game.Deliveries.Remaining} left this week") : L($"{loop.Delivered} delivered"));
        }
    }

    /// <summary>While handing in: the delivery under way and the clients after it; the run's log throughout.</summary>
    public CompactDetails Details
    {
        get
        {
            var loop = module.Loop;
            if (!loop.Active) return CompactDetails.Empty with { Glyph = FontAwesomeIcon.BoxOpen };
            var catalog = core.Plans.Catalog;
            var log = RunFeed.Latest(loop.Lines);
            var ahead = loop.TourAhead.ToList();
            CompactNow? current = null;
            IReadOnlyList<CompactStep> next = [];
            if (ahead.Count > 0 && catalog != null)
            {
                var (d, count) = ahead[0];
                var item = d.Request.Item.ItemId;
                current = new(d.Client.Name, $"{count} × {catalog.ItemName(item)}", catalog.ItemIcon(item));
                next = CompactText.First(ahead.Skip(1).Select(x => new CompactStep(x.Delivery.Client.Name,
                    $"{x.Count} × {catalog.ItemName(x.Delivery.Request.Item.ItemId)}", catalog.ItemIcon(x.Delivery.Request.Item.ItemId))), RunFeed.NextSteps);
            }
            return new(FontAwesomeIcon.BoxOpen, current, next, log, "");
        }
    }

    public IReadOnlyList<FooterAction> Actions
    {
        get
        {
            var loop = module.Loop;
            if (loop.Active) return DeliveriesPage.DeliveryRunActions(loop).ToList();
            return new List<FooterAction>
            {
                new(L("Start"), Ui.Kind.Primary, FontAwesomeIcon.Play, () => _ = DeliveriesPage.OnFramework(L("start custom deliveries"), () =>
                {
                    if (loop.Start() is { } why) Services.Chat.PrintError("[Provenance] " + L($"Can't start the custom deliveries: {why}"));
                }), Tooltip: L("Starts the custom deliveries.")),
            };
        }
    }
}
