using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Interface;
using Provenance.Core.Game;
using Provenance.Core.UI;
using Provenance.Core.UI.Theme;
using Provenance.Modules.Guilds.Game;
using Provenance.Modules.Guilds.Logic;
using Provenance.Modules.Guilds.Run;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Guilds.UI;

/// <summary>
/// The Character page's "Unlock classes": the crafting and gathering classes not yet unlocked, ticked by default, each that
/// can't go now greyed out with why; one button starts the trip; the trip's progress and its end show below. The offer is
/// read on the framework thread (<see cref="Observe"/>) and drawn from that.
/// </summary>
internal sealed class GuildSection(GuildRun run)
{
    private static readonly TimeSpan ReadEvery = TimeSpan.FromSeconds(1);
    /// <summary>How long a trip's summary stays on the page once it ended.</summary>
    private static readonly TimeSpan ShowEnd = TimeSpan.FromMinutes(5);
    private ulong character;
    private IReadOnlyList<GuildUnlockEntry> offer = [];
    private readonly HashSet<uint> leftOut = new();
    private DateTime nextRead;
    private string? refused;

    private bool EndShows => run.Status.Length > 0 && DateTime.UtcNow - run.EndedAt < ShowEnd;

    public bool Shows => offer.Count > 0 || run.Active || EndShows;

    public bool CanUnlock(uint job) => !run.Active && offer.Any(e => e.Job == job && e.Why == null);

    public void Observe()
    {
        var now = DateTime.UtcNow;
        if (now < nextRead) return;
        nextRead = now + ReadEvery;
        if (Services.PlayerState.IsLoaded && Services.PlayerState.ContentId != character)
        {
            character = Services.PlayerState.ContentId;
            leftOut.Clear();
            refused = null;
        }
        offer = Services.ClientState.IsLoggedIn && Services.PlayerState.IsLoaded ? GuildUnlockPlan.Offer(GuildState.Read()) : [];
    }

    public string? Start(IReadOnlyList<uint> jobs)
    {
        refused = run.Start(jobs);
        nextRead = default;
        return refused;
    }

    public void Draw()
    {
        if (run.Active)
        {
            Ui.Wrapped(run.Status, Palette.TextMuted);
            if (Ui.Button(L("Stop"), Ui.Kind.Secondary, FontAwesomeIcon.Stop, id: "##guildstop")) run.Stop(L("Stopped."));
            return;
        }
        if (offer.Count > 0)
        {
            Ui.Wrapped(L("Does each ticked class's first two guild quests: the class is unlocked when the second is complete. Teleports cost gil; your gear isn't changed."), Palette.TextMuted);
            foreach (var entry in offer)
            {
                var on = entry.Why == null && !leftOut.Contains(entry.Job);
                if (Ui.Checkbox(JobNames.Of(entry.Job) + "##guild" + entry.Job, ref on, entry.Why, enabled: entry.Why == null, search: false))
                {
                    if (on) leftOut.Remove(entry.Job);
                    else leftOut.Add(entry.Job);
                }
            }
            var ticked = offer.Where(e => e.Why == null && !leftOut.Contains(e.Job)).Select(e => e.Job).ToList();
            if (Ui.Button(ticked.Count == 1 ? L("Unlock 1 class") : L($"Unlock {ticked.Count} classes"), Ui.Kind.Primary, FontAwesomeIcon.Unlock,
                    enabled: ticked.Count > 0, tooltip: ticked.Count == 0 ? L("Tick a class that can be unlocked.") : null, id: "##guildgo"))
                Start(ticked);
        }
        if (refused != null) Ui.Wrapped(refused, Palette.Danger);
        else if (EndShows) Ui.Wrapped(run.Status, run.Failed ? Palette.Danger : Palette.TextMuted);
    }
}
