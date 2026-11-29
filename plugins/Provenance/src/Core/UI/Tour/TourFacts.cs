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
            Others = OtherPlugins.State,
            PauseOthers = sec.PauseOtherPlugins,
            CharacterChecked = profile != null,
            CraftersWithGearset = profile?.Jobs.Count(j => ClassJobs.IsCrafter(j.ClassJobId) && j.Source != StatSource.None) ?? 0,
            GatherersWithGearset = profile?.Jobs.Count(j => ClassJobs.IsGatherer(j.ClassJobId) && j.Source != StatSource.None) ?? 0,
            CombatJob = c.Combat.ClassJob != 0 ? SettingRows.JobName(c.Combat.ClassJob) : null,
            CraftPlaces = c.Places.List.Count(p => p.CraftHere),
            KeptSafeCrafting = c.Tour?.KeptSafeCrafting ?? false,
            CraftFood = c.Consumables.CraftFood.ItemId != 0,
            GatherFood = c.Consumables.GatherFood.ItemId != 0,
            StopsOn = (sec.StopWhenMoved ? 1 : 0) + (sec.StopForGameMaster ? 1 : 0) + (sec.StopWhenPlayerAppears ? 1 : 0) + (sec.StopForHiddenPlayer ? 1 : 0),
            MaxRunMinutes = sec.MaxRunMinutes,
            MaxGil = sec.MaxGilPerRun,
        };
    }
}
