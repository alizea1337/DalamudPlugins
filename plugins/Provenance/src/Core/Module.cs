using System.Collections.Generic;
using System.Numerics;
using Provenance.Core.Data;
using Provenance.Core.Logic.Diagnostics;
using Provenance.Core.Logic.Run;
using Provenance.Core.UI.Pages;

namespace Provenance.Core;

/// <summary>An available source of experience for a chosen class. Read on the framework thread.</summary>
internal interface IClassExperience
{
    ExperienceActivity? ForClass(uint job, int level);
}

internal sealed record ExperienceActivity(string Description, Page Page, bool Daily);

/// <summary>
/// Unlocks crafting and gathering classes the character hasn't unlocked yet (a module's trip to the guilds): the Character
/// page shows its part, an order's "hasn't unlocked" issue offers it. Only ever started by the player's click. Framework thread.
/// </summary>
internal interface IClassUnlocker
{
    /// <summary>It has something to show on the Character page (a class not yet unlocked, or a trip under way or just ended).</summary>
    bool Shows { get; }

    /// <summary>Its rows on the Character page, under the page's heading.</summary>
    void Draw();

    /// <summary>A trip can unlock this class now.</summary>
    bool CanUnlock(uint job);

    /// <summary>Starts a trip for one class (the readiness issue's offer); why it can't, or null.</summary>
    string? Unlock(uint job);
}

/// <summary>
/// One of Provenance's activity modules as the core sees it: the order run, Cosmic Exploration, the custom
/// deliveries, the allied societies. The core knows no module by name; a module plugs into the core's connection
/// points through this, and only <c>Plugin.cs</c> lists the modules (<see cref="CoreContext.Add"/>, in the order
/// their activities tick).
/// </summary>
internal interface IModule
{
    /// <summary>"Orders", "Cosmic", "Deliveries", "Tribes": the name of its folder.</summary>
    string Name { get; }

    /// <summary>What it does with the character on its own. Null for a read-only module.</summary>
    IActivity? Activity { get; }

    /// <summary>Its look at the game every frame, whether or not its activity is under way. Null: it has none.</summary>
    IFrameObserver? Observer => null;

    /// <summary>Its own part of the bug report. Null: it has none.</summary>
    IReportSection? ReportSection => null;

    /// <summary>Its strip for the compact window. Null: it has none.</summary>
    ICompactView? CompactView => null;

    /// <summary>Its part of the Plan page. Null: it has none.</summary>
    IPlanSection? PlanSection => null;

    /// <summary>Its fragile points for <c>/prov selfcheck</c>. Null: it has none of its own.</summary>
    ISelfCheckPart? SelfCheck => null;

    /// <summary>It holds items in the bags for its activity (<see cref="CoreContext.Reservations"/>). Null: it holds none.</summary>
    IReservationOwner? ReservationOwner => null;
}

/// <summary>
/// An activity that reserves bag items under its key (a levequest's hand-in, a relic's components). At login and at every
/// run start the core releases entries whose owner isn't registered or no longer needs them. Framework thread.
/// </summary>
internal interface IReservationOwner
{
    /// <summary>The key it reserves under ("levequests").</summary>
    string Key { get; }

    /// <summary>Its name for the player, in the language in use ("Levequests").</summary>
    string Name { get; }

    /// <summary>The entry is still needed (its leve is still in the journal, its relic stage still open).</summary>
    bool StillNeeds(Logic.Inventory.ItemReservation entry);
}

/// <summary>
/// A feature's fragile points for <c>/prov selfcheck</c>: what a game update can break under it (game functions and
/// hooks, sheets, rows and texts it is built on, shipped tables built from the game's files), declared next to the code
/// that uses them. Framework thread; it only reads (a hook it checks is made disabled and let go, or reported as made).
/// </summary>
internal interface ISelfCheckPart
{
    /// <summary>The feature in the window's words ("Cosmic Exploration"): named should the check itself fail.</summary>
    string Feature { get; }

    IEnumerable<CheckItem> Check();
}

