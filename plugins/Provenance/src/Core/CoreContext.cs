using System.Collections.Generic;
using System.Reflection;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Game.Fishing;
using Provenance.Core.Logic.Diagnostics;
using Provenance.Core.Logic.Run;
using Provenance.Core.UI;
using Provenance.Core.UI.Pages;
using Provenance.Core.Workers;

namespace Provenance.Core;

/// <summary>
/// The core as its own classes and the modules get it, instead of the whole plugin: the settings, the plan, the
/// activities, the crafting solver, the fishing hooks, the window, and what the modules registered. Nothing in it
/// leads to another module's own objects: a module only meets the others through the core's connection points
/// (<see cref="IModule"/>), as an activity, a plan section, a compact strip, a part of the bug report.
/// <c>Plugin.cs</c> makes it, then the modules with it.
/// </summary>
internal sealed class CoreContext
{
    private readonly List<IClassExperience> experienceSources = new();
    internal IReadOnlyList<IClassExperience> ExperienceSources => experienceSources;

    /// <summary>The module that unlocks crafting and gathering classes, if one is added.</summary>
    internal IClassUnlocker? ClassUnlocker { get; private set; }

    private readonly List<IFrameObserver> observers = new();
    private readonly List<IReportSection> reportSections = new();
    private readonly List<ICompactView> compactViews = new();
    private readonly List<IPlanSection> planSections = new();
    private readonly List<ISelfCheckPart> selfChecks = new();
    private readonly List<IReservationOwner> reservationOwners = new();

    internal Logic.Gathering.CrowdChoice InstanceOffers { get; } = new();
    internal Workers.Gathering.InstanceTrip? OfferedInstanceTrip { get; set; }

    public CoreContext(Configuration config, PlanService plans, Raphael raphael, ActivityHost activities, Angler angler)
    {
        Config = config;
        Plans = plans;
        Raphael = raphael;
        Activities = activities;
        Angler = angler;
        Reservations = new Reservations(config, reservationOwners, () => activities.AnyActive);
        observers.Add(Reservations);
        PlaceTest = new PlaceTest(this);
        PlaceWatch = new PlaceWatch(this);
        Navigation = new Game.Nav.MapWatch(config);
        Mover = new Game.Nav.OwnNavigator(config, Navigation);
        reportSections.Add(Navigation);
        Recovery = new ActionReview(this);
        Activities.PendingReview = () => Recovery.Blocker;
        observers.Add(Recovery);
        VendorLeaving = new VendorLeaving(activities);
        observers.Add(VendorLeaving);
        HandInSkipper = new Workers.Quests.HandInSkipper(activities);
        observers.Add(HandInSkipper);
        observers.Add(SteadyHand);
        observers.Add(new AchievementWatch());
        observers.Add(new AnswerWatch());
        // The quest chains other plugins ask for (Plugin.cs offers the IPC): an activity of the core's, with its compact strip.
        QuestChains = new Workers.Quests.QuestChainRun(this);
        Activities.Add(QuestChains);
        compactViews.Add(QuestChains);
        // The trips and the run control other plugins ask for (Plugin.cs offers the IPC).
        PluginTrip = new PluginTrip(this);
        Activities.Add(PluginTrip);
        compactViews.Add(PluginTrip);
        observers.Add(PluginTrip);
        PlayerTrip = new PlayerTrip(this);
        Activities.Add(PlayerTrip);
        compactViews.Add(PlayerTrip);
        RunControl = new PluginRunControl(this);
        observers.Add(RunControl);
    }

    /// <summary>Plays a chain of quests another plugin asked for over IPC (Gold Saucer unlocks for Gambit and Tenpai).</summary>
    public Workers.Quests.QuestChainRun QuestChains { get; }

    /// <summary>A trip another plugin asked for over IPC (<c>Provenance.Nav.*</c>), with Provenance's own navigation.</summary>
    public PluginTrip PluginTrip { get; }

    /// <summary>The trip /prov flag makes to a map flag in another zone.</summary>
    public PlayerTrip PlayerTrip { get; }

    /// <summary>Another plugin's pause, resume and stop of the activity under way (<c>Provenance.Run.*</c>).</summary>
    public PluginRunControl RunControl { get; }

    /// <summary>Provenance's version, as in the window and the bug report: "1.2.3".</summary>
    public static string Version { get; } = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";

    public Configuration Config { get; }

