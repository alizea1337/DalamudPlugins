using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Configuration;
using Provenance.Core.Logic.Appearance;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Orders;
using Provenance.Core.Logic.SavedPlaces;

namespace Provenance;

/// <summary>Persisted settings and the active order. One class per area.</summary>
[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    public Order Order { get; set; } = new();
    public Core.Logic.Run.ActionJournal Recovery { get; set; } = new();
    public Dictionary<ulong, Modules.Orders.Logic.OrderCheckpoint> InterruptedOrders { get; set; } = new();
    public Modules.Orders.Logic.OrderQueue OrderQueue { get; set; } = new();
    /// <summary>Orders saved to use again (Browse, Favourites), newest first.</summary>
    public List<Modules.Orders.Logic.FavouriteOrder> Favourites { get; set; } = new();
    public StockSettings Stock { get; set; } = new();
    public BuyingSettings Buying { get; set; } = new();
    public ImportSettings Import { get; set; } = new();
    public BrowseSettings Browse { get; set; } = new();
    public WindowSettings Window { get; set; } = new();
    /// <summary>The Cosmic Exploration loop: planet, classes, goal, extras, shopping list, and what runs of each mission came to.</summary>
    public Modules.Cosmic.CosmicSettings Cosmic { get; set; } = new();
    /// <summary>Spots saved for NPCs with /provenance landing: trips to those NPCs end there.</summary>
    public List<Core.Logic.Run.SavedLanding> Landings { get; set; } = new();
    public Modules.Deliveries.DeliverySettings Deliveries { get; set; } = new();
    /// <summary>Allied societies (the Tribes page): the day's goal, which societies, and how.</summary>
    public Modules.Tribes.TribeSettings Tribes { get; set; } = new();
    public Modules.GrandCompany.CompanySettings GrandCompany { get; set; } = new();
    public bool LogbookSellWhenLow { get; set; } = true;
    /// <summary>Provenance's own updates ("Run started", "Stopped.", "Arrived.") show in the chat; errors always do.</summary>
    public bool ChatUpdates { get; set; } = true;
    /// <summary>The crafter jobs (ClassJob rows) whose crafting logs Logbook works through; empty: all of them.</summary>
    public List<uint> LogbookCraftJobs { get; set; } = new();
    public Modules.Logbook.Logic.GatheringLogJobs LogbookGatheringJobs { get; set; }
    /// <summary>The fishing log leaves out the catches only an Ocean Fishing voyage gives (count, list and run).</summary>
    public bool LogbookLeaveOutVoyages { get; set; }
    public Modules.Ocean.OceanSettings Ocean { get; set; } = new();
    public Modules.Levequests.LevequestSettings Levequests { get; set; } = new();
    public Modules.Relics.RelicSettings Relics { get; set; } = new();
    public Dictionary<ulong, Modules.Relics.Logic.RelicRunState> RelicRuns { get; set; } = new();
    public Modules.Diadem.DiademSettings Diadem { get; set; } = new();
    public Modules.Sightseeing.SightseeingSettings Sightseeing { get; set; } = new();
    /// <summary>The Crafter page: the recipe open in the crafting log, how many, and whether to aim for HQ.</summary>
    public Modules.Workbench.WorkbenchSettings Workbench { get; set; } = new();
    /// <summary>What was started last ("order", "cosmic", "deliveries", "tribes"): the compact strip shows that one when nothing runs.</summary>
    public string LastLoop { get; set; } = "";
    public ConsumableSettings Consumables { get; set; } = new();
    public CraftingSettings Crafting { get; set; } = new();
    public RunSettings Run { get; set; } = new();
    public FishingSettings Fishing { get; set; } = new();
    public CombatSettings Combat { get; set; } = new();
    public AfterOrderSettings AfterOrder { get; set; } = new();
    /// <summary>Before the Places page: the one crafting spot. No longer used (the Places page says to add it again); kept so the saved file still matches.</summary>
    public CraftingSpotSettings CraftingSpot { get; set; } = new();
    /// <summary>The Places page: inn rooms, houses and spots to craft at and to go to when a run ends.</summary>
    public PlacesSettings Places { get; set; } = new();
    public SecuritySettings Security { get; set; } = new();
    /// <summary>Provenance's navigation (the Navigation page).</summary>
    public NavigationSettings Navigation { get; set; } = new();
    /// <summary>Timing figures for estimates, adjusted by every run.</summary>
    public Core.Logic.Estimating.Timings Timings { get; set; } = new();
    /// <summary>Last "Check character" result per character (content id).</summary>
    public Dictionary<ulong, CharacterProfile> Characters { get; set; } = new();
    /// <summary>Remembered retainer inventories per character (content id), then per retainer.</summary>
    public Dictionary<ulong, Dictionary<ulong, Core.Data.RetainerStock>> Retainers { get; set; } = new();
    /// <summary>
    /// Items in the bags held for one activity per character (content id): a levequest's hand-in, a relic's components.
    /// Every other activity leaves them alone (<see cref="Core.Game.Reservations"/>).
    /// </summary>
    public Dictionary<ulong, List<Core.Logic.Inventory.ItemReservation>> Reservations { get; set; } = new();
    /// <summary>
    /// A levequest run per character (content id), saved before every irreversible step: the leve, the spend so far, the
    /// sets chosen and confirmed and the pending decision. A run resumes from it after a restart.
    /// </summary>
    public Dictionary<ulong, Modules.Levequests.Logic.LeveRunState> LeveRuns { get; set; } = new();
    /// <summary>
    /// The first-time tour: showing at a step, or over (finished or skipped). Missing in files from before it existed and
    /// in a first file; <see cref="Load"/> works out whether the tour is offered then.
    /// </summary>
    public Core.Logic.Tour.TourProgress? Tour { get; set; }
    /// <summary>Settings, General, "Tell me about new versions": Provenance looks in its feed for a newer release.</summary>
    public bool NewVersionNotices { get; set; } = true;
    /// <summary>The last version this player was told about after an update (null in files from before the notices).</summary>
    public string? LastSeenVersion { get; set; }
    /// <summary>The last newer version from the feed that was announced, so each one is announced once.</summary>
    public string? LastAnnouncedVersion { get; set; }
    /// <summary>
    /// Settings that differ per character (<see cref="CharacterSettings"/>), by character key (<see cref="CharacterKey"/>:
    /// a salted hash, never the content id). Switched into the live fields they mirror at every login
    /// (<see cref="ObserveCharacter"/>). The entry "" is what a character not seen yet starts with: the live fields' values
    /// on the first load with this dictionary (they were saved for all characters before).
    /// </summary>
    public Dictionary<string, CharacterSettings> PerCharacter { get; set; } = new();
    /// <summary>Random, made once per settings file, so a key of <see cref="PerCharacter"/> can't be turned back into a content id.</summary>
    public string CharacterSalt { get; set; } = "";
    /// <summary>
    /// The character key whose values the live per-character fields hold (<see cref="CharacterSwitch{T}.Owner"/>): the
    /// logged-in character, after a logout the last one, so changes on the title screen stay theirs across a restart. Null
    /// in files from before it was kept.
    /// </summary>
    public string? LastCharacter { get; set; }

    /// <summary>There was no settings file at load: a first install. Not saved (only public properties are).</summary>
    internal bool FirstInstall { get; private set; }

    private CharacterSwitch<CharacterSettings>? characterSwitch;
    private ulong keyedContentId;
    private string? characterKey;

    public void Save()
    {
        if (characterSwitch != null)
        {
            characterSwitch.Capture();
            LastCharacter = characterSwitch.Owner;
        }
        Services.PluginInterface.SavePluginConfig(this);
    }

    /// <summary>
    /// Every frame, first: the logged-in character's content id (0 while nobody is). At a login the character's own
    /// per-character settings are switched in; at a logout they are kept. Framework thread.
    /// </summary>
    internal void ObserveCharacter(ulong contentId)
    {
        if (characterSwitch == null) return;
        if (contentId != keyedContentId)
        {
            keyedContentId = contentId;
            characterKey = contentId == 0 ? null : CharacterKey.For(contentId, CharacterSalt);
        }
        if (characterSwitch.Observe(characterKey)) Save();
    }

    /// <summary>
    /// The settings kept per character: each row ties a live field to its <see cref="CharacterSettings"/> property. A new
    /// per-character setting is a property there and a row here.
    /// </summary>
    private static readonly CharacterValues<Configuration, CharacterSettings> CharacterRows = new CharacterValues<Configuration, CharacterSettings>()
        .Value(c => c.Levequests.Job, (c, v) => c.Levequests.Job = v, k => k.LevequestsJob, (k, v) => k.LevequestsJob = v)
        .Value(c => c.Combat.ClassJob, (c, v) => c.Combat.ClassJob = v, k => k.CombatJob, (k, v) => k.CombatJob = v)
        .Value(c => c.Run.BellAetheryte, (c, v) => c.Run.BellAetheryte = v, k => k.BellAetheryte, (k, v) => k.BellAetheryte = v)
        .Optional(c => c.Tribes.Goal, (c, v) => c.Tribes.Goal = v, k => k.TribesGoal, (k, v) => k.TribesGoal = v)
        .Set(c => c.Tribes.LeftOut, (c, v) => c.Tribes.LeftOut = v, k => k.TribesLeftOut, (k, v) => k.TribesLeftOut = v)
        .Optional(c => c.Deliveries.Goal, (c, v) => c.Deliveries.Goal = v, k => k.DeliveriesGoal, (k, v) => k.DeliveriesGoal = v)
        .Set(c => c.Deliveries.LeftOut, (c, v) => c.Deliveries.LeftOut = v, k => k.DeliveriesLeftOut, (k, v) => k.DeliveriesLeftOut = v)
        .Value(c => c.AfterOrder.Place, (c, v) => c.AfterOrder.Place = v, k => k.AfterOrder, (k, v) => k.AfterOrder = v)
        .Value(c => c.AfterOrder.AfterCosmic, (c, v) => c.AfterOrder.AfterCosmic = v, k => k.AfterCosmic, (k, v) => k.AfterCosmic = v)
        .Set(c => PlaceList.Ticked(c.Places.List, p => p.CraftHere), (c, v) => PlaceList.Tick(c.Places.List, v, (p, on) => p.CraftHere = on), k => k.CraftHerePlaces, (k, v) => k.CraftHerePlaces = v)
        .Set(c => PlaceList.Ticked(c.Places.List, p => p.AfterRun), (c, v) => PlaceList.Tick(c.Places.List, v, (p, on) => p.AfterRun = on), k => k.AfterRunPlaces, (k, v) => k.AfterRunPlaces = v);

    /// <summary>
    /// A place left the Places page: its id leaves every character's ticks too, as a later place may get the same id.
    /// </summary>
    internal void ForgetPlace(int id)
    {
        foreach (var kept in PerCharacter.Values)
        {
            kept.CraftHerePlaces?.Remove(id);
            kept.AfterRunPlaces?.Remove(id);
        }
    }

    public static Configuration Load()
    {
        var saved = Services.PluginInterface.GetPluginConfig() as Configuration;
        var c = saved ?? new Configuration();
        c.FirstInstall = saved == null;
        // Sections added in later versions are null in older files.
        c.Order ??= new();
        c.Recovery ??= new();
        c.Recovery.Pending ??= new();
        c.InterruptedOrders ??= new();
        c.Order.Lines ??= new();
        c.Stock ??= new();
        c.Buying ??= new();
        c.Import ??= new();
        c.Browse ??= new();
        // "Quests & other" is no longer a filter; a saved pick of it would hide everything.
        c.Browse.PlaceMask &= (int)(Core.Logic.Catalog.Place.OpenWorld | Core.Logic.Catalog.Place.Diadem | Core.Logic.Catalog.Place.CosmicExploration | Core.Logic.Catalog.Place.OceanFishing);
        c.Window ??= new();
        if (c.Window.TextScale <= 0) c.Window.TextScale = c.Window.Scale;
        c.Window.Colors ??= new();
        c.Window.EmberColors ??= WindowSettings.NewEmberColors();
        if (!Enum.IsDefined(c.Window.TooltipSize)) c.Window.TooltipSize = TooltipSize.Normal;
        c.Cosmic ??= new();
        c.Cosmic.Classes ??= new();
        c.Cosmic.Shopping ??= new();
        c.Cosmic.Shopping.RemoveAll(w => w == null || w.ItemId == 0 || w.Count <= 0);
        foreach (var wish in c.Cosmic.Shopping) wish.Count = Math.Min(999, wish.Count);
        c.Cosmic.LevelTarget = Math.Clamp(c.Cosmic.LevelTarget, Modules.Cosmic.Logic.CosmicGoals.FirstLevel, Modules.Cosmic.Logic.CosmicGoals.LastLevel);
        c.Cosmic.Records ??= new();
        // Before 0.19.5 a mission stopped after the crafts its objective names, so what it learned undersold it.
        if (c.Cosmic.RecordsVersion < 2)
        {
            c.Cosmic.Records.Clear();
            c.Cosmic.RecordsVersion = 2;
        }
        c.Characters ??= new();
        c.Tribes ??= new();
        c.Ocean ??= new();
        c.Levequests ??= new();
        c.Relics ??= new();
        c.Relics.Classes ??= new();
        c.Relics.LastFinished ??= new();
        c.Relics.CompletedStages ??= new();
        c.Relics.StagesPerRun = Math.Max(1, c.Relics.StagesPerRun);
        c.Relics.MaxScripsPerRun = Math.Max(0, c.Relics.MaxScripsPerRun);
        c.RelicRuns ??= new();
        c.LeveRuns ??= new();
        c.Diadem ??= new();
        c.Diadem.Shopping ??= [];
        c.Diadem.SkywardClasses ??= [];
        c.Diadem.SkywardDeliveries ??= [];
        c.Diadem.SkywardClasses.RemoveAll(job => job is < 8 or > 18);
        c.Diadem.SkywardTarget = Math.Max(1, c.Diadem.SkywardTarget);
        c.Diadem.Shopping.RemoveAll(w => w == null || w.ItemId == 0 || w.Count <= 0);
        foreach (var wish in c.Diadem.Shopping) wish.Count = Math.Min(999, wish.Count);
        c.Diadem.GatherCount = Math.Clamp(c.Diadem.GatherCount, 1, 9999);
        c.Workbench ??= new();
        c.Workbench.Crafts = Math.Clamp(c.Workbench.Crafts, 1, Modules.Workbench.Logic.BagCrafts.Limit);
        c.Tribes.LeftOut ??= new();
        c.GrandCompany ??= new();
        c.Consumables ??= new();
        c.Crafting ??= new();
        c.Run ??= new();
        c.Fishing ??= new();
        c.Fishing.SpareBait = Math.Clamp(c.Fishing.SpareBait, 0, 999);
        c.Fishing.WindowLeadMinutes = Math.Clamp(c.Fishing.WindowLeadMinutes, 0, 30);
        c.Combat ??= new();
        c.AfterOrder ??= new();
        c.CraftingSpot ??= new();
        c.Places ??= new();
        c.Places.List ??= new();
        c.Places.HomeBells ??= new();
        c.Favourites ??= new();
        c.OrderQueue ??= new();
        c.OrderQueue.Pending ??= new();
        c.Security ??= new();
        c.Navigation ??= new();
        if (!Enum.IsDefined(c.Navigation.BuildSpeed)) c.Navigation.BuildSpeed = Core.Logic.Nav.Maps.MapBuildSpeed.Normal;
        c.Retainers ??= new();
        c.Timings ??= new();
        c.Consumables.CraftFood ??= new();
        c.Consumables.CraftMedicine ??= new();
        c.Consumables.GatherFood ??= new();
        c.Consumables.GatherMedicine ??= new();
        c.Deliveries ??= new();
        c.Deliveries.LeftOut ??= new();
        c.PerCharacter ??= new();
        foreach (var key in c.PerCharacter.Where(e => e.Value == null).Select(e => e.Key).ToList()) c.PerCharacter.Remove(key);
        // Entries saved before a setting was kept per character take the shared value it had until now.
        foreach (var mine in c.PerCharacter.Values) CharacterRows.Fill(mine, c);
        if (string.IsNullOrEmpty(c.CharacterSalt)) c.CharacterSalt = CharacterKey.NewSalt();
        // After every section above exists: the first load with it takes the live values as every character's start.
        c.characterSwitch = new(c.PerCharacter, c.LastCharacter, () => CharacterRows.Read(c), k => CharacterRows.Write(k, c), CharacterRows.Same);
        if (c.Tour == null)
        {
            // New users get the tour the first time the window opens, and a first file starts with the recommended safety.
            var hadFile = saved != null;
            c.Tour = Core.Logic.Tour.NewUser.StartingTour(hadFile, new Core.Logic.Tour.UseSignals
            {
                CharacterChecked = c.Characters.Count > 0,
                OrderUsed = !c.Order.IsEmpty,
                FavouritesSaved = c.Favourites.Count > 0,
                PlacesSaved = c.Places.List.Count > 0 || c.CraftingSpot.IsSet,
                LandingsSaved = c.Landings.Count > 0,
                SomethingStarted = !string.IsNullOrEmpty(c.LastLoop),
                RetainersSeen = c.Retainers.Count > 0,
                CosmicRecorded = c.Cosmic.Records.Count > 0,
            });
            if (Core.Logic.Tour.NewUser.GetsSafetyDefaults(hadFile))
            {
                c.Security.UseNewUserDefaults();
                c.Tour.SafetyDefaultsSet = true;
            }
        }
        return c;
    }
}

