using System;
using System.Linq;
using Dalamud.Game.Command;
using Dalamud.Interface;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.UI;
using Provenance.Core.UI.Pages;
using Provenance.Core.UI.Theme;
using Provenance.Modules.Cosmic.UI;
using Provenance.Modules.Deliveries.UI;
using Provenance.Modules.Orders.Run;
using Provenance.Modules.Orders.UI;
using Provenance.Modules.Tribes.UI;

namespace Provenance;

/// <summary>Plugin entry point: wires services, the window and the per-frame tick.</summary>
public sealed class Plugin : IDalamudPlugin
{
    private const string Command = "/provenance";
    private const string Alias = "/prov";

    public static string Version => Core.CoreContext.Version;

    internal Configuration Config { get; }
    internal PlanService Plans { get; }
    internal Raphael Raphael { get; } = new();
    /// <summary>What the modules get instead of the plugin: the settings, the plan, the activities, the window.</summary>
    internal Core.CoreContext Context { get; }
    // The modules, in the order their activities tick. Only this file knows them by name.
    internal Modules.Orders.OrdersModule Orders { get; }
    internal Modules.Cosmic.CosmicModule Cosmic { get; }
    internal Modules.Deliveries.DeliveriesModule Deliveries { get; }
    internal Modules.Tribes.TribesModule Tribes { get; }
    /// <summary>The Cosmic Exploration plan: per ticked crafter, the missions it reliably golds.</summary>
    internal Modules.Cosmic.Data.CosmicPlanner CosmicPlanner => Cosmic.Planner;
    /// <summary>The Cosmic Exploration mission loop.</summary>
    internal Modules.Cosmic.Run.CosmicRun CosmicLoop => Cosmic.Loop;
    /// <summary>The custom-delivery run.</summary>
    internal Modules.Deliveries.Run.DeliveryRun DeliveryLoop => Deliveries.Loop;
    /// <summary>The week's custom-delivery plan (for the page and the run).</summary>
    internal Modules.Deliveries.Data.DeliveryPlanning DeliveryPlanning => Deliveries.Planning;
    /// <summary>The allied society run (Tribes).</summary>
    internal Modules.Tribes.Run.TribeRun TribeLoop => Tribes.Loop;
    /// <summary>The day's allied society plan (for the pages and the run).</summary>
    internal Modules.Tribes.Data.TribePlanning TribePlanning => Tribes.Planning;
    internal RunEngine Runs => Orders.Runs;
    /// <summary>
    /// The rod-fishing session runner with its fishing hooks: one for the plugin, handed to the order run's fisher and
    /// to the Cosmic loop's fisher missions (only one activity is under way at a time).
    /// </summary>
    private readonly Core.Game.Fishing.Angler angler;
    /// <summary>The order run and the three loops as one: only one is under way at a time.</summary>
    internal Core.Logic.Run.ActivityHost Activities { get; } = new();
    private readonly Core.Workers.Guard guard;
    /// <summary>Trying out the trip to the crafting spot (Settings), outside a run.</summary>
    internal Core.Workers.CraftingSpotTest SpotTest { get; }
    internal MainWindow Main { get; }
    /// <summary>The entry in the server info bar that opens and closes the window.</summary>
    private ServerBar? serverBar;

    private readonly WindowSystem windows = new("Provenance");
    private readonly Fonts fonts;

