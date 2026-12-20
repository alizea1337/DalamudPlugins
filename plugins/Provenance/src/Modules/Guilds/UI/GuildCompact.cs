using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Interface;
using Provenance.Core;
using Provenance.Core.Game;
using Provenance.Core.Logic.Run;
using Provenance.Core.UI;
using Provenance.Core.UI.Pages;
using Provenance.Core.UI.Theme;
using Provenance.Modules.Guilds.Run;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Guilds.UI;

/// <summary>
/// The compact strip and Run page view for the trip to the guilds: the class being unlocked, the ticked classes after it,
/// and what the trip did. It shows only while the trip is under way; the trip is started on the Character page, which is
/// where the Run page sends the player.
/// </summary>
internal sealed class GuildCompact(CoreContext core, GuildRun run) : ICompactView
{
    public Page? Home => core.Main.Page<CharacterPage>();

    public CompactClaim Claim => new(run.Active, Holds: false, LastLoop: null, SetUp: false);

    /// <summary>The trip's status stays after the end, so the Run page's "last run" card can say how it went.</summary>
    public CompactState State
    {
        get
        {
            var total = run.Finished + run.Waiting.Count + (run.CurrentJob != 0 ? 1 : 0);
            var dot = run.Failed ? Palette.Warn : run.Active ? Palette.Accent : Palette.TextMuted;
            float? fraction = run.Active && total > 0 ? Math.Clamp(run.Finished / (float)total, 0f, 1f) : null;
            var progress = !run.Active || total == 0 ? ""
                : total == 1 ? L($"{run.Finished} of 1 class done") : L($"{run.Finished} of {total} classes done");
            return new(dot, L("Unlock classes"), run.Status, fraction, progress);
        }
    }

    public IReadOnlyList<FooterAction> Actions => run.Active
        ? [new FooterAction(L("Stop"), Ui.Kind.Secondary, FontAwesomeIcon.Stop, () => Services.Framework.RunOnFrameworkThread(() => run.Stop(L("Stopped."))))]
        : [];

    /// <summary>The class under way with what the trip is doing, the classes after it, and the trip's log (also once it ended).</summary>
    public CompactDetails Details
    {
        get
        {
            var log = RunFeed.Latest(run.Lines);
            if (!run.Active) return CompactDetails.Empty with { Glyph = FontAwesomeIcon.Unlock, Log = log };
            CompactNow? now = run.CurrentJob is var job and not 0 ? new(JobNames.Of(job), run.Status, Job: job) : null;
            var next = CompactText.First(run.Waiting.Select(j => new CompactStep(JobNames.Of(j), Job: j)), RunFeed.NextSteps);
            return new(FontAwesomeIcon.Unlock, now, next, log, "");
        }
    }
}