/// <summary>Which owned items count against the order. Worn gear and the Armoury Chest only do for ordered items, with <see cref="CountFinishedItems"/>.</summary>
[Serializable]
public sealed class StockSettings
{
    public bool Inventory { get; set; } = true;
    public bool Saddlebag { get; set; } = true;
    public bool Retainers { get; set; } = true;
    /// <summary>Count finished items already owned against the order.</summary>
    public bool CountFinishedItems { get; set; } = false;
}

[Serializable]
public sealed class BuyingSettings
{
    /// <summary>Most gil per unit the run may pay a vendor. 0 means no limit.</summary>
    public uint VendorMaxPrice { get; set; } = 2000;
    /// <summary>Buy vendor-sold materials instead of gathering or fishing them.</summary>
    public bool PreferVendor { get; set; } = true;
}

[Serializable]
public sealed class ImportSettings
{
    public bool IgnoreTeamcraftProgress { get; set; } = false;
    /// <summary>Imports replace the order (true) or add to it (false).</summary>
    public bool Replace { get; set; } = true;
}

[Serializable]
public sealed class BrowseSettings
{
    /// <summary>Bit per job (Carpenter = bit 0 to Fisher = bit 10), plus BrowseEntry.DropBit for monster drops. 0 shows everything.</summary>
    public int JobMask { get; set; } = 0;
    /// <summary>Bits of <see cref="Core.Logic.Catalog.Place"/>: the open world, the Diadem and so on. 0 shows everything.</summary>
    public int PlaceMask { get; set; } = 0;
    public int MinLevel { get; set; } = 1;
    public int MaxLevel { get; set; } = 100;
    /// <summary>The Favourites chip is on: the saved orders show instead of the items.</summary>
    public bool ShowFavourites { get; set; }
    /// <summary>The search as last typed (words and filters), kept between sessions like the chips.</summary>
    public string Query { get; set; } = "";
}