    public Plugin(IDalamudPluginInterface pluginInterface)
    {
        pluginInterface.Create<Services>();
        ECommons.ECommonsMain.Init(pluginInterface, this);
        Config = Configuration.Load();
        fonts = new Fonts(Config.Window.TextScaleFactor, Config.Window.ScaleFactor);
        Ui.Init(fonts);
        Ui.Scale = Config.Window.ScaleFactor;
        Ui.TextScale = Config.Window.TextScaleFactor;

        // Each module's own game data is read along with the catalogue, which starts being read right here: in this
        // order, as part of it (the allied societies only start theirs once it is ready).
        Plans = new PlanService(() => Config, Raphael, new[]
        {
            Modules.Cosmic.CosmicModule.GameData,
            Modules.Deliveries.DeliveriesModule.GameData,
            Modules.Tribes.TribesModule.GameData,
        });
        angler = new Core.Game.Fishing.Angler();
        Context = new Core.CoreContext(Config, Plans, Raphael, Activities, angler);
        Orders = new Modules.Orders.OrdersModule(this, angler);
        Cosmic = new Modules.Cosmic.CosmicModule(this, angler);
        Deliveries = new Modules.Deliveries.DeliveriesModule(this);
        Tribes = new Modules.Tribes.TribesModule(this);
        // In the order they tick.
        Context.Add(Orders);
        Context.Add(Cosmic);
        Context.Add(Deliveries);
        Context.Add(Tribes);
        // The Run page shows the order run's log between runs too: a note with nothing under way goes there.
        Activities.NotesWhenIdle = Runs;
        // Cutscenes: the game's own skip, triggered only while the delivery run waits out a hand-over or the allied
        // society run works on a quest (ECommons' AutoCutsceneSkipper, MIT; the runs answer the "Skip cutscene?" question).
        ECommons.Automation.AutoCutsceneSkipper.Init(_ => Activities.SkipCutscenesNow);
        // While a run earns scrips its collectables stay put: a plan rebuild mustn't switch them mid-round.
        Plans.KeepScripTasks = () => Runs.EarningScrips;
        Plans.RunActive = () => Runs.Active;
        Plans.RunCrafting = () => Runs.Active && Runs.Crafting;
        guard = new Core.Workers.Guard(this);
        SpotTest = new Core.Workers.CraftingSpotTest(this);
        Core.Game.Travel.Landings = () => Config.Landings;
        Main = new MainWindow(this, new NavGroup[]
        {
            new(null, new Page[] { new BrowsePage(this), new PlanPage(this), new RunPage(this) }),
            new("Expeditions", new Page[]
            {
                new CosmicPage(this),
                new TribesPage(this),
                new DeliveriesPage(this),
                new PlaceholderPage(this, "The Diadem", FontAwesomeIcon.Cloud, "gathering in the Diadem"),
                new PlaceholderPage(this, "Ocean Fishing", FontAwesomeIcon.Ship, "ocean fishing voyages"),
            }, FontAwesomeIcon.Compass),
            new(null, new Page[] { new CharacterPage(this) }),
            new("Settings", new Page[]
            {
                new SettingsPage(this, SettingsSection.General),
                new SettingsPage(this, SettingsSection.Interface),
                new SettingsPage(this, SettingsSection.Crafting),
                new SettingsPage(this, SettingsSection.Gathering),
                new SettingsPage(this, SettingsSection.Fishing),
                new SettingsPage(this, SettingsSection.MonsterDrops),
                new SettingsPage(this, SettingsSection.AfterOrder),
                new SecurityPage(this),
            }, FontAwesomeIcon.Cog),
        });
        Context.Attach(Main);
        windows.AddWindow(Main);
        try { serverBar = new ServerBar(this); }
        catch (Exception e) { Services.Log.Error(e, "Adding the server info bar entry failed"); }

        var help = new CommandInfo(OnCommand) { HelpMessage = "Open Provenance. /provenance plan | browse | import | character | settings | start | pause | stop | compact | bugreport | landing | tp <aetheryte> | flag" };
        Services.Commands.AddHandler(Command, help);
        Services.Commands.AddHandler(Alias, new CommandInfo(OnCommand) { ShowInHelp = false });
        pluginInterface.UiBuilder.Draw += windows.Draw;
        pluginInterface.UiBuilder.OpenMainUi += OpenMain;
        pluginInterface.UiBuilder.OpenConfigUi += OpenSettings;
        Services.Framework.Update += OnUpdate;
        Services.Log.Information("Provenance {Version} loaded", Version);
    }

    private void OpenMain() => Main.IsOpen = true;

    private static void ImGuiCopy(string text) => Dalamud.Bindings.ImGui.ImGui.SetClipboardText(text);