/// <summary>
/// A module's part of the Plan page: its own plan (this week's deliveries, today's allied societies), drawn with the
/// module's own code. The Plan page draws the sections of the modules in the order the modules were added, each
/// while it <see cref="Shows"/>, under what the page has itself, and only while there is no order.
/// </summary>
internal interface IPlanSection
{
    /// <summary>It has something to show right now.</summary>
    bool Shows { get; }

    void Draw(GameCatalog catalog);
}

/// <summary>
/// A plan section that leads the Plan page while it shows: it stands at the top, above the order. With no order it
/// takes the place of "Nothing planned yet" and the page is its own, so the action bar has its status and buttons.
/// </summary>
internal interface IPlanLead : IPlanSection
{
    /// <summary>The action bar's line while the page is this section's.</summary>
    (string Text, Vector4 Color) Status { get; }

    /// <summary>The action bar's buttons while the page is this section's, primary last.</summary>
    IEnumerable<FooterAction> Actions { get; }
}

/// <summary>What the compact window shows: a dot in a colour, a headline with a detail beside it, and under them a progress bar (null: none) with its text.</summary>
internal readonly record struct CompactState(Vector4 Dot, string Headline, string Detail, float? Fraction, string Progress);

/// <summary>
/// A module's strip for the compact window: what its activity is doing, how far along it is, and its buttons. The
/// window shows one module's strip at a time and picks it from what each says about itself
/// (<see cref="CompactStrip.Pick"/>).
/// </summary>
internal interface ICompactView
{
    /// <summary>Whether the strip is this one's to show right now.</summary>
    CompactClaim Claim { get; }

    CompactState State { get; }

    /// <summary>The buttons at the bottom right, primary last.</summary>
    IReadOnlyList<FooterAction> Actions { get; }

    /// <summary>
    /// What the compact card shows beyond the strip: the thing being worked on, the next steps and the latest log
    /// lines. A module that has none of these leaves it empty and the card shows the strip's headline and detail.
    /// </summary>
    CompactDetails Details => CompactDetails.Empty;

    /// <summary>
    /// The activity's own page, where the Run page sends the player for its settings and questions (null: none). Each
    /// view says it: a page that is its own view gives itself.
    /// </summary>
    Page? Home { get; }
}

/// <summary>The thing being worked on: a title (an item, a quest, a client) and what is being done with it.</summary>
/// <param name="Icon">The game icon to show (0: the module's glyph instead).</param>
/// <param name="Job">A job whose glyph and colour go with it (0: none).</param>
internal readonly record struct CompactNow(string Title, string Action, uint Icon = 0, uint Job = 0, bool Hq = false);

/// <summary>One step still to come, in order.</summary>
internal readonly record struct CompactStep(string Text, string Detail = "", uint Icon = 0, uint Job = 0);

/// <param name="Glyph">The module's own glyph, for a step or a now without an icon.</param>
/// <param name="Now">The thing being worked on; null: the strip's headline and detail stand in for it.</param>
/// <param name="Next">The next steps in order; the card shows the first three.</param>
/// <param name="Log">The latest log lines, newest first (<see cref="RunFeed.Latest"/>).</param>
/// <param name="Timing">"23 min left", "12 min so far" (<see cref="CompactText.Timing"/>), or "".</param>
/// <param name="NextTitle">The heading over <paramref name="Next"/> when it isn't the run's own order ("Still missing"); null shows "Next".</param>
internal sealed record CompactDetails(Dalamud.Interface.FontAwesomeIcon Glyph, CompactNow? Now, IReadOnlyList<CompactStep> Next,
    IReadOnlyList<CompactLine> Log, string Timing, string? NextTitle = null)
{
    public static readonly CompactDetails Empty = new(Dalamud.Interface.FontAwesomeIcon.Circle, null, [], [], "");
}

/// <summary>
/// A module's look at the game every frame, outside its activity (comparing what a window of the game shows with
/// what was worked out, watching quests done by hand). Framework thread, after the activities and the security
/// checks, in the order the modules were added; one that throws ends the frame's tick like anything else in it.
/// </summary>
internal interface IFrameObserver
{
    void Observe();
}