[Serializable]
public sealed class RunSettings
{
    public int CrowdedSpotPlayers { get; set; }
    /// <summary>Craft what already can be crafted while only closed timed nodes are left.</summary>
    public bool CraftWhileWaiting { get; set; } = true;
    /// <summary>Real minutes before a timed node opens to hand back to gathering.</summary>
    public int TimedLeadMinutes { get; set; } = 2;
    /// <summary>Set out for a timed node within the gathering lead and wait somewhere safe during longer gaps.</summary>
    public bool TravelAhead { get; set; } = true;
    /// <summary>While flying or walking to a gathering spot, call it empty as soon as the nearby object table shows no node, instead of landing first.</summary>
    public bool CheckNodesFromTheAir { get; set; } = true;
    /// <summary>After gathering, throw away what came in over the order's amount (normal quality, main bags).</summary>
    public bool DiscardExtras { get; set; } = true;
    /// <summary>With <see cref="DiscardExtras"/>: also throw away extras of items that only grow on timed nodes.</summary>
    public bool DiscardTimedExtras { get; set; } = true;
    /// <summary>Before a collectable on a regular node, wait next to it until there's GP for the full rotation.</summary>
    public bool WaitForCollectableGp { get; set; } = true;
    /// <summary>With <see cref="WaitForCollectableGp"/>: don't wait for GP at a collectable node; use the best rotation the GP now affords (a cordial is still drunk when one is ready).</summary>
    public bool SkipCollectableGpWait { get; set; }
    /// <summary>With <see cref="WaitForCollectableGp"/>: drink a cordial from the bags instead of waiting.</summary>
    public bool UseCordials { get; set; } = true;
    /// <summary>While a timed node of the order opens within 15 minutes, regular nodes spend only the GP its rotation won't need.</summary>
    public bool KeepGpForTimedNodes { get; set; } = true;
    /// <summary>When a needed master book or folklore tome costs more scrips than you have, earn them first with collectables.</summary>
    public bool EarnScrips { get; set; } = true;
    /// <summary>Extract materia from fully spiritbonded gear between nodes.</summary>
    public bool ExtractMateria { get; set; } = true;
    /// <summary>Aetherially reduce spare collectables when the bags fill up (never ones the order needs).</summary>
    public bool ReduceCollectables { get; set; } = true;
    /// <summary>
    /// Aetheryte to teleport to for a summoning bell when none is nearby (8 = Limsa Lominsa Lower Decks). Per character: the
    /// logged-in character's, from <see cref="Configuration.PerCharacter"/>; saved here as the last one's, and the source
    /// of every character's start in files from before.
    /// </summary>
    public uint BellAetheryte { get; set; } = 8;
}