    /// <summary>
    /// Items in the bags held for one activity (a levequest's hand-in, a relic's components): a module reserves and releases
    /// its own here under its activity key; every other activity leaves them alone.
    /// </summary>
    public Reservations Reservations { get; }
    public ActionReview Recovery { get; }
    /// <summary>Closes what a stopped shopper left open at its vendor, once its run has ended.</summary>
    public VendorLeaving VendorLeaving { get; }
    /// <summary>Skips the cutscenes after a quest's hand-in, once its run has gone on or ended.</summary>
    public Workers.Quests.HandInSkipper HandInSkipper { get; }
    public PlanService Plans { get; }
    public IRecipeProduction RecipeProduction { get; set; } = null!;
    public IDiademSupply DiademSupply { get; set; } = IDiademSupply.Unloaded;
    public Raphael Raphael { get; }

    /// <summary>The order run and the loops as one: only one is under way at a time.</summary>
    public ActivityHost Activities { get; }

    /// <summary>
    /// The rod-fishing session runner with its fishing hooks: one for the plugin, shared by whichever activity fishes
    /// (only one is under way at a time).
    /// </summary>
    public Angler Angler { get; }

    /// <summary>
    /// The active Cosmic mission's Stellar Steady Hand charges, shared by the Crafter page and the Cosmic loop (watched every
    /// frame with the modules' observers).
    /// </summary>
    public SteadyHandWatch SteadyHand { get; } = new();

    /// <summary>"Go" on the Places page: the trip to one place, outside a run.</summary>
    public PlaceTest PlaceTest { get; }

    /// <summary>The places as last read on the framework thread, for the Places page and the plan.</summary>
    public PlaceWatch PlaceWatch { get; }

    /// <summary>The zone watched for Provenance's own maps: <c>Plugin.cs</c> ticks it and ends it; everyone else uses <see cref="Maps"/>.</summary>
    public Game.Nav.MapWatch Navigation { get; }

    /// <summary>
    /// The questions the maps answer (nearest walkable point, heights, straight walks, ground and flight paths), for the
    /// core and the modules. "Not ready" while the tiles a question needs are still being built.
    /// </summary>
    public Logic.Nav.Maps.NavMaps Maps => Navigation.Maps;

    /// <summary>
    /// Provenance's own movement: every trip uses it through <see cref="Game.Navigator"/>.
    /// <c>Plugin.cs</c> ticks it and ends it.
    /// </summary>
    public Game.Nav.OwnNavigator Mover { get; }

    /// <summary>The window, once <c>Plugin.cs</c> has made it (after the modules): for going to a page, opening and closing.</summary>
    public MainWindow Main { get; private set; } = null!;

    /// <summary>
    /// The page that shows the plan, with the modules' parts of it. The core knows it only as a page:
    /// <c>Plugin.cs</c> names it once the pages are made.
    /// </summary>
    public Page? PlanPage { get; set; }

    /// <summary>Goes to the page that shows the plan.</summary>
    public void ShowPlan()
    {
        if (PlanPage is { } page) Main.Select(page);
    }

    /// <summary>Takes a module in: its activity joins the others (they tick in the order the modules were added).</summary>
    public void Add(IModule module)
    {
        if (module.Activity is { } activity) Activities.Add(activity);
        if (module is IClassExperience experience) experienceSources.Add(experience);
        if (module is IClassUnlocker unlocker) ClassUnlocker = unlocker;
        if (module.Observer is { } observer) observers.Add(observer);
        if (module.ReportSection is { } section) reportSections.Add(section);
        if (module.CompactView is { } compact) compactViews.Add(compact);
        if (module.PlanSection is { } plan) planSections.Add(plan);
        if (module.SelfCheck is { } check) selfChecks.Add(check);
        if (module.ReservationOwner is { } holder) reservationOwners.Add(holder);
    }

    /// <summary>The modules' fragile points for <c>/prov selfcheck</c>, in the order the modules were added.</summary>
    public IReadOnlyList<ISelfCheckPart> SelfChecks => selfChecks;

    /// <summary>The modules' parts of the Plan page, in the order the modules were added.</summary>
    public IReadOnlyList<IPlanSection> PlanSections => planSections;

    /// <summary>The modules' strips for the compact window, in the order the modules were added.</summary>
    public IReadOnlyList<ICompactView> CompactViews => compactViews;

    /// <summary>The modules' parts of the bug report, in the order the report has them.</summary>
    public IReadOnlyList<IReportSection> ReportSections => ReportOrder.Of(reportSections);

    /// <summary>Every frame: the core's own looks at the game, then the modules', in the order the modules were added.</summary>
    public void Observe()
    {
        foreach (var observer in observers) observer.Observe();
    }

    /// <summary>The window is there (it is made last: its pages need the modules).</summary>
    public void Attach(MainWindow main) => Main = main;

    /// <summary>Saves the settings and rebuilds the plan; pages call this after any change.</summary>
    public void Changed()
    {
        Config.Save();
        Plans.Invalidate();
    }
}
