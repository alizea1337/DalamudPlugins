using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Interface;
using Provenance.Core;
using Provenance.Core.Logic.Run;
using Provenance.Core.UI;
using Provenance.Core.UI.Pages;
using Provenance.Core.UI.Theme;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Cosmic.UI;

/// <summary>
/// The compact strip for Cosmic Exploration. It shows while the loop is going, and with nothing else to show when it
/// is set up: no order, and crafters ticked.
/// </summary>
internal sealed class CosmicCompact : ICompactView
{
    private readonly CoreContext core;
    private readonly CosmicModule module;

    public CosmicCompact(CoreContext core, CosmicModule module)
    {
        this.core = core;
        this.module = module;
    }

    public Page? Home => module.Page;

    public CompactClaim Claim => new(module.Loop.Active, Holds: false, LastLoop: null,
        SetUp: core.Config.Order.IsEmpty && core.Config.Cosmic.Classes.Any(c => c is >= 8 and <= 18));

    public CompactState State
    {
        get
        {
            var loop = module.Loop;
            var s = core.Config.Cosmic;
            var credits = module.Planner.Currency(Logic.Planets.Cosmocredit);
            float? fraction = s.Goal == CosmicGoal.Cosmocredits && s.CreditsTarget > 0 ? Math.Clamp((float)credits / s.CreditsTarget, 0f, 1f) : null;
            var goal = s.Goal == CosmicGoal.Cosmocredits ? L($"{credits:N0} of {s.CreditsTarget:N0} Cosmocredits") : L($"{credits:N0} Cosmocredits");
            if (s.Goal == CosmicGoal.ClassLevel)
            {
                var jobs = s.Classes.Where(c => c is >= 8 and <= 18).Distinct().ToList();
                var complete = jobs.Count(c => module.Planner.LevelOf(c) >= s.LevelTarget);
                goal = L($"{complete} of {jobs.Count} classes at level {s.LevelTarget}");
                fraction = jobs.Count == 0 ? null : (float)complete / jobs.Count;
            }
            if (!loop.Active)
                return new(Palette.TextFaint, L("Cosmic Exploration"), L("not running"), fraction, goal);
            var detail = loop.Stopping ? L("stopping after this craft") : loop.Paused ? L("paused") : loop.Pausing ? L("pausing after this craft") : loop.Mission is { } m ? m.Label : loop.Status;
            var parts = loop.Missions == 1 ? L($"{loop.Missions} mission, +{loop.Earned:N0}") : L($"{loop.Missions} missions, +{loop.Earned:N0}");
            return new(loop.Paused || loop.Pausing || loop.Stopping ? Palette.Warn : Palette.Accent, L("Cosmic Exploration"), detail, fraction, $"{goal}, {parts}");
        }
    }

    /// <summary>
    /// The mission under way (its first item's icon), what comes after it, the run's log and the time so far. The loop picks
    /// each mission from the board when it gets there, so the next steps are the ticked missions still to do on gold under
    /// "Selected missions", and otherwise what the mission under way asks for.
    /// </summary>
    public CompactDetails Details
    {
        get
        {
            var loop = module.Loop;
            if (!loop.Active) return CompactDetails.Empty with { Glyph = FontAwesomeIcon.Rocket };
            var catalog = core.Plans.Catalog;
            var log = RunFeed.Latest(loop.Lines);
            CompactNow? current = null;
            if (loop.Mission is { } m)
            {
                var item = m.Steps.Count > 0 ? m.Steps[0].ItemId : m.SuppliedItem;
                var action = loop.CraftStatus.Length > 0 ? loop.CraftStatus : loop.Status;
                current = new(m.Label, action, item != 0 && catalog != null ? catalog.ItemIcon(item) : 0, m.ClassJob);
            }
            var (next, title) = Next(loop.Mission, catalog);
            return new(FontAwesomeIcon.Rocket, current, next, log, CompactText.Timing(null, loop.Elapsed), title);
        }
    }

    private (IReadOnlyList<CompactStep> Steps, string? Title) Next(Logic.CosmicMission? mission, Core.Data.GameCatalog? catalog)
    {
        var s = core.Config.Cosmic;
        // The selector's own reading (made on the framework thread), never the planner's board judgement from here.
        if (s.Goal == CosmicGoal.SelectedMissions && module.Planner.RequestSelection() is { } snapshot)
        {
            var ticked = s.Classes.Where(c => c is >= 8 and <= 18).Distinct().SelectMany(snapshot.For)
                .Where(r => r.Mission.Id != mission?.Id && s.Selection.IsSelected(snapshot.Character, r.Mission, r.Full))
                .Select(r => new CompactStep(r.Mission.Label, Job: r.Mission.ClassJob));
            return (CompactText.First(ticked, RunFeed.NextSteps), L("Still to do on gold"));
        }
        if (mission is not { Targets.Count: > 0 } || catalog == null) return ([], null);
        var asked = mission.Targets.Select(t => new CompactStep(t.Count > 0 ? L($"{t.Count} × {catalog.ItemName(t.ItemId)}") : catalog.ItemName(t.ItemId),
            Icon: catalog.ItemIcon(t.ItemId)));
        return (CompactText.First(asked, RunFeed.NextSteps), L("The mission asks for"));
    }

    public IReadOnlyList<FooterAction> Actions
    {
        get
        {
            var loop = module.Loop;
            if (loop.Active) return CosmicPage.CosmicRunActions(loop).ToList();
            return new List<FooterAction>
            {
                new(L("Start"), Ui.Kind.Primary, FontAwesomeIcon.Play, () => Services.Framework.RunOnFrameworkThread(() =>
                {
                    if (loop.Start() is { } why) Services.Chat.PrintError("[Provenance] " + L($"Can't start Cosmic Exploration: {why}"));
                }), Tooltip: L("Starts the Cosmic Exploration loop.")),
            };
        }
    }
}