/// <summary>Fishing in a run: bait, buffs and what happens to fish caught on the side.</summary>
[Serializable]
public sealed class FishingSettings
{
    /// <summary>Buy the bait a fish needs from a gil vendor before fishing, and again when it runs out.</summary>
    public bool BuyBait { get; set; } = true;
    /// <summary>Bait bought on top of the estimate, per kind.</summary>
    public int SpareBait { get; set; } = 20;
    /// <summary>When a fish's own bait can't be bought for gil (scrips, crafted), fish with Versatile Lure instead.</summary>
    public bool VersatileLureFallback { get; set; } = true;
    /// <summary>Use Chum, Patience, Surface Slap, Identical Cast and the lures when the catch plan calls for them.</summary>
    public bool UseBuffs { get; set; } = true;
    /// <summary>Drink cordials for fishing GP.</summary>
    public bool UseCordials { get; set; } = true;
    /// <summary>Real minutes before a fish's window opens to be at the spot (catching the fish for Fisher's Intuition comes on top).</summary>
    public int WindowLeadMinutes { get; set; } = 3;
    /// <summary>After fishing, throw away fish caught on the side that the order doesn't need (main bags only).</summary>
    public bool DiscardByCatch { get; set; } = true;
    /// <summary>
    /// Fish for items from aetherial reduction too, not only gather for them. Off: only gathered collectables are
    /// reduced, and an item that only comes from fish is one to get yourself.
    /// </summary>
    public bool FishForReduction { get; set; } = false;
    /// <summary>When scrips are short, collectable fish may be among the ways to earn them. Off by default: untested, and fishing can take long.</summary>
    public bool FishForScrips { get; set; } = false;
    /// <summary>Show the fish timer window while fishing (the bite times of the fish at the spot and the time since the cast).</summary>
    public bool ShowFishTimer { get; set; } = true;
}