    /// <summary>
    /// For the developer: the compressed bug report on the clipboard, unpacked into a file in the logs folder and
    /// opened (not in the command help).
    /// </summary>
    private static void ReadReportCommand()
    {
        try
        {
            var plain = Core.Logic.Diagnostics.ReportCodec.Decode(Dalamud.Bindings.ImGui.ImGui.GetClipboardText() ?? "");
            var dir = System.IO.Path.Combine(Services.PluginInterface.ConfigDirectory.FullName, "logs");
            System.IO.Directory.CreateDirectory(dir);
            var file = System.IO.Path.Combine(dir, $"report-{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.log");
            System.IO.File.WriteAllText(file, plain);
            Services.Chat.Print($"[Provenance] Bug report unpacked into {file}.");
            Dalamud.Utility.Util.OpenLink(file);
        }
        catch (Exception e) when (e is FormatException or System.IO.IOException or UnauthorizedAccessException)
        {
            Services.Chat.PrintError("[Provenance] Couldn't read the bug report on the clipboard: " + e.Message);
        }
    }

    /// <summary>NPCs a landing spot can be saved for: this close to the player.</summary>
    private const float LandingReach = 10f;

    /// <summary>
    /// /provenance landing: saves where you stand as the spot trips to the targeted NPC end at (the nearest NPC when
    /// nothing is targeted). "remove" forgets the spot for that NPC, "list" says which are saved.
    /// </summary>
    private void LandingCommand(string rest)
    {
        var word = rest.ToLowerInvariant();
        if (word == "list")
        {
            if (Config.Landings.Count == 0) { Services.Chat.Print("[Provenance] No landing spots saved. Stand where a trip should end, target the NPC or object and type /prov landing."); return; }
            foreach (var l in Config.Landings.OrderBy(l => l.Territory).ThenBy(l => l.Name))
                Services.Chat.Print($"[Provenance] {l.Name} in {Core.Game.Travel.Place(l.Territory)}: X {l.X:0.0}, Y {l.Y:0.0}, Z {l.Z:0.0}");
            return;
        }
        var me = Services.Objects.LocalPlayer;
        if (me == null) { Services.Chat.PrintError("[Provenance] Log in first."); return; }
        // An NPC or a quest object (a pot, a crate): the target, else the nearest of either.
        static bool Kind(Dalamud.Game.ClientState.Objects.Types.IGameObject o)
            => o.ObjectKind is Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventNpc or Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventObj;
        var npc = Services.Targets.Target is { } t && Kind(t) ? t
            : new[]
                {
                    Core.Game.Interact.Nearest(Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventNpc, _ => true),
                    Core.Game.Interact.Nearest(Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventObj, _ => true),
                }
                .Where(o => o != null).OrderBy(o => System.Numerics.Vector3.Distance(o!.Position, me.Position)).FirstOrDefault();
        if (npc == null || System.Numerics.Vector3.Distance(npc.Position, me.Position) > LandingReach)
        {
            Services.Chat.PrintError($"[Provenance] Target the NPC or object (or stand next to it, within {LandingReach:0} yalms) first.");
            return;
        }
        var territory = Services.ClientState.TerritoryType;
        var name = npc.Name.TextValue;
        if (word == "remove")
        {
            var removed = Config.Landings.RemoveAll(l => l.Npc == npc.BaseId && l.Territory == territory);
            Config.Save();
            Services.Chat.Print(removed > 0 ? $"[Provenance] Forgot the landing spot for {name}." : $"[Provenance] No landing spot was saved for {name}.");
            return;
        }
        if (word.Length > 0) { Services.Chat.PrintError("[Provenance] /prov landing saves a spot for the targeted NPC or object; /prov landing remove forgets it; /prov landing list shows them."); return; }
        Core.Logic.Run.SavedLandings.Save(Config.Landings, new Core.Logic.Run.SavedLanding
        {
            Npc = npc.BaseId, Name = name, Territory = territory,
            NpcX = npc.Position.X, NpcY = npc.Position.Y, NpcZ = npc.Position.Z,
            X = me.Position.X, Y = me.Position.Y, Z = me.Position.Z,
        });
        Config.Save();
        DebugLog.Write("travel", $"landing spot saved for {name} ({npc.BaseId}) in zone {territory}: {me.Position.X:0.0},{me.Position.Y:0.0},{me.Position.Z:0.0} (NPC at {npc.Position.X:0.0},{npc.Position.Y:0.0},{npc.Position.Z:0.0})");
        Services.Chat.Print($"[Provenance] Landing spot saved: trips to {name} now end here (X {me.Position.X:0.0}, Y {me.Position.Y:0.0}, Z {me.Position.Z:0.0}). /prov landing remove forgets it.");
    }

