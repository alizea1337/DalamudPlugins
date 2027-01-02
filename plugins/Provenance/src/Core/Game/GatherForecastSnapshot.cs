using System;
using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using Dalamud.Game.ClientState.Conditions;
using Provenance.Core.Data;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Gathering;
using Provenance.Core.Workers.Gathering;

namespace Provenance.Core.Game;

/// <summary>Reads the selected item's source and matching job on the framework thread. No live objects leave this method.</summary>
internal static class GatherForecastSnapshot
{
    // The Giving Land's random crystal yield and collectable actions need different models.
    public static bool Supports(GameCatalog catalog, BrowseEntry entry)
        => entry.Kind == BrowseKind.Gather && !Items.IsCrystal(entry.ItemId)
            && GatherForecastSource.Find(catalog.GatherPoints(entry.ItemId), entry.ClassJobId) != null
            && !GameState.GatheredAsCollectable(entry.ItemId);

    public static bool TryRead(CoreContext core, uint itemId,
        [NotNullWhen(true)] out GatherForecastInput? input, out GatherForecastIssue issue)
    {
        input = null;
        issue = GatherForecastIssue.Unavailable;
        if (!Services.Framework.IsInFrameworkUpdateThread || !Services.ClientState.IsLoggedIn || !Services.PlayerState.IsLoaded
            || Services.Condition[ConditionFlag.BetweenAreas] || Services.Condition[ConditionFlag.BetweenAreas51]
            || Services.Condition[ConditionFlag.LoggingOut] || Services.Objects.LocalPlayer is not { } player
            || core.Plans.Catalog is not { } catalog)
            return false;

        issue = GatherForecastIssue.Unsupported;
        if (itemId == 0 || Items.IsCrystal(itemId)) return false;
        if (GameState.GatheredAsCollectable(itemId))
        {
            issue = GatherForecastIssue.Collectable;
            return false;
        }

        var points = catalog.GatherPoints(itemId);
        var current = player.ClassJob.RowId;
        // Prefer live stats on the matching job. A measured saved set can also be used from town.
        ReadOnlySpan<uint> jobs = current == 17 ? [17u, 16u] : [16u, 17u];
        foreach (var job in jobs)
        {
            if (GatherForecastSource.Find(points, job) == null) continue;
            var level = GameState.JobLevel(job);
            var point = GatherForecastSource.Find(points, job, level);
            if (point == null)
            {
                issue = GatherForecastIssue.Requirements;
                continue;
            }

            var savedGear = current != job;
            int[] stats;
            if (savedGear)
            {
                var saved = core.Plans.Profile?.Job(job);
                if (!JobStats.CanForecast(saved, job, level))
                {
                    issue = GatherForecastIssue.WrongJob;
                    continue;
                }
                stats = saved.Stats;
            }
            else stats = GameState.LiveStats(Discipline.Land);

            var basis = catalog.Gather.BaseStats((int)point.GatheringItemLevel);
            if (basis.Gathering <= 0 || basis.Perception <= 0 || stats[0] <= 0 || stats[1] <= 0)
            {
                issue = GatherForecastIssue.MissingStats;
                continue;
            }
            if (catalog.GatherNeedsFor(itemId, j => j == job ? level : 0) is { } needs && stats[1] < needs.Perception)
            {
                issue = GatherForecastIssue.Requirements;
                continue;
            }

            var boon = GatherActions.BaseBoonChance(stats[1], basis.Perception);
            var scenario = new GatherForecastInput
            {
                ItemId = itemId,
                ItemName = catalog.ItemName(itemId),
                Source = FishAccess.Zone(point.TerritoryId),
                Job = job,
                Level = level,
                SavedGear = savedGear,
                MaxGp = savedGear ? stats[2] : (int)player.MaxGp,
                Gp = savedGear ? stats[2] : (int)player.CurrentGp,
                Timed = point.Timed,
                BoonChance = boon,
                BaseBoonChance = boon,
                BountifulYield = level < 68 ? 1 : GatherActions.BountifulBonus(stats[0], basis.Gathering, job),
                Learned = GatherActions.LearnedForSolver(level, job).ToFrozenDictionary(),
                Wise = GatherActions.Learned(GatherAction.Wise, level, job),
            };
            if (!scenario.CanPlan())
            {
                issue = GatherForecastIssue.MissingStats;
                continue;
            }
            input = scenario;
            issue = GatherForecastIssue.None;
            return true;
        }
        return false;
    }
}
