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
using Provenance.Modules.Orders.Run;
using Provenance.Modules.Orders.UI;
using static Provenance.Core.Logic.Text.Loc;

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
    /// <summary>
    /// What the core's own classes and the modules get instead of the plugin: the settings, the plan, the activities,
    /// the window, and what the modules registered.
    /// </summary>
    internal Core.CoreContext Context { get; }
    // The modules, in the order their activities tick. Only this file knows them by name: each owns its run or
    // loop, its plan and its pages, and plugs into the core through Context.Add.
    internal Modules.Orders.OrdersModule Orders { get; }
    internal Modules.Logbook.LogbookModule Logbook { get; }
    internal Modules.Ocean.OceanModule Ocean { get; }
    internal Modules.Diadem.DiademModule Diadem { get; }
    internal Modules.Cosmic.CosmicModule Cosmic { get; }
    internal Modules.Deliveries.DeliveriesModule Deliveries { get; }
    internal Modules.Tribes.TribesModule Tribes { get; }
    internal Modules.GrandCompany.GrandCompanyModule GrandCompany { get; }
    internal Modules.Sightseeing.SightseeingModule Sightseeing { get; }
    internal Modules.Workbench.WorkbenchModule Workbench { get; }
    internal Modules.Guilds.GuildsModule Guilds { get; }
    internal Modules.Levequests.LevequestsModule Levequests { get; }
    internal Modules.Relics.RelicsModule Relics { get; }
    /// <summary>The order run (the commands start, pause and stop it).</summary>
    private RunEngine Runs => Orders.Runs;
    /// <summary>
    /// The rod-fishing session runner with its fishing hooks: one for the plugin, shared through the core object by the
    /// order run's fisher and the Cosmic loop's fisher missions (only one activity is under way at a time).
    /// </summary>
    private readonly Core.Game.Fishing.Angler angler;
    /// <summary>The order run and the three loops as one: only one is under way at a time.</summary>
    internal Core.Logic.Run.ActivityHost Activities { get; } = new();
    private readonly Core.Workers.Guard guard;
    /// <summary>Stands a seated character up before the activities act.</summary>
    private readonly Core.Workers.Posture posture;
    private readonly StayActiveTimers stayActive = new();
    /// <summary>"Go" on the Places page: the trip to one place, outside a run.</summary>
    private Core.Workers.PlaceTest PlaceTest => Context.PlaceTest;
    internal MainWindow Main { get; }
    /// <summary>The entry in the server info bar that opens and closes the window.</summary>
    private ServerBar? serverBar;
    /// <summary>The Navigation shortcut in the server info bar once this zone's map is ready.</summary>
    private Core.Game.Nav.MapBar? mapBar;
    /// <summary>"Show the path and map": the ground map and the last path drawn into the world.</summary>
    private readonly Core.Game.Nav.MapOverlay mapOverlay;
    /// <summary>Debug only, idle until typed: <c>/prov nav probe</c> and <c>/prov nav jumplog</c> (stage 4's measurements).</summary>
    private readonly Core.Game.Nav.NavProbe probe = new();
    private readonly Core.Game.Nav.JumpLog jumpLog = new();
    private readonly Core.Game.Nav.MoveProbe moveProbe = new();
    private readonly Core.Game.Nav.NavSoak soak = new();
    /// <summary>Debug only, idle until typed: <c>/prov leveprobe</c> (levequest step L0's observations).</summary>
    private readonly Core.Game.LeveProbe leveProbe = new();
    /// <summary>The fish timer: its look at the game (every frame) and its window.</summary>
    private readonly Core.Game.Fishing.FishTimerWatch fishTimer;
    private readonly FishTimerWindow fishTimerWindow;
    private readonly Modules.Workbench.UI.SimulatorWindow simulator;
    private readonly LogButtons logButtons;
    private DateTime nextSimulatorError;
    private bool fishTimerFailed;
    private bool overlayFailed;
    private bool mapLoadingFailed;

    // Provenance's IPC for other plugins: see OfferIpc. Each offered call's withdrawal, in the order offered.
    private readonly System.Collections.Generic.List<Action> withdrawIpc = new();

    private readonly WindowSystem windows = new("Provenance");
    /// <summary>"Provenance updated to …" and "Provenance … is available", with the "What's new" window they open.</summary>
    private readonly UpdateNotices updates;
    private readonly Fonts fonts;

    public Plugin(IDalamudPluginInterface pluginInterface)
    {
        pluginInterface.Create<Services>();
        ECommons.ECommonsMain.Init(pluginInterface, this);
        Config = Configuration.Load();
        Core.Game.Echo.Enabled = () => Config.ChatUpdates;
        Translations.Apply(Config.Window.Language);
        fonts = new Fonts(Config.Window.TextScaleFactor, Config.Window.ScaleFactor);
        Ui.Init(fonts);
        Ui.Scale = Config.Window.ScaleFactor;
        Ui.TextScale = Config.Window.TextScaleFactor;

        // Each module's own game data is read along with the catalogue, which starts being read right here: in this
        // order, as part of it (the allied societies only start theirs once it is ready).
        Plans = new PlanService(() => Config, Raphael, new[]
        {
            Modules.Logbook.Run.CraftingLog.GameData,
            Modules.Logbook.Run.GatheringLog.GameData,
            Modules.Logbook.Run.FishingLog.GameData,
            Modules.Ocean.OceanModule.GameData,
            Modules.Diadem.Run.DiademGatherer.GameData,
            Modules.Diadem.DiademModule.ShopData,
            Modules.Diadem.DiademModule.SupplyData,
            Modules.Cosmic.CosmicModule.GameData,
            Modules.Deliveries.DeliveriesModule.GameData,
            Modules.Tribes.TribesModule.GameData,
            Modules.Levequests.LevequestsModule.GameData,
            Modules.Relics.RelicsModule.GameData,
        });
        angler = new Core.Game.Fishing.Angler();
        Context = new Core.CoreContext(Config, Plans, Raphael, Activities, angler);
        Orders = new Modules.Orders.OrdersModule(Context);
        Ocean = new Modules.Ocean.OceanModule(Context);
        Deliveries = new Modules.Deliveries.DeliveriesModule(Context);
        Diadem = new Modules.Diadem.DiademModule(Context);
        Context.DiademSupply = Diadem;
        Diadem.Run.Fortune.Production = Orders.Runs.ProductionFor(Diadem.Activity);
        Logbook = new Modules.Logbook.LogbookModule(Context, voyage =>
        {
            var problem = Ocean.Run.StartForGuide(voyage);
            if (problem == null) Context.Main.Select(Ocean.Page);
            return problem;
        });
        Context.RecipeProduction = Orders.Runs.ProductionFor(Logbook.Activity);
        Cosmic = new Modules.Cosmic.CosmicModule(Context);
        Tribes = new Modules.Tribes.TribesModule(Context);
        GrandCompany = new Modules.GrandCompany.GrandCompanyModule(Context);
        Sightseeing = new Modules.Sightseeing.SightseeingModule(Context);
        // The Sightseeing Log is a tab of the Logbook page (the root joins them: modules don't know each other).
        Sightseeing.Page.Embedded = true;
        Logbook.Page.Vistas = Sightseeing.Page;
        Workbench = new Modules.Workbench.WorkbenchModule(Context);
        Guilds = new Modules.Guilds.GuildsModule(Context);
        Levequests = new Modules.Levequests.LevequestsModule(Context);
        Relics = new Modules.Relics.RelicsModule(Context);
        // In the order they tick.
        Context.Add(Orders);
        Context.Add(Logbook);
        Context.Add(Ocean);
        Context.Add(Diadem);
        Context.Add(Cosmic);
        Context.Add(Deliveries);
        Context.Add(Tribes);
        Context.Add(GrandCompany);
        Context.Add(Sightseeing);
        Context.Add(Workbench);
        Context.Add(Guilds);
        Context.Add(Levequests);
        Context.Add(Relics);
        // The Run page shows the order run's log between runs too: a note with nothing under way goes there.
        Activities.NotesWhenIdle = Runs;
        // Cutscenes: the game's own skip, triggered only while the delivery run waits out a hand-over or the allied
        // society run works on a quest, and right after a quest's hand-in (ECommons' AutoCutsceneSkipper, MIT; the runs and
        // HandInSkipper answer the "Skip cutscene?" question).
        ECommons.Automation.AutoCutsceneSkipper.Init(_ => Activities.SkipCutscenesNow || Context.HandInSkipper.SkipCutscenesNow);
        // While a run earns scrips its collectables stay put: a plan rebuild mustn't switch them mid-round.
        Plans.KeepScripTasks = () => Runs.EarningScrips;
        Plans.RunActive = () => Runs.Active;
        Plans.RunCrafting = () => Runs.Active && Runs.Crafting;
        guard = new Core.Workers.Guard(Context);
        posture = new Core.Workers.Posture(Context);
        Core.Game.Interact.WatchActivities(Activities);
        Core.Game.Travel.Landings = () => Config.Landings;
        Core.Game.Teleporter.TicketChoice = () => Config.Navigation.TicketUse;
        // A teleport's time goes into the movement values measured on this PC.
        Core.Game.Travel.Measured = Context.Navigation.Experience.Measured;
        // Something other than the trip took the character to another zone: what works stops, once the frame is done.
        Core.Game.Travel.TookElsewhere = why => tookElsewhere = why;
        // A teleport within the zone that the teleport choice weighs is held to the run's gil limit.
        Core.Game.Travel.GilLeft = () => runGil.Left(Config.Security.MaxGilPerRun, GameState.BagCount(1));
        // Every trip goes through the Navigator, which is Provenance's own navigation.
        Navigator.Set(Context.Mover);
        // The player took over a trip (moved the character): what it served stops too, with that reason.
        Context.Mover.StoppedByPlayer += StoppedByPlayer;
        // Another plugin moves it: what the trip served is paused, not blamed on the spot it went to.
        Context.Mover.SteeredByOther += SteeredByOther;
        Main = new MainWindow(Context, new NavGroup[]
        {
            new(null, new Page[] { Orders.BrowsePage, Orders.PlanPage, Orders.RunPage, Workbench.Page }),
            new("Expeditions", new Page[]
            {
                Cosmic.Page,
                Tribes.Page,
                Deliveries.Page,
                GrandCompany.Page,
                Logbook.Page,
                Diadem.Page,
                Ocean.Page,
                Levequests.Page,
                Relics.Page,
            }, FontAwesomeIcon.Compass),
            new(null, new Page[] { new CharacterPage(Context), new PlacesPage(Context) }),
            new("Settings", new Page[]
            {
                new SettingsPage(Context, SettingsSection.General),
                new SettingsPage(Context, SettingsSection.Interface),
                new SettingsPage(Context, SettingsSection.Crafting),
                new SettingsPage(Context, SettingsSection.Gathering),
                new SettingsPage(Context, SettingsSection.Fishing),
                new SettingsPage(Context, SettingsSection.MonsterDrops),
                new SettingsPage(Context, SettingsSection.AfterOrder),
                new NavigationPage(Context),
                new SecurityPage(Context),
            }, FontAwesomeIcon.Cog),
        });
        Context.Attach(Main);
        // "The plan" for the other modules: the Plan page, which they know only through the core.
        Context.PlanPage = Orders.PlanPage;
        windows.AddWindow(Main);
        var whatsNew = new WhatsNewWindow(Config);
        windows.AddWindow(whatsNew);
        fishTimer = new Core.Game.Fishing.FishTimerWatch(() => Plans.Catalog?.Gather);
        fishTimerWindow = new FishTimerWindow(Config, fishTimer);
        windows.AddWindow(fishTimerWindow);
        simulator = new(Context);
        windows.AddWindow(simulator);
        logButtons = new(Config, simulator.OpenRecipe, simulator.OpenGathering);
        updates = new UpdateNotices(Config, whatsNew);
        try { serverBar = new ServerBar(Context); }
        catch (Exception e) { Services.Log.Error(e, "Adding the server info bar entry failed"); }
        try
        {
            mapBar = new Core.Game.Nav.MapBar(Context.Maps, () =>
            {
                Main.IsOpen = true;
                Main.Select<NavigationPage>();
            });
        }
        catch (Exception e) { Services.Log.Error(e, "Adding the map's server info bar entry failed"); }
        mapOverlay = new Core.Game.Nav.MapOverlay(Config, Context.Maps, () => Context.Mover.Busy);
        pluginInterface.UiBuilder.Draw += DrawMapOverlay;
        pluginInterface.UiBuilder.Draw += DrawLogButtons;

        var help = new CommandInfo(OnCommand) { HelpMessage = L("Open Provenance. /provenance plan | browse | import | character | settings | start | pause | stop | compact | simulate [1-5000 or cancel] | bugreport | selfcheck | landing | tp <aetheryte> | flag | nav go flag|target | nav stop") };
        Services.Commands.AddHandler(Command, help);
        Services.Commands.AddHandler(Alias, new CommandInfo(OnCommand) { ShowInHelp = false });
        pluginInterface.UiBuilder.Draw += windows.Draw;
        pluginInterface.UiBuilder.OpenMainUi += OpenMain;
        pluginInterface.UiBuilder.OpenConfigUi += OpenSettings;
        Services.Framework.Update += OnUpdate;
        Services.Log.Information("Provenance {Version} loaded", Version);
        // Last: the after-update notice and the feed checks start once everything they could open exists.
        updates.Start();
        OfferIpc();
    }

    /// <summary>
    /// The calls other plugins may make (version 1; a call whose arguments or answer change gets a new name ending in ".v2",
    /// the old one stays while callers need it). Any thread may call them; nothing here touches the game: each answers from what
    /// the framework thread copied last frame, and what it asks for is done on the next frame. docs/ipc.md is the reference.
    /// <list type="bullet">
    /// <item><c>Provenance.Quests.Play</c> (uint[] short quest ids, string requester) → bool: queues the chain (only the
    /// quests <see cref="Core.Logic.Quests.QuestChainRequest.Offered"/> lists, at most 8); false when it isn't valid or a run is
    /// going. A chain that can't be played (a quest before it missing) still answers true and fails in the status.</item>
    /// <item><c>Provenance.Quests.Status</c> () → string: "idle", "running: …", "waiting: …" (a step for the player), "done",
    /// "failed: …". The word is fixed English, the detail is in the player's language. Done and failed stay until the next
    /// Play or Stop.</item>
    /// <item><c>Provenance.Quests.Stop</c> (): stops the run (the status goes back to idle).</item>
    /// <item><c>Provenance.Nav.MoveTo</c> (Vector3 spot, bool fly, string requester) → bool and <c>Provenance.Nav.TravelTo</c>
    /// (uint zone, Vector3 spot, string requester) → bool: a trip for the requester (<see cref="Core.Workers.PluginTrip"/>).
    /// Neither takes a link that costs gil. <c>Provenance.Nav.Stop</c> () ends it, whoever asked for it; <c>Provenance.Nav.StopMine</c>
    /// (string requester) → bool ends it only when it is the requester's own; <c>Provenance.Nav.AvoidsPaidLinks</c> () → bool (true):
    /// this build's trips leave paid links out (an older one doesn't offer the call); <c>Provenance.Nav.State</c> () → string says where it stands;
    /// <c>Provenance.Nav.IsRunning</c> () → bool: Provenance's navigation moves the character, for anything;
    /// <c>Provenance.Nav.IsReady</c> () → bool: the map round the character is built.</item>
    /// <item><c>Provenance.Run.IsBusy</c> () → bool, <c>Provenance.Run.Current</c> () → string, and <c>Provenance.Run.Pause</c>,
    /// <c>Resume</c>, <c>Stop</c> (string requester) → bool (<see cref="Core.Workers.PluginRunControl"/>).</item>
    /// <item><c>Provenance.Ready</c> () → bool: true while Provenance is loaded (offered last, withdrawn first).</item>
    /// </list>
    /// </summary>
    private void OfferIpc()
    {
        var chains = Context.QuestChains;
        var trip = Context.PluginTrip;
        var run = Context.RunControl;
        var pi = Services.PluginInterface;
        try
        {
            Offer(pi.GetIpcProvider<uint[], string, bool>("Provenance.Quests.Play"), chains.Request);
            Offer(pi.GetIpcProvider<string>("Provenance.Quests.Status"), () => chains.StatusText);
            OfferAction(pi.GetIpcProvider<object>("Provenance.Quests.Stop"), chains.RequestStop);

            Offer(pi.GetIpcProvider<System.Numerics.Vector3, bool, string, bool>("Provenance.Nav.MoveTo"),
                (to, fly, requester) => trip.Request(anyZone: false, 0, to, fly, requester));
            Offer(pi.GetIpcProvider<uint, System.Numerics.Vector3, string, bool>("Provenance.Nav.TravelTo"),
                (zone, to, requester) => trip.Request(anyZone: true, zone, to, fly: true, requester));
            OfferAction(pi.GetIpcProvider<object>("Provenance.Nav.Stop"), trip.RequestStop);
            Offer(pi.GetIpcProvider<string, bool>("Provenance.Nav.StopMine"), trip.RequestStopMine);
            Offer(pi.GetIpcProvider<bool>("Provenance.Nav.AvoidsPaidLinks"), () => Core.Workers.PluginTrip.AvoidsPaidLinks);
            Offer(pi.GetIpcProvider<string>("Provenance.Nav.State"), () => trip.StateText);
            Offer(pi.GetIpcProvider<bool>("Provenance.Nav.IsRunning"), () => trip.NavigationBusy);
            Offer(pi.GetIpcProvider<bool>("Provenance.Nav.IsReady"), () => trip.MapReady);

            Offer(pi.GetIpcProvider<bool>("Provenance.Run.IsBusy"), () => run.Busy);
            Offer(pi.GetIpcProvider<string>("Provenance.Run.Current"), () => run.CurrentText);
            Offer(pi.GetIpcProvider<string, bool>("Provenance.Run.Pause"), requester => run.Request(Core.Logic.Run.RunAsk.Pause, requester));
            Offer(pi.GetIpcProvider<string, bool>("Provenance.Run.Resume"), requester => run.Request(Core.Logic.Run.RunAsk.Resume, requester));
            Offer(pi.GetIpcProvider<string, bool>("Provenance.Run.Stop"), requester => run.Request(Core.Logic.Run.RunAsk.Stop, requester));

            // Last: callers wait for it before calling the rest.
            Offer(pi.GetIpcProvider<bool>("Provenance.Ready"), () => true);
        }
        catch (Exception e) { Services.Log.Error(e, "Offering Provenance's IPC failed"); }
    }

    private void Offer<T>(Dalamud.Plugin.Ipc.ICallGateProvider<T> gate, Func<T> answer)
    {
        gate.RegisterFunc(answer);
        withdrawIpc.Add(gate.UnregisterFunc);
    }

    private void Offer<T1, T>(Dalamud.Plugin.Ipc.ICallGateProvider<T1, T> gate, Func<T1, T> answer)
    {
        gate.RegisterFunc(answer);
        withdrawIpc.Add(gate.UnregisterFunc);
    }

    private void Offer<T1, T2, T>(Dalamud.Plugin.Ipc.ICallGateProvider<T1, T2, T> gate, Func<T1, T2, T> answer)
    {
        gate.RegisterFunc(answer);
        withdrawIpc.Add(gate.UnregisterFunc);
    }

    private void Offer<T1, T2, T3, T>(Dalamud.Plugin.Ipc.ICallGateProvider<T1, T2, T3, T> gate, Func<T1, T2, T3, T> answer)
    {
        gate.RegisterFunc(answer);
        withdrawIpc.Add(gate.UnregisterFunc);
    }

    private void OfferAction(Dalamud.Plugin.Ipc.ICallGateProvider<object> gate, Action act)
    {
        gate.RegisterAction(act);
        withdrawIpc.Add(gate.UnregisterAction);
    }

    /// <summary>Withdraws every call, <c>Provenance.Ready</c> (offered last) first; one that fails doesn't keep the others.</summary>
    private void WithdrawIpc()
    {
        for (var i = withdrawIpc.Count - 1; i >= 0; i--)
        {
            try { withdrawIpc[i](); }
            catch (Exception e) { Services.Log.Error(e, "Withdrawing Provenance's IPC failed"); }
        }
        withdrawIpc.Clear();
    }

    private void OpenMain() => Main.IsOpen = true;

    /// <summary>Map progress is independent of the optional path overlay. Log failures once for each.</summary>
    private void DrawMapOverlay()
    {
        try { mapOverlay.Draw(); }
        catch (Exception e)
        {
            if (!overlayFailed) Services.Log.Error(e, "Drawing the path and map failed");
            overlayFailed = true;
        }
        try { MapLoadingBar.Draw(Config.Window, Context.Maps.Progress); }
        catch (Exception e)
        {
            if (!mapLoadingFailed) Services.Log.Error(e, "Drawing map progress failed");
            mapLoadingFailed = true;
        }
    }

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
            Services.Chat.Print("[Provenance] " + L($"Bug report unpacked into {file}."));
            Dalamud.Utility.Util.OpenLink(file);
        }
        catch (Exception e) when (e is FormatException or System.IO.IOException or UnauthorizedAccessException)
        {
            Services.Chat.PrintError("[Provenance] " + L($"Couldn't read the bug report on the clipboard: {e.Message}"));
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
            if (Config.Landings.Count == 0) { Services.Chat.Print("[Provenance] " + L("No landing spots saved. Stand where a trip should end, target the NPC or object and type /prov landing.")); return; }
            foreach (var l in Config.Landings.OrderBy(l => l.Territory).ThenBy(l => l.Name))
                Services.Chat.Print("[Provenance] " + L($"{l.Name} in {Core.Game.Travel.Place(l.Territory)}: X {l.X:0.0}, Y {l.Y:0.0}, Z {l.Z:0.0}"));
            return;
        }
        var me = Services.Objects.LocalPlayer;
        if (me == null) { Services.Chat.PrintError("[Provenance] " + L("Log in first.")); return; }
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
            Services.Chat.PrintError("[Provenance] " + L($"Target the NPC or object (or stand next to it, within {LandingReach:0} yalms) first."));
            return;
        }
        var territory = Services.ClientState.TerritoryType;
        var name = npc.Name.TextValue;
        if (word == "remove")
        {
            var removed = Config.Landings.RemoveAll(l => l.Npc == npc.BaseId && l.Territory == territory);
            Config.Save();
            Services.Chat.Print(removed > 0 ? "[Provenance] " + L($"Forgot the landing spot for {name}.") : "[Provenance] " + L($"No landing spot was saved for {name}."));
            return;
        }
        if (word.Length > 0) { Services.Chat.PrintError("[Provenance] " + L("/prov landing saves a spot for the targeted NPC or object; /prov landing remove forgets it; /prov landing list shows them.")); return; }
        Core.Logic.Run.SavedLandings.Save(Config.Landings, new Core.Logic.Run.SavedLanding
        {
            Npc = npc.BaseId, Name = name, Territory = territory,
            NpcX = npc.Position.X, NpcY = npc.Position.Y, NpcZ = npc.Position.Z,
            X = me.Position.X, Y = me.Position.Y, Z = me.Position.Z,
        });
        Config.Save();
        DebugLog.Write("travel", $"landing spot saved for {name} ({npc.BaseId}) in zone {territory}: {me.Position.X:0.0},{me.Position.Y:0.0},{me.Position.Z:0.0} (NPC at {npc.Position.X:0.0},{npc.Position.Y:0.0},{npc.Position.Z:0.0})");
        Services.Chat.Print("[Provenance] " + L($"Landing spot saved: trips to {name} now end here (X {me.Position.X:0.0}, Y {me.Position.Y:0.0}, Z {me.Position.Z:0.0}). /prov landing remove forgets it."));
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
            case "start":
                Main.IsOpen = true;
                // No run starts while the first-time tour covers the window.
                if (Config.Tour is { Showing: true } || Main.Finishing) { Services.Chat.Print("[Provenance] " + L("Finish or skip the tour in Provenance's window first.")); return; }
                Runs.Start();
                Main.Select<RunPage>();
                return;
            case "pause":
                // The order run only (the command's scope); a run still pausing resumes as a paused one does.
                if (Runs.Phase is RunPhase.Paused or RunPhase.Pausing) Runs.Resume();
                else if (Runs.Phase == RunPhase.Running) Runs.Pause();
                else Services.Chat.Print("[Provenance] " + L("No order run is under way. Other activities pause from their own page."));
                return;
            case "stop": StopCommand(); return;
            case "simulate": simulator.Command(rest, logButtons); return;
            case "tp": TeleportCommand(rest); return;
            case "flag": FlagCommand(); return;
            case "compact": Main.IsOpen = true; Main.SetCompact(!Main.Compact); return;
            case "bugreport":
            {
                var (text, lines, length) = Core.Data.BugReport.BuildCompressed(Context);
                if (Core.Game.ReportClipboard.Copy(text) != null)
                {
                    Services.Chat.Print("[Provenance] " + L($"Bug report copied as a file ({lines:N0} lines in {Core.Data.BugReport.Size(length)}). Paste it into Discord, or drop it on a GitHub issue."));
                    return;
                }
                ImGuiCopy(text);
                Services.Chat.Print("[Provenance] " + L($"Bug report copied to the clipboard ({lines:N0} lines in {Core.Data.BugReport.Size(length)}). Paste all of it into your report."));
                return;
            }
            case "readreport": ReadReportCommand(); return;
            // Not in the command help: the installed version's notes, and "test" shows both version notices now.
            case "whatsnew":
                if (rest.Equals("test", StringComparison.OrdinalIgnoreCase)) updates.Preview();
                else updates.ShowInstalledNotes();
                return;
            case "landing": LandingCommand(rest); return;
            case "nav": NavCommand(rest); return;
            case "instance":
                if (Context.OfferedInstanceTrip is { } offered) offered.Accept();
                else Services.Chat.Print("[Provenance] " + L("No instance change is being offered."));
                return;
            case "selfcheck": Core.Game.SelfCheck.Command(Context); return;
            // Not in the command help: a debug probe for building levequests.
            case "leveprobe": leveProbe.Command(rest.ToLowerInvariant()); return;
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
        if (name.Length == 0) { Services.Chat.Print("[Provenance] " + L("Usage: /prov tp <aetheryte name>")); return; }
        var d = Teleporter.Find(name);
        if (d == null) { Services.Chat.PrintError("[Provenance] " + L($"No unlocked aetheryte matches \"{name}\".")); return; }
        var why = Teleporter.Teleport(d);
        if (why == null) Services.Chat.Print("[Provenance] " + L($"Teleporting to {d.Name} ({d.GilCost:N0} gil)."));
        else Services.Chat.PrintError("[Provenance] " + L($"Can't teleport to {d.Name}: {why}."));
    }

    /// <summary>
    /// The player moved the character while Provenance's own navigation steered it: the trip has stopped, and the run or
    /// the trip from the Places page it served stops too ("stopped by you"), rather than asking for the trip again.
    /// </summary>
    private void StoppedByPlayer(Core.Logic.Nav.Move.NavFailure why)
    {
        if (PlaceTest.Running) PlaceTest.Stop();
        if (Activities.Current is { Working: true } current) current.Stop(L("Stopped by you: you moved the character yourself."));
    }

    /// <summary>Why a trip wants what works stopped (<see cref="Core.Game.Travel.TookElsewhere"/>): done after this frame's work and the guard's own look at the move.</summary>
    private string? tookElsewhere;

    private void StopTakenElsewhere()
    {
        if (tookElsewhere is not { } why) return;
        tookElsewhere = null;
        if (PlaceTest.Running) PlaceTest.Stop();
        if (Activities.Current is { Working: true } current) current.Stop(why, problem: true);
    }

    /// <summary>Another plugin moves the character (<see cref="Core.Logic.Run.ActivityHost.SteeredByOther"/>). A trip from the Places page ends with that reason itself.</summary>
    private void SteeredByOther()
    {
        DebugLog.Write("guard", "[!] another plugin moves the character; " + Activities.DescribeWorking());
        Activities.SteeredByOther();
    }

    /// <summary>
    /// /prov stop (and /prov nav stop): ends the run, the crafting-spot test from the settings, and any walk Provenance
    /// started (for example /prov flag).
    /// </summary>
    private void StopCommand()
    {
        // The skipping after a hand-in can outlast its run: stopped even when no activity is under way.
        Context.HandInSkipper.End();
        if (soak.On) { soak.Abort("/prov stop"); return; }
        if (moveProbe.Active) { moveProbe.Command("stop"); return; }
        var walking = Navigator.Busy;
        if (walking) Navigator.Stop();
        // A trip from the Places page never runs alongside an activity; its own status there says it was stopped.
        var testing = PlaceTest.Running;
        if (testing) PlaceTest.Stop();
        if (Activities.StopCurrent() || testing) return;
        if (walking) Services.Chat.Print("[Provenance] " + L("Stopped moving."));
        else Services.Chat.Print("[Provenance] " + L("Nothing to stop."));
    }

    /// <summary>
    /// /prov nav go flag|target: Provenance's own navigation takes the character to the map flag (in this zone) or the
    /// target, mounting and flying where that is allowed and worth it, and says in the chat how it ended; /prov nav stop
    /// stops it. For trying the navigation outside a run (it's refused while an activity is working); it needs the switch
    /// on the Navigation page.
    /// </summary>
    private void NavCommand(string rest)
    {
        var words = rest.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var verb = words.Length > 0 ? words[0] : "";
        // The player's stop: the trip and whatever it served (a run, a trip from the Places page), as /prov stop does.
        if (verb == "stop") { StopCommand(); return; }
        var what = words.Length > 1 ? words[1] : "";
        if (verb == "probe") { probe.Command(what); return; }
        if (verb == "jumplog") { jumpLog.Toggle(); return; }
        if (verb == "move") { moveProbe.Command(what); return; }
        if (verb == "soak") { SoakCommand(words.Skip(1).ToArray()); return; }
        if (verb == "exact") { ExactCommand(what); return; }
        if (verb != "go" || what is not ("flag" or "target"))
        {
            Services.Chat.Print("[Provenance] " + L("/prov nav go flag — to the map flag; /prov nav go target — to your target; /prov nav stop — stop."));
            return;
        }
        if (RefusedWhileWorking()) return;
        System.Numerics.Vector3 to;
        float range;
        if (what == "flag")
        {
            if (Context.Mover.FlagPoint is not { } flag)
            {
                Services.Chat.PrintError("[Provenance] " + L("Place a map flag in this zone first."));
                return;
            }
            to = flag;
            range = 1f;
        }
        else
        {
            if (Services.Targets.Target is not { } target) { Services.Chat.PrintError("[Provenance] " + L("Target something first.")); return; }
            to = target.Position;
            range = MathF.Max(1.5f, target.HitboxRadius + 1f);
        }
        var c = Services.Condition;
        var fly = c[Dalamud.Game.ClientState.Conditions.ConditionFlag.InFlight] || c[Dalamud.Game.ClientState.Conditions.ConditionFlag.Diving]
                  || Core.Game.Travel.MayFlyHere();
        if (Context.Mover.Go(to, fly, range, mayMount: true, announce: true, rules: default,
            floor: what == "flag" ? Core.Logic.Nav.Move.RouteFloor.Flag : Core.Logic.Nav.Move.RouteFloor.Exact))
        {
            var goal = what == "flag" ? L("the flag") : L("the target");
            Services.Chat.Print("[Provenance] " + (fly ? L($"Working out the way to {goal} (it flies where that's worth it). /prov nav stop stops.") : L($"Working out the way to {goal}. /prov nav stop stops.")));
        }
        else Services.Chat.PrintError("[Provenance] " + (Context.Mover.Failure?.Text ?? L("Couldn't start the trip.")));
    }

    /// <summary>/prov nav soak (a developer command, English only like jumplog): see <see cref="Core.Game.Nav.NavSoak"/>.</summary>
    private void SoakCommand(string[] words)
    {
        if (words.Length == 1 && words[0] == "stop") { soak.Abort("asked to stop"); return; }
        var (asked, error) = Core.Logic.Nav.Move.SoakArgs.Parse(words);
        if (asked == null) { Services.Chat.Print("[Provenance] " + error); return; }
        soak.Start(Context.Mover, asked, Activities.Current is { Working: true } || PlaceTest.Running);
    }

    /// <summary>
    /// /prov nav exact on|off: Provenance's own navigation plans trips without variation (the best route, no wander off
    /// the shortest line), for chasing a bug. A switch for the session: not saved and on no page; the bug report says
    /// whether it is on. The answer to a typed command, so it always shows in the chat.
    /// </summary>
    private void ExactCommand(string what)
    {
        var mover = Context.Mover;
        switch (what)
        {
            case "on":
                mover.Exact = true;
                Services.Chat.Print("[Provenance] " + L("Exact mode on: trips from now on take the best route without variation. It isn't saved and ends when the plugin restarts."));
                return;
            case "off":
                mover.Exact = false;
                Services.Chat.Print("[Provenance] " + L("Exact mode off: trips from now on vary their routes again."));
                return;
            default:
                Services.Chat.Print("[Provenance] " + (mover.Exact
                    ? L("Exact mode is on. /prov nav exact off switches it off.")
                    : L("Exact mode is off. /prov nav exact on plans trips without variation, for chasing a bug.")));
                return;
        }
    }

    /// <summary>
    /// A trip the player types would take the character from the activity working now (a run, a trip for another plugin) or from the
    /// trip of the Places page, which would still think it moves on its own way: it's refused with a line in the chat. True when it was.
    /// </summary>
    private bool RefusedWhileWorking()
    {
        var why = Activities.Current is { Working: true } busy ? busy.BusyMessage
            : PlaceTest.Running ? L("A trip from the Places page is under way; stop it first.") : null;
        if (why == null) return false;
        Services.Chat.PrintError("[Provenance] " + why);
        return true;
    }

    /// <summary>
    /// /prov flag: walks (or flies, when airborne) to the map flag in this zone, and travels to one in another (<see cref="PlayerTrip"/>),
    /// unless an activity is in the way (<see cref="FlagTrip"/>).
    /// </summary>
    private void FlagCommand()
    {
        var flag = Navigator.Flag;
        var zone = flag?.Zone ?? 0;
        var ward = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(zone)?.TerritoryIntendedUse.RowId == Core.Logic.SavedPlaces.SafeZones.HousingDistrict;
        var step = Core.Logic.Run.FlagTrip.Decide(Services.ClientState.TerritoryType, flag?.Zone, ward, flag != null && Teleporter.ClosedToTrips(zone),
            Activities.Current is { Working: true } || PlaceTest.Running, Activities.Current is { Active: true });
        switch (step)
        {
            case Core.Logic.Run.FlagStep.Working: RefusedWhileWorking(); return;
            case Core.Logic.Run.FlagStep.Walk: WalkToFlag(); return;
            case Core.Logic.Run.FlagStep.Travel:
                if (Context.PlayerTrip.Start(zone, flag!.Value.At) is { } why) Services.Chat.PrintError("[Provenance] " + why);
                else Services.Chat.Print("[Provenance] " + L($"Going to the flag in {Core.Game.Travel.Place(zone)}. Type /prov stop to stop."));
                return;
        }
        Services.Chat.PrintError("[Provenance] " + step switch
        {
            Core.Logic.Run.FlagStep.Paused => L("The map flag is in another zone, and the paused run would lose its place. Resume or stop it first."),
            Core.Logic.Run.FlagStep.Ward => L("The map flag is in a housing district, and a flag doesn't say which ward. Go to the ward yourself, then type /prov flag there."),
            Core.Logic.Run.FlagStep.Closed => L("The map flag is in a place no aetheryte or path leads to (a duty or an instance, for example)."),
            _ => L("Place a map flag first."),
        });
    }

    private static void WalkToFlag()
    {
        if (Navigator.FlagPoint is not { } point) return;
        var fly = Services.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.InFlight];
        if (Navigator.MoveTo(point, fly, floor: Core.Logic.Nav.Move.RouteFloor.Flag)) Services.Chat.Print("[Provenance] " + (fly ? L("Working out the way to the flag by air. Type /prov stop to stop.") : L("Working out the way to the flag. Type /prov stop to stop.")));
        else Services.Chat.PrintError("[Provenance] " + (Navigator.Failure is { } why ? why.Text : L($"{Navigator.Name} is already busy with another path.")));
        if (Navigator.Busy && Navigator.FloorsAt(new(point.X, point.Z)).Count > 1)
            Services.Chat.Print("[Provenance] " + L("A map flag has no height, and floors lie over each other there: the way goes to the one nearest your own height."));
    }

    private string? lastNavError;
    private DateTime lastNavErrorAt;

    /// <summary>
    /// The map watch in a try of its own: a fault in reading or building the zone's map must never skip what comes
    /// after it in the tick (the security guard above all), and the same fault is logged once a minute, not every
    /// second.
    /// </summary>
    private void TickNavigation()
    {
        try { Context.Navigation.Tick(); }
        catch (Exception e)
        {
            var what = e.GetType().Name + ": " + e.Message;
            if (what == lastNavError && DateTime.UtcNow - lastNavErrorAt < TimeSpan.FromMinutes(1)) return;
            lastNavError = what;
            lastNavErrorAt = DateTime.UtcNow;
            Services.Log.Error(e, "Own navigation: the map watch failed");
        }
    }

    /// <summary>The debug probes in a try of their own: a fault there switches them off and never reaches the rest of the tick.</summary>
    private void TickProbes()
    {
        try
        {
            probe.Tick();
            jumpLog.Tick();
            moveProbe.Tick();
            soak.Tick();
        }
        catch (Exception e)
        {
            Services.Log.Error(e, "Navigation probe failed");
            probe.Command("stop");
            if (jumpLog.On) jumpLog.Toggle();
            moveProbe.Command("stop");
            soak.Abort("a fault (the log has it)");
        }
        // The leve probe catches its own faults, so one there never stops the navigation probes.
        leveProbe.Tick();
    }

    /// <summary>What keeps the activities' errors from counting this frame: a loading screen, a cutscene, being logged out.</summary>
    private static Core.Logic.Run.TickPause TickPause()
    {
        var c = Services.Condition;
        return new Core.Logic.Run.TickPause(
            Loading: c[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas] || c[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas51],
            Cutscene: c[Dalamud.Game.ClientState.Conditions.ConditionFlag.OccupiedInCutSceneEvent] || c[Dalamud.Game.ClientState.Conditions.ConditionFlag.WatchingCutscene]
                      || c[Dalamud.Game.ClientState.Conditions.ConditionFlag.WatchingCutscene78],
            LoggedOut: !Services.ClientState.IsLoggedIn);
    }

    /// <summary>What the run going now may still spend under the gil limit (the travel code's in-zone teleports are held to it).</summary>
    private readonly Core.Logic.Run.RunGil runGil = new();

    private void DrawLogButtons()
    {
        try { logButtons.Draw(); }
        catch (Exception ex) { SimulatorError(ex); }
    }

    private void TickSimulator()
    {
        try { logButtons.Update(); }
        catch (Exception ex) { SimulatorError(ex); }
        try { simulator.Tick(); }
        catch (Exception ex)
        {
            simulator.Unavailable();
            SimulatorError(ex);
        }
    }

    private void SimulatorError(Exception error)
    {
        if (DateTime.UtcNow < nextSimulatorError) return;
        nextSimulatorError = DateTime.UtcNow.AddMinutes(1);
        Services.Log.Error("Simulator update failed ({Type})", error.GetType().Name);
    }

    private void OnUpdate(Dalamud.Plugin.Services.IFramework framework)
    {
        Core.Game.FrameLag.Note(framework.UpdateDelta);
        try
        {
            // First: the logged-in character's own settings (combat job, goals …) are in place before anything reads them.
            Config.ObserveCharacter(Services.ClientState.IsLoggedIn && Services.PlayerState.IsLoaded ? Services.PlayerState.ContentId : 0);
            GameState.SampleSchedule(Services.ClientState.IsLoggedIn);
            var player = Services.Objects.LocalPlayer;
            Core.Workers.Combat.BasicCombo.Memory.Observe(player?.ClassJob.RowId ?? 0, player is { IsDead: false });
            var pause = TickPause();
            GameState.AreaLoads.Observe(pause.Loading, player is { IsDead: true }, Environment.TickCount64 / 1000.0);
            // First: YesAlready and TextAdvance stand aside before a run that just started or resumed does anything.
            OtherPlugins.Tick(Context);
            if (!Activities.AnyActive) RetainerCache.ReadList(Config);
            Plans.Tick();
            PlaceTest.Tick();
            if (player != null && !pause.Loading) Context.PlaceWatch.ObserveBell();
            if (Main.IsOpen && Services.ClientState.IsLoggedIn) Context.PlaceWatch.Refresh();
            // One that throws doesn't skip the rest of the frame (the security checks); one that keeps throwing is stopped.
            var now = DateTime.UtcNow;
            // A seated character stands up first: the activities wait for it (bounded), as the game refuses their casts meanwhile.
            if (!posture.HoldsActivities())
                Activities.Tick((a, e) => Services.Log.Error(e, "{Activity} tick failed", a.Name), now, pause);
            Teleporter.WatchCast();
            Teleporter.WatchTicket();
            runGil.Watch(Activities.AnyActive, () => GameState.BagCount(1));
            serverBar?.Update();
            TickNavigation();
            TickProbes();
            mapBar?.Update();
            guard.Tick();
            StopTakenElsewhere();
            Context.Observe();
            Questions.WatchGreyedYes();
        }
        catch (Exception e)
        {
            Services.Log.Error(e, "Framework tick failed");
        }
        // Outside the try above, in a try of its own: whatever failed there, the timer still follows the rod.
        TickFishTimer();
        TickSimulator();
        // Provenance's own movement, after the activities asked for their trips this frame, in a try of its own (inside
        // Tick): whatever fails above, a trip under way is still checked every frame, and its input stops with it.
        Context.Mover.Tick();
        // After the activities' stop checks (a run the guard stopped this frame no longer counts), outside the try above:
        // whatever failed there, a working run still keeps the game's inactivity timers fresh. Everything it reads is read
        // inside its own try (its faults are caught and logged once a minute there).
        stayActive.Tick(DateTime.UtcNow, () =>
        {
            var settled = TickPause();
            return new Core.Logic.Run.StayActiveView(Config.Security.StayActiveDuringRuns, LoggedIn: !settled.LoggedOut, Loading: settled.Loading,
                Working: Activities.AnyWorking, MovedByUs: Context.Mover.MovedCharacterAt);
        });
    }

    /// <summary>The fish timer reads the game and shows or hides its window; a failure is logged once and never stops the frame.</summary>
    private void TickFishTimer()
    {
        try
        {
            fishTimer.Tick(Config.Fishing.ShowFishTimer);
            fishTimerWindow.Follow();
        }
        catch (Exception e)
        {
            fishTimerWindow.IsOpen = false;
            if (!fishTimerFailed) Services.Log.Error(e, "The fish timer failed");
            fishTimerFailed = true;
        }
    }

    public void Dispose()
    {
        // First: other plugins can't start a quest run on a plugin that's going.
        WithdrawIpc();
        Services.Framework.Update -= OnUpdate;
        try { fishTimer.Dispose(); }
        catch (Exception e) { Services.Log.Error(e, "Stopping the fish timer failed"); }
        try { probe.Dispose(); }
        catch (Exception e) { Services.Log.Error(e, "Stopping the navigation probe failed"); }
        // The feed checks stop and the version notices go before the window they open does.
        try { updates.Dispose(); }
        catch (Exception e) { Services.Log.Error(e, "Stopping the version notices failed"); }
        // The watch's chat listener first: nothing below may keep it attached to a plugin that's gone.
        try { Modules.Tribes.Game.QuestWatch.Dispose(); }
        catch (Exception e) { Services.Log.Error(e, "Stopping the quest watch failed"); }
        Services.PluginInterface.UiBuilder.Draw -= windows.Draw;
        Services.PluginInterface.UiBuilder.Draw -= DrawMapOverlay;
        Services.PluginInterface.UiBuilder.Draw -= DrawLogButtons;
        try { simulator.Dispose(); }
        catch (Exception e) { Services.Log.Error(e, "Stopping the simulator failed"); }
        try { mapBar?.Dispose(); }
        catch (Exception e) { Services.Log.Error(e, "Removing the map's server info bar entry failed"); }
        // Provenance's own movement lets go of the character and its hooks before the maps go.
        Context.Mover.StoppedByPlayer -= StoppedByPlayer;
        Context.Mover.SteeredByOther -= SteeredByOther;
        Context.PlaceWatch.StopYardSearches();
        try { Context.Mover.Dispose(); }
        catch (Exception e) { Services.Log.Error(e, "Stopping Provenance's movement failed"); }
        // The map builders stop between tiles; what they built is saved (a few seconds at most).
        try { Context.Navigation.Dispose(); }
        catch (Exception e) { Services.Log.Error(e, "Stopping the map building failed"); }
        Services.PluginInterface.UiBuilder.OpenMainUi -= OpenMain;
        Services.PluginInterface.UiBuilder.OpenConfigUi -= OpenSettings;
        Services.Commands.RemoveHandler(Command);
        Services.Commands.RemoveHandler(Alias);
        try { serverBar?.Dispose(); }
        catch (Exception e) { Services.Log.Error(e, "Removing the server info bar entry failed"); }
        // The settings file can be locked or the disk full; the rest still unloads.
        try { Config.Save(); }
        catch (Exception e) { Services.Log.Error(e, "Saving the settings on unload failed"); }
        try { windows.RemoveAllWindows(); }
        catch (Exception e) { Services.Log.Error(e, "Removing the windows on unload failed"); }
        Teleporter.Forget();
        // A trip from the Places page ends with the plugin, before the activities let go.
        try { PlaceTest.Stop(); }
        catch (Exception e) { Services.Log.Error(e, "Stopping the trip to a place on unload failed"); }
        // Last added first. Whatever happens in one, the rest still unloads.
        Activities.Unload((a, e) => Services.Log.Error(e, "Stopping {Activity} on unload failed", a.Name));
        Navigator.Forget();
        Core.Game.Travel.Measured = null;
        Core.Game.Teleporter.TicketChoice = null;
        Core.Game.Travel.GilLeft = null;
        Core.Game.Travel.TookElsewhere = null;
        try { Core.Game.Interact.Forget(); }
        catch (Exception e) { Services.Log.Error(e, "Couldn't stop listening for the game's refusals to talk"); }
        try { Core.Game.CongestionWatch.Forget(); }
        catch (Exception e) { Services.Log.Error(e, "Couldn't stop listening for the game's server-load refusals"); }
        try { Core.Game.AnswerWatch.Forget(); }
        catch (Exception e) { Services.Log.Error(e, "Couldn't stop listening for the game's answers"); }
        // The fishing hooks go once every activity has let go: the order run's fisher and the Cosmic loop fish with them.
        try { angler.Dispose(); }
        catch (Exception e) { Services.Log.Error(e, "Couldn't remove the fishing hooks"); }
        // Whatever happened above, YesAlready and TextAdvance get to carry on.
        try { OtherPlugins.Dispose(); }
        catch (Exception e) { Services.Log.Error(e, "Leaving the other plugins' stop lists on unload failed"); }
        try { Plans.Dispose(); }
        catch (Exception e) { Services.Log.Error(e, "Stopping the plans on unload failed"); }
        // The serve process (re-planning while crafting) ends with the plugin.
        try { Raphael.Dispose(); }
        catch (Exception e) { Services.Log.Error(e, "Ending Raphael's serve process on unload failed"); }
        Core.UI.JobIcons.Dispose();
        fonts.Dispose();
        ECommons.ECommonsMain.Dispose();
    }
}
