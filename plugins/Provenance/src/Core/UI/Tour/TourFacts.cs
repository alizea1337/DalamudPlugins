using System.Linq;
using Provenance.Core.Game;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Tour;
using Provenance.Core.UI.Pages;

namespace Provenance.Core.UI.Tour;

/// <summary>What the tour's checks look at, read live from the settings, the last character check and the plugins.</summary>
internal static class TourFacts
{
    public static PluginPresence Vnav()
    {
        var installed = Services.PluginInterface.InstalledPlugins.FirstOrDefault(p => p.InternalName == TourChecks.Vnavmesh);
        return installed == null ? PluginPresence.NotInstalled : installed.IsLoaded ? PluginPresence.Loaded : PluginPresence.Disabled;
    }

    public static SetupFacts Read(CoreContext core)
    {
        var c = core.Config;
        var profile = core.Plans.Profile;
        var sec = c.Security;
        return new SetupFacts
        {
            Vnav = Vnav(),
            OwnNavigation = c.Navigation.UseOwn,
            Others = OtherPlugins.State,
            PauseOthers = sec.PauseOtherPlugins,
            CharacterChecked = profile != null,
            JobsWithoutGearset = profile == null ? null
                : ClassJobs.Crafters.Concat(ClassJobs.Gatherers)
                    .Where(j => profile.Job(j) is { Level: > 0, Source: StatSource.None })
                    .Select(ClassJobs.Abbreviation).ToList(),
            CraftersWithGearset = profile?.Jobs.Count(j => ClassJobs.IsCrafter(j.ClassJobId) && j.Source != StatSource.None) ?? 0,
            GatherersWithGearset = profile?.Jobs.Count(j => ClassJobs.IsGatherer(j.ClassJobId) && j.Source != StatSource.None) ?? 0,
            CombatJob = c.Combat.ClassJob != 0 ? SettingRows.JobName(c.Combat.ClassJob) : null,
            CraftPlaces = c.Places.List.Count(p => p.CraftHere),
            RandomOrderCraftingPlace = c.Places.RandomOrderCraftingPlace,
            KeptSafeCrafting = c.Tour?.KeptSafeCrafting ?? false,
            CraftFood = c.Consumables.CraftFood.ItemId != 0,
            GatherFood = c.Consumables.GatherFood.ItemId != 0,
            Safety = Safety(sec),
        };
    }

    /// <summary>The Security page's stops, trades and limits, as the tour talks about them.</summary>
    public static SafetySnapshot Safety(SecuritySettings sec) => new()
    {
        StopWhenMoved = sec.StopWhenMoved,
        StopForGameMaster = sec.StopForGameMaster,
        StopWhenPlayerAppears = sec.StopWhenPlayerAppears,
        StopForHiddenPlayer = sec.StopForHiddenPlayer,
        NearbyYalms = sec.NearbyYalms,
        DeclineTrades = sec.DeclineTrades,
        TradesOnlyDuringRuns = sec.TradesOnlyDuringRuns,
        MaxRunMinutes = sec.MaxRunMinutes,
        MaxGil = sec.MaxGilPerRun,
    };
}
