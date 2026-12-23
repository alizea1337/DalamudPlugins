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

    private string? Held => CompactText.Held(module.Loop.Stopping, module.Loop.Paused, module.Loop.Pausing, L("pausing after this craft"));

    /// <summary>The week's count is left out while the game's data can't be read (a loading screen, logged out): it would read as none used.</summary>
    public CompactState State
    {
        get
        {
            var loop = module.Loop;
            if (!loop.Active)
                return new(Palette.TextFaint, L("Custom Deliveries"), L("not running"), null,
                    Game.Deliveries.Loaded ? L($"{Game.Deliveries.Remaining} of {Game.Deliveries.WeeklyAllowance} left this week") : "");
            var detail = Held ?? loop.Status;
            float? fraction = loop.Planned > 0 ? Math.Clamp(loop.DeliveredThisRound / (float)loop.Planned, 0f, 1f) : null;
            var title = loop.PursuingTitles ? $"{L("Custom Deliveries")} · {DeliveryRun.GoalName(DeliveryGoal.Achievements)}" : L("Custom Deliveries");
            return new(Palette.RunColor(loop.Stopping, loop.Paused, loop.Pausing), title, detail, fraction,
                Game.Deliveries.Loaded ? L($"{loop.Delivered} delivered, {Game.Deliveries.Remaining} left this week") : L($"{loop.Delivered} delivered"));
        }
    }

    /// <summary>
    /// The thing under way (a purchase, a craft, gathering, a hand-in) and everything the round does after it, up to the
    /// last client; the run's log throughout. Nothing under way while the round is being planned.
    /// </summary>
    public CompactDetails Details
    {
        get
        {
            var loop = module.Loop;
            if (!loop.Active) return CompactDetails.Empty with { Glyph = FontAwesomeIcon.BoxOpen };
            var catalog = core.Plans.Catalog;
            var log = RunFeed.Latest(loop.Lines);
            if (catalog == null) return new(FontAwesomeIcon.BoxOpen, null, [], log, "");
            // All of them, not the usual first few: the hand-ins come last, and they are what the run is for.
            var steps = loop.Ahead.Select(t => Row(t, catalog.ItemName(t.ItemId), catalog.ItemIcon(t.ItemId))).ToList();
            CompactNow? current = steps.Count > 0 ? new(steps[0].Text, Held ?? steps[0].Detail, steps[0].Icon) : null;
            return new(FontAwesomeIcon.BoxOpen, current, steps.Skip(1).ToList(), log, "");
        }
    }

    private static CompactStep Row(DeliveryTask task, string item, uint icon) => task.Work switch
    {
        DeliveryWork.Buy => new(item, L($"Buy {task.Count} from {task.Who}"), icon),
        DeliveryWork.Craft => new(item, L($"Craft {task.Count}"), icon),
        DeliveryWork.Gather => new(item, L($"Gather {task.Count}"), icon),
        _ => new(task.Who, L($"Hand in {task.Count} × {item}"), icon),
    };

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