/// <summary>Provenance's navigation, on the Navigation page: how it builds the maps and what it shows while it moves the character.</summary>
[Serializable]
public sealed class NavigationSettings
{
    /// <summary>
    /// No longer used: the switch between Provenance's own navigation and another plugin's. Provenance's own navigation always
    /// moves the character now; kept so the saved file still matches.
    /// </summary>
    public bool UseOwn { get; set; } = true;
    /// <summary>"Map building": how much of the PC building maps may take.</summary>
    public Core.Logic.Nav.Maps.MapBuildSpeed BuildSpeed { get; set; } = Core.Logic.Nav.Maps.MapBuildSpeed.Normal;
    /// <summary>
    /// Which search finds the ways over the ground; null: what the version uses (<see cref="Core.Logic.Nav.Ground.WaySearches.Default"/>). Not on the page:
    /// it is changed in the saved file (0: Detour's), to go back to the old search without a new version should the new one lead somewhere wrong.
    /// Null, not the version's search by name: the file is written whole, and would hold every player to it when a later version turns back.
    /// </summary>
    public Core.Logic.Nav.Ground.WaySearch? WaySearch { get; set; }
    /// <summary>"Show the path and map": the ground map near the character and the last path, drawn in the world.</summary>
    public bool ShowPathAndMap { get; set; }
    /// <summary>"Also draw the mapped ground", under "Show the path and map": off, only the trip's path is drawn.</summary>
    public bool ShowMapGround { get; set; } = true;
    /// <summary>"Turn the camera the way the character is going" while Provenance's own navigation moves it. Off: the camera is left alone.</summary>
    public bool TurnCamera { get; set; }
    /// <summary>"Aetheryte Tickets": when the game asks whether to spend a ticket on a teleport, leave it to the player
    /// (Ask), use a ticket, or pay gil. Provenance answers only that question, recognised by the game's own text.</summary>
    public Core.Logic.Nav.Move.TicketUse TicketUse { get; set; } = Core.Logic.Nav.Move.TicketUse.Ask;
    /// <summary>"Preferred city for shopping": where runs buy an item for gil when that city sells it too.</summary>
    public Core.Logic.Planning.ShopCity ShopCity { get; set; } = Core.Logic.Planning.ShopCity.Nearest;
}

