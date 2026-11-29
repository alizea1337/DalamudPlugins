using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Interface;
using Provenance.Core;
using Provenance.Core.Logic.Run;
using Provenance.Core.UI;
using Provenance.Core.UI.Pages;
using Provenance.Core.UI.Theme;

namespace Provenance.Modules.Tribes.UI;

/// <summary>
/// The compact strip for the allied society run: the society visited (or that it waits for you), and the dailies
/// done. It shows while the run is going, or when it was run last and nothing else is going.
/// </summary>
internal sealed class TribeCompact : ICompactView
{
    private readonly Plugin plugin;

    public TribeCompact(Plugin plugin) => this.plugin = plugin;

    public CompactClaim Claim => new(plugin.TribeLoop.Active, Holds: false, LastLoop: "tribes", SetUp: false);

    public CompactState State
    {
        get
        {
            var loop = plugin.TribeLoop;
            var left = $"{Game.Tribes.AllowancesLeft} of {Game.Tribes.DailyAllowance} allowances left today";
            if (!loop.Active)
                return new(Palette.TextFaint, "Tribes", "not running", null, Game.Tribes.Ready ? left : "");
            var detail = loop.Waiting != null ? loop.WaitingForCutscene ? "paused for a cutscene" : "waiting for you"
                : loop.Paused ? "paused" : loop.Pausing ? "pausing after this craft or node" : loop.Visiting is { } t ? t.Name : loop.Status;
            var total = loop.Completed + loop.Plan.Count;
            float? fraction = total > 0 ? Math.Clamp(loop.Completed / (float)total, 0f, 1f) : null;
            return new(loop.Paused || loop.Pausing ? Palette.Warn : Palette.Accent, "Tribes", detail, fraction,
                $"{loop.Completed} of {total} {(total == 1 ? "daily" : "dailies")} done, {left}");
        }
    }

    public IReadOnlyList<FooterAction> Actions
    {
        get
        {
            var loop = plugin.TribeLoop;
            if (loop.Active) return TribesPage.TribeRunActions(loop).ToList();
            return new List<FooterAction>
            {
                new("Start", Ui.Kind.Primary, FontAwesomeIcon.Play, () =>
                {
                    if (loop.Start() is { } why) Services.Chat.PrintError("[Provenance] Can't start the allied society run: " + why);
                }, Tooltip: "Accepts today's planned dailies at each society and does them."),
            };
        }
    }
}
