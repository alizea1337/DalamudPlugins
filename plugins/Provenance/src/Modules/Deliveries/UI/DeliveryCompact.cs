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

namespace Provenance.Modules.Deliveries.UI;

/// <summary>The compact strip for the custom deliveries. It shows while they're going, or when they were run last and nothing else is going.</summary>
internal sealed class DeliveryCompact : ICompactView
{
    private readonly DeliveriesModule module;

    public DeliveryCompact(DeliveriesModule module) => this.module = module;

    public CompactClaim Claim => new(module.Loop.Active, Holds: false, LastLoop: "deliveries", SetUp: false);

    public CompactState State
    {
        get
        {
            var loop = module.Loop;
            if (!loop.Active)
                return new(Palette.TextFaint, "Custom Deliveries", "not running", null, $"{Game.Deliveries.Remaining} of {Game.Deliveries.WeeklyAllowance} left this week");
            var detail = loop.Paused ? "paused" : loop.Pausing ? "pausing after this craft" : loop.Visiting is { } c ? c.Name : loop.Status;
            float? fraction = loop.Planned > 0 ? Math.Clamp(loop.DeliveredThisRound / (float)loop.Planned, 0f, 1f) : null;
            var title = loop.PursuingTitles ? $"Custom Deliveries · {DeliveryRun.GoalName(DeliveryGoal.Achievements)}" : "Custom Deliveries";
            return new(loop.Paused || loop.Pausing ? Palette.Warn : Palette.Accent, title, detail, fraction,
                $"{loop.Delivered} delivered, {Game.Deliveries.Remaining} left this week");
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
                new("Start", Ui.Kind.Primary, FontAwesomeIcon.Play, () => _ = DeliveriesPage.OnFramework("start custom deliveries", () =>
                {
                    if (loop.Start() is { } why) Services.Chat.PrintError("[Provenance] Can't start the custom deliveries: " + why);
                }), Tooltip: "Starts the custom deliveries."),
            };
        }
    }
}