    private void OpenSettings()
    {
        Main.IsOpen = true;
        Main.Select<SettingsPage>();
    }

    private void OnCommand(string command, string args)
    {
        var trimmed = args.Trim();
        var space = trimmed.IndexOf(' ');
        var verb = (space < 0 ? trimmed : trimmed[..space]).ToLowerInvariant();
        var rest = space < 0 ? "" : trimmed[(space + 1)..].Trim();
        switch (verb)
        {
            case "start": Runs.Start(); Main.IsOpen = true; Main.Select<RunPage>(); return;
            case "pause": if (Runs.Phase == RunPhase.Paused) Runs.Resume(); else Runs.Pause(); return;
            case "stop": StopCommand(); return;
            case "tp": TeleportCommand(rest); return;
            case "flag": FlagCommand(); return;
            case "compact": Main.IsOpen = true; Main.SetCompact(!Main.Compact); return;
            case "bugreport":
            {
                var (text, lines, length) = Core.Data.BugReport.BuildCompressed(this);
                ImGuiCopy(text);
                Services.Chat.Print($"[Provenance] Bug report copied to the clipboard ({lines:N0} lines in {Core.Data.BugReport.Size(length)}). Paste all of it into your report.");
                return;
            }
            case "readreport": ReadReportCommand(); return;
            case "landing": LandingCommand(rest); return;
        }
        switch (trimmed.ToLowerInvariant())
        {
            case "plan": Main.IsOpen = true; Main.Select<PlanPage>(); break;
            case "browse": Main.IsOpen = true; Main.Select<BrowsePage>(); break;
            case "import": Main.IsOpen = true; Main.Select<BrowsePage>(); Main.Page<BrowsePage>()?.OpenImport(); break;
            case "settings": OpenSettings(); break;
            case "character": Main.IsOpen = true; Main.Select<CharacterPage>(); break;
            default: Main.Toggle(); break;
        }
    }

    /// <summary>/prov tp &lt;name&gt;: teleports to an unlocked aetheryte with Provenance's own teleport.</summary>
    private static void TeleportCommand(string name)
    {
        if (name.Length == 0) { Services.Chat.Print("[Provenance] Usage: /prov tp <aetheryte name>"); return; }
        var d = Teleporter.Find(name);
        if (d == null) { Services.Chat.PrintError($"[Provenance] No unlocked aetheryte matches \"{name}\"."); return; }
        var why = Teleporter.Teleport(d);
        if (why == null) Services.Chat.Print($"[Provenance] Teleporting to {d.Name} ({d.GilCost:N0} gil).");
        else Services.Chat.PrintError($"[Provenance] Can't teleport to {d.Name}: {why}.");
    }

    /// <summary>
    /// /prov stop: ends the run, the crafting-spot test from the settings, and any walk Provenance started (for
    /// example /prov flag).
    /// </summary>
    private void StopCommand()
    {
        var walking = Vnav.Available && Vnav.Busy;
        if (walking) Vnav.Stop();
        // The test never runs alongside an activity; its own status (Settings) says it was stopped.
        var testing = SpotTest.Running;
        if (testing) SpotTest.Stop();
        if (Activities.StopCurrent() || testing) return;
        if (walking) Services.Chat.Print("[Provenance] Stopped moving.");
        else Services.Chat.Print("[Provenance] Nothing to stop.");
    }