/// <summary>The Security tab: getting unstuck, trades, other plugins, the tripwire, and limits for a run.</summary>
[Serializable]
public sealed class SecuritySettings
{
    /// <summary>Jump, back off and side-step before teleporting when a walk gets stuck.</summary>
    public bool AdvancedUnstuck { get; set; } = true;
    /// <summary>Seconds without real progress that count as stuck.</summary>
    public int StuckSeconds { get; set; } = 6;
    /// <summary>Cancel trade windows other players open.</summary>
    public bool DeclineTrades { get; set; } = true;
    /// <summary>Only while a run is going (otherwise always).</summary>
    public bool TradesOnlyDuringRuns { get; set; } = true;
    /// <summary>
    /// While a run works, ask YesAlready and TextAdvance to stand aside (their stop lists); they carry on when it
    /// pauses, finishes or stops. Files from before it existed load with it on.
    /// </summary>
    public bool PauseOtherPlugins { get; set; } = true;
    /// <summary>
    /// Provenance switched AutoHook off for a run that fishes and hasn't switched it back on yet. Kept in the file so a
    /// crash, or Dalamud unloading AutoHook first, doesn't leave it off: it's switched back on once it's loaded again.
    /// </summary>
    public bool AutoHookSwitchedOff { get; set; }
    /// <summary>
    /// While a run works (or Provenance's own movement moves the character), keep the game's inactivity timers at zero so
    /// the character isn't marked away or logged out for inactivity. Never for an idle player or one already away.
    /// </summary>
    public bool StayActiveDuringRuns { get; set; } = true;
    /// <summary>
    /// While a run or the Cosmic loop works: the character moved to another zone, or far within the zone in an instant,
    /// with nothing explaining it (a cast, an interaction, a knock-out, a duty, Provenance's own trip) stops everything.
    /// </summary>
    public bool StopWhenMoved { get; set; } = true;
    /// <summary>While a run works: a player with a game master's online status anywhere around stops everything.</summary>
    public bool StopForGameMaster { get; set; } = true;
    /// <summary>While a run works: a player who appears close by without walking there (not at an aetheryte, not in the party).</summary>
    public bool StopWhenPlayerAppears { get; set; }
    /// <summary>While a run works: a player close by whom the game doesn't draw, for a few seconds.</summary>
    public bool StopForHiddenPlayer { get; set; }
    /// <summary>What counts as close by for those two, in yalms.</summary>
    public int NearbyYalms { get; set; } = 15;
    /// <summary>Most gil a run may spend at vendors. 0: no limit (besides the price cap per item).</summary>
    public int MaxGilPerRun { get; set; }
    /// <summary>Stop a run after this many minutes (after the craft under way). 0: no limit.</summary>
    public int MaxRunMinutes { get; set; }
    /// <summary>Knock-outs a run gets back up from before it stops.</summary>
    public int MaxKnockOuts { get; set; } = 3;
    /// <summary>A run stops when only this many inventory slots are free.</summary>
    public int MinFreeSlots { get; set; } = 2;

    /// <summary>
    /// The tour's Safety step, "Use recommended": what it shows (trades, the tripwire and how near counts as close by, the
    /// gil and time limits) to the recommended values.
    /// </summary>
    public void UseRecommended()
    {
        DeclineTrades = Core.Logic.Tour.Recommended.DeclineTrades;
        TradesOnlyDuringRuns = Core.Logic.Tour.Recommended.TradesOnlyDuringRuns;
        StopWhenMoved = Core.Logic.Tour.Recommended.StopWhenMoved;
        StopForGameMaster = Core.Logic.Tour.Recommended.StopForGameMaster;
        StopWhenPlayerAppears = Core.Logic.Tour.Recommended.StopWhenPlayerAppears;
        StopForHiddenPlayer = Core.Logic.Tour.Recommended.StopForHiddenPlayer;
        NearbyYalms = Core.Logic.Tour.Recommended.NearbyYalms;
        MaxRunMinutes = Core.Logic.Tour.Recommended.MaxRunMinutes;
        MaxGilPerRun = Core.Logic.Tour.Recommended.MaxGilPerRun;
    }

    /// <summary>
    /// A first settings file: all of the Security page at the recommended values. Some differ from the property defaults
    /// above (stuck after 5 seconds, the hidden player's stop, 50 yalms); those defaults stay, so a file from before that
    /// lacks a property keeps behaving as it did.
    /// </summary>
    public void UseNewUserDefaults()
    {
        UseRecommended();
        AdvancedUnstuck = Core.Logic.Tour.Recommended.AdvancedUnstuck;
        StuckSeconds = Core.Logic.Tour.Recommended.StuckSeconds;
        PauseOtherPlugins = Core.Logic.Tour.Recommended.PauseOtherPlugins;
        MaxKnockOuts = Core.Logic.Tour.Recommended.MaxKnockOuts;
        MinFreeSlots = Core.Logic.Tour.Recommended.MinFreeSlots;
    }
}

/// <summary>Where to go after an order. Inn, Home and CraftingSpot are from before the Places page: they behave as Stay until <see cref="SavedPlace"/> is picked.</summary>
public enum AfterOrderPlace { Stay, WhereStarted, Inn, Home, CraftingSpot, SavedPlace }

/// <summary>What kind of place a crafting spot is in, which decides how a run gets there.</summary>
public enum CraftingSpotKind { OpenWorld, InnRoom, House, Apartment }

