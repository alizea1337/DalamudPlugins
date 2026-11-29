using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Interface;
using Provenance.Core;
using Provenance.Core.Logic.Run;
using Provenance.Core.UI;
using Provenance.Core.UI.Pages;
using Provenance.Core.UI.Theme;

namespace Provenance.Modules.Deliveries.UI;

/// <summary>The compact strip for the custom deliveries. It shows while they're going, or when they were run last and nothing else is going.</summary>
internal sealed class DeliveryCompact : ICompactView
{
    private readonly Plugin plugin;

    public DeliveryCompact(Plugin plugin) => this.plugin = plugin;

    public CompactClaim Claim => new(plugin.DeliveryLoop.Active, Holds: false, LastLoop: "deliveries", SetUp: false);

    public CompactState State
    {
        get
        {
            var loop = plugin.DeliveryLoop;
            if (!loop.Active)
                return new(Palette.TextFaint, "Custom Deliveries", "not running", null, $"{Game.Deliveries.Remaining} of {Game.Deliveries.WeeklyAllowance} left this week");
            var detail = loop.Paused ? "paused" : loop.Pausing ? "pausing after this craft" : loop.Visiting is { } c ? c.Name : loop.Status;
            float? fraction = loop.Planned > 0 ? Math.Clamp(loop.DeliveredThisRound / (float)loop.Planned, 0f, 1f) : null;
            return new(loop.Paused || loop.Pausing ? Palette.Warn : Palette.Accent, "Custom Deliveries", detail, fraction,
                $"{loop.Delivered} delivered, {Game.Deliveries.Remaining} left this week");
        }
    }

    public IReadOnlyList<FooterAction> Actions
    {
        get
        {
            var loop = plugin.DeliveryLoop;
            if (loop.Active) return DeliveriesPage.DeliveryRunActions(loop).ToList();
            return new List<FooterAction>
            {
                new("Start", Ui.Kind.Primary, FontAwesomeIcon.Play, () =>
                {
                    if (loop.Start() is { } why) Services.Chat.PrintError("[Provenance] Can't start the custom deliveries: " + why);
                }, Tooltip: "Starts the custom deliveries."),
            };
        }
    }
}