    /// <summary>/prov flag: walks (or flies, when airborne) to the map flag with vnavmesh.</summary>
    private static void FlagCommand()
    {
        if (!Vnav.Available) { Services.Chat.PrintError("[Provenance] vnavmesh isn't loaded."); return; }
        if (!Vnav.Ready) { Services.Chat.PrintError("[Provenance] vnavmesh is still building the map for this zone."); return; }
        if (Vnav.FlagPoint is not { } point) { Services.Chat.PrintError("[Provenance] Place a map flag first."); return; }
        var fly = Services.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.InFlight];
        if (Vnav.MoveTo(point, fly)) Services.Chat.Print($"[Provenance] Moving to the flag{(fly ? " by air" : "")}. Type /prov stop to stop.");
        else Services.Chat.PrintError("[Provenance] vnavmesh is already busy with another path.");
    }

    private void OnUpdate(Dalamud.Plugin.Services.IFramework framework)
    {
        try
        {
            // First: YesAlready and TextAdvance stand aside before a run that just started or resumed does anything.
            OtherPlugins.Tick(this);
            Plans.Tick();
            SpotTest.Tick();
            Activities.Tick();
            serverBar?.Update();
            guard.Tick();
            Modules.Deliveries.Game.Deliveries.Observe(Plans.Catalog?.Part<Modules.Deliveries.Data.DeliveryData>());
            Modules.Tribes.Game.Tribes.Observe(Plans.Catalog?.Part<Modules.Tribes.Data.TribeCatalog>().Tribes);
            Modules.Tribes.Game.QuestWatch.Observe(this);
        }
        catch (Exception e)
        {
            Services.Log.Error(e, "Framework tick failed");
        }
    }

    /// <summary>Saves the settings and rebuilds the plan; pages call this after any change.</summary>
    internal void Changed()
    {
        Config.Save();
        Plans.Invalidate();
    }

    public void Dispose()
    {
        Services.Framework.Update -= OnUpdate;
        // The watch's chat listener first: nothing below may keep it attached to a plugin that's gone.
        try { Modules.Tribes.Game.QuestWatch.Dispose(); }
        catch (Exception e) { Services.Log.Error(e, "Stopping the quest watch failed"); }
        Services.PluginInterface.UiBuilder.Draw -= windows.Draw;
        Services.PluginInterface.UiBuilder.OpenMainUi -= OpenMain;
        Services.PluginInterface.UiBuilder.OpenConfigUi -= OpenSettings;
        Services.Commands.RemoveHandler(Command);
        Services.Commands.RemoveHandler(Alias);
        try { serverBar?.Dispose(); }
        catch (Exception e) { Services.Log.Error(e, "Removing the server info bar entry failed"); }
        Config.Save();
        windows.RemoveAllWindows();
        // A crafting-spot test under way ends with the plugin, before the activities let go.
        try { SpotTest.Stop(); }
        catch (Exception e) { Services.Log.Error(e, "Stopping the crafting-spot test on unload failed"); }
        // Last added first. Whatever happens in one, the rest still unloads.
        Activities.Unload((a, e) => Services.Log.Error(e, "Stopping {Activity} on unload failed", a.Name));
        // The fishing hooks go once every activity has let go: the order run's fisher and the Cosmic loop fish with them.
        try { angler.Dispose(); }
        catch (Exception e) { Services.Log.Error(e, "Couldn't remove the fishing hooks"); }
        // Whatever happened above, YesAlready and TextAdvance get to carry on.
        try { OtherPlugins.Dispose(); }
        catch (Exception e) { Services.Log.Error(e, "Leaving the other plugins' stop lists on unload failed"); }
        Plans.Dispose();
        // The serve process (re-planning while crafting) ends with the plugin.
        try { Raphael.Dispose(); }
        catch (Exception e) { Services.Log.Error(e, "Ending Raphael's serve process on unload failed"); }
        Core.UI.JobIcons.Dispose();
        fonts.Dispose();
        ECommons.ECommonsMain.Dispose();
    }
}