/// <summary>
/// A spot saved where you stood (in your house, apartment, an inn room or out in the world) that the run walks
/// to before it crafts. Houses and apartments are found again through the teleport list.
/// </summary>
[Serializable]
public sealed class CraftingSpotSettings
{
    /// <summary>Go there before crafting.</summary>
    public bool Enabled { get; set; }
    public CraftingSpotKind Kind { get; set; }
    /// <summary>The zone the spot is in (for a house or apartment, its inside); 0 while nothing is saved.</summary>
    public uint Territory { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    /// <summary>"Inside Mist, ward 5, plot 12 (free company house)", "Inn room in Limsa Lominsa", or the zone.</summary>
    public string Label { get; set; } = "";
    /// <summary>House or apartment: the housing district outside, the ward and plot (0-based), the apartment's room, the world.</summary>
    public uint District { get; set; }
    public int Ward { get; set; }
    public int Plot { get; set; }
    public int Room { get; set; }
    public uint World { get; set; }
    /// <summary>House or apartment: its entry in the teleport list.</summary>
    public uint Aetheryte { get; set; }
    public byte SubIndex { get; set; }

    public bool IsSet => Territory != 0;
}

/// <summary>The Places page: the places, and what a run does in a zone with no crafting place.</summary>
[Serializable]
public sealed class PlacesSettings
{
    public List<Core.Logic.SavedPlaces.SavedPlace> List { get; set; } = new();
    /// <summary>Personally owned homes in which this character has seen a targetable summoning bell.</summary>
    public Dictionary<ulong, HashSet<Core.Logic.SavedPlaces.EstateAddress>> HomeBells { get; set; } = new();
    /// <summary>Choose among all eligible places for an order, including ones farther away.</summary>
    public bool RandomOrderCraftingPlace { get; set; }
    /// <summary>When the zone the run crafts in has no crafting place (Cosmic Exploration always crafts where it's safe).</summary>
    public Core.Logic.SavedPlaces.NoPlaceRule WhenNoPlace { get; set; } = Core.Logic.SavedPlaces.NoPlaceRule.CraftWhereSafe;
    /// <summary>The Places page's note that the earlier crafting spot and end-of-run place weren't moved there was dismissed.</summary>
    public bool OldPlacesNoteDismissed { get; set; }
}

/// <summary>Text size of the tooltips (12, 14, 16, 18 and 20 px).</summary>
public enum TooltipSize { Small, Normal, Large, Larger, Largest }

/// <summary>Where to go once an order is finished.</summary>
[Serializable]
public sealed class AfterOrderSettings
{
    /// <summary>Per character, with <see cref="AfterCosmic"/> (<see cref="Configuration.PerCharacter"/>); saved here as the last one's.</summary>
    public AfterOrderPlace Place { get; set; } = AfterOrderPlace.Stay;
    /// <summary>Innkeeper (ENpcBase) of the inn picked.</summary>
    public uint InnNpc { get; set; }
    /// <summary>House or apartment from the teleport list: its aetheryte and sub index.</summary>
    public uint HomeAetheryte { get; set; }
    public byte HomeSubIndex { get; set; }
    public string HomeLabel { get; set; } = "";
    /// <summary>The Cosmic Exploration loop goes there too when it finishes on its own (goal, time limit, shopping list).</summary>
    public bool AfterCosmic { get; set; }
}

/// <summary>
/// Fighting with a basic combo (Settings, Monster drops): farming monster drops in an order run, and in the Tribes run
/// the battle societies' dailies and the fights of the Ixal's dailies.
/// </summary>
[Serializable]
public sealed class CombatSettings
{
    /// <summary>
    /// Combat job (ClassJob row) to fight with, in its highest item level gearset. 0: none picked yet (monster drops
    /// then wait for one; battle dailies are only taken on a combat job that's already on). Per character: the logged-in
    /// character's, from <see cref="Configuration.PerCharacter"/>; saved here as the last one's, and the source of every
    /// character's start in files from before.
    /// </summary>
    public uint ClassJob { get; set; }
    /// <summary>Summon the chocobo companion with Gysahl Greens from the bags.</summary>
    public bool Chocobo { get; set; } = true;
    /// <summary>Chocobo stance (BuddyAction row): 4 free, 5 defender, 6 attacker, 7 healer.</summary>
    public uint ChocoboStance { get; set; } = 6;
    /// <summary>Use the job's heal or defensive action below this much health (percent).</summary>
    public int HealBelow { get; set; } = 50;
}

[Serializable]
public sealed class CraftingSettings
{
    /// <summary>Self-repair when any equipped piece drops below this percentage. 0 turns repairing off.</summary>
    public int RepairBelow { get; set; } = 20;
    /// <summary>Default HQ wish for items added to the order (per item it can be changed); intermediates always get the fastest rotation.</summary>
    public bool AimForHq { get; set; } = true;
    /// <summary>Let rotations use Heart and Soul and Quick Innovation when a specialist soul is equipped.</summary>
    public bool UseSpecialistActions { get; set; } = true;
    /// <summary>
    /// On a Good, Excellent or Poor step of an HQ craft or a collectable, have Raphael work out the rest of the rotation again from
    /// there (raphael-cli's serve mode); without an answer in time, make one small change to the rotation when the simulator
    /// says it ends with more quality and still finishes (Precise Touch, Tricks of the Trade, Intensive Synthesis, or a later
    /// action brought forward). Settings files from before have it on.
    /// </summary>
    public bool ReactToConditions { get; set; } = true;
    /// <summary>Allow chance actions on supported expert recipes when adapting and the planned rotation falls short.</summary>
    public bool AllowExpertRisk { get; set; } = true;
    internal bool ExpertRiskEnabled => ReactToConditions && AllowExpertRisk;
    /// <summary>
    /// Use the game's Quick Synthesis for crafts that want no quality when the crafter is far above the recipe
    /// (<see cref="Core.Logic.Crafting.QuickSynthesis"/>). Off until the player turns it on.
    /// </summary>
    public bool QuickSynthesisFarAbove { get; set; }
}

/// <summary>Food and medicine to use while crafting and while gathering. None picked: no consumables.</summary>
[Serializable]
public sealed class ConsumableSettings
{
    public ConsumableChoice CraftFood { get; set; } = new();
    public ConsumableChoice CraftMedicine { get; set; } = new();
    public ConsumableChoice GatherFood { get; set; } = new();
    public ConsumableChoice GatherMedicine { get; set; } = new();

    public (ConsumableChoice Food, ConsumableChoice Medicine) For(Discipline d)
        => d == Discipline.Hand ? (CraftFood, CraftMedicine) : (GatherFood, GatherMedicine);
}

[Serializable]
public sealed class WindowSettings
{
    /// <summary>Title of the page that was open when the window closed.</summary>
    public string LastPage { get; set; } = "";
    /// <summary>Show the small run strip instead of the full window.</summary>
    public bool Compact { get; set; } = false;
    /// <summary>Sidebar groups opened, by name (Expeditions, Settings); the rest show only their own row.</summary>
    public List<string> OpenNav { get; set; } = new();
    /// <summary>Size of the full window, restored when leaving the compact strip.</summary>
    public float FullWidth { get; set; } = 1100;
    public float FullHeight { get; set; } = 720;
    /// <summary>Where the full window was when the compact card took its place (screen pixels); null until known.</summary>
    public float? FullX { get; set; }
    public float? FullY { get; set; }
    /// <summary>Where the compact card was when the full window took its place (screen pixels); null until known.</summary>
    public float? CompactX { get; set; }
    public float? CompactY { get; set; }
    /// <summary>The language of Provenance's own text; Automatic follows the game (German), else English.</summary>
    public Core.Logic.Text.UiLanguage Language { get; set; } = Core.Logic.Text.UiLanguage.Automatic;
    /// <summary>Pages, the sidebar and switches change in place instead of sliding; fades stay, shorter.</summary>
    public bool ReduceMotion { get; set; } = false;
    /// <summary>How big the text in tooltips is.</summary>
    public TooltipSize TooltipSize { get; set; } = TooltipSize.Normal;
    /// <summary>Interface scale in percent (75 to 150): spacing, buttons, icons and the window, on top of Dalamud's own scale.</summary>
    public int Scale { get; set; } = 100;
    /// <summary>
    /// Text size in percent (75 to 150): the window's text, apart from the interface scale. Unset (-1) in files from
    /// before it existed, where the interface size set the text too; it starts at that size then (see Load).
    /// </summary>
    public int TextScale { get; set; } = -1;
    /// <summary>Keep the original settings under their saved name for Sea Glass.</summary>
    public ColorSettings Colors { get; set; } = new();
    public ColorSettings EmberColors { get; set; } = NewEmberColors();
    public bool? SeaGlass { get; set; } = true;

    public ColorSettings ActiveColors() => SeaGlass == false ? EmberColors : Colors;
    public ThemeColors ThemeDefaults() => ThemeColors.For(SeaGlass);

    internal static ColorSettings NewEmberColors()
    {
        var colors = new ColorSettings();
        colors.Reset(ThemeColors.PhoenixEmber);
        return colors;
    }

    /// <summary>The interface scale as a factor (1 = 100%), kept within what the settings offer.</summary>
    public float ScaleFactor => Math.Clamp(Scale, 50, 200) / 100f;
    /// <summary>The text size as a factor (1 = 100%), kept within what the settings offer.</summary>
    public float TextScaleFactor => Math.Clamp(TextScale, 50, 200) / 100f;
}

/// <summary>
/// The settings that differ per character (<see cref="Configuration.PerCharacter"/>), a copy of the live fields they mirror
/// (the rows of <c>Configuration.CharacterRows</c>): the class the Levequests page shows, the combat job, the summoning bell's
/// aetheryte, the Tribes and Deliveries goals and left-out lists, where to go after an order, and which places are ticked
/// "Craft here" and "Go here when a run ends". Null: not kept for this character yet (an entry saved before that setting
/// was kept per character), filled on load with the shared value; the goals' null is "none picked". Field names are saved
/// in the settings file: never rename them.
/// </summary>
[Serializable]
public sealed class CharacterSettings
{
    public uint? LevequestsJob { get; set; }
    public uint? CombatJob { get; set; }
    public uint? BellAetheryte { get; set; }
    public Modules.Tribes.Logic.TribeGoal? TribesGoal { get; set; }
    public HashSet<uint>? TribesLeftOut { get; set; }
    public Modules.Deliveries.Logic.DeliveryGoal? DeliveriesGoal { get; set; }
    public HashSet<uint>? DeliveriesLeftOut { get; set; }
    public AfterOrderPlace? AfterOrder { get; set; }
    public bool? AfterCosmic { get; set; }
    /// <summary>Ids of the places (<see cref="PlacesSettings.List"/>) ticked "Craft here".</summary>
    public HashSet<int>? CraftHerePlaces { get; set; }
    /// <summary>Ids of the places ticked "Go here when a run ends".</summary>
    public HashSet<int>? AfterRunPlaces { get; set; }
}

/// <summary>The four colours picked on the Interface page, as 0xRRGGBB; the other shades are worked out from them.</summary>
public sealed class ColorSettings : ThemePicks;
