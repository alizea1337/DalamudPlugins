using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Provenance.Core.Data;
using Provenance.Core.Logic.Diagnostics;
using Provenance.Core.Workers;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Game;

/// <summary>
/// <c>/prov selfcheck</c>: everything a game update can break under Provenance, checked only by reading. It never makes
/// a hook and never calls a game function. The core's own fragile points are declared next to their code (the movement
/// and fishing hooks, the window clicks, the Yes/No questions, the shipped tables); Provenance's compiled code is read
/// for every ClientStructs function, sheet, agent and window it uses (<see cref="CodeScan"/>); each module adds its own
/// (<see cref="ISelfCheckPart"/>). The summary goes to the chat, the full list to the debug log, the last result into the
/// bug report.
/// </summary>
/// <remarks>
/// The heavy part runs off the framework thread, so the game doesn't hitch: reading the plugin's code, the ClientStructs
/// addresses (static values), the sheets (Lumina keeps its sheets in a ConcurrentDictionary and its languages in Lazy
/// values; the catalogue is read off the framework thread the same way, <see cref="PlanService"/>) and the shipped
/// tables. Then, on the framework thread, one small step a frame: each of Provenance's own patterns (one scan of the
/// game's code), ECommons' click set-up, the hooks' state, and the few reads of game memory that changes (the scene
/// tasks, the layout, the character, the windows seen).
/// </remarks>
internal static class SelfCheck
{
    /// <summary>The last check this session, for the bug report.</summary>
    public static SelfCheckResult? Last { get; private set; }

    /// <summary>A check is under way (from the command to its result in the chat). Framework thread.</summary>
    private static bool busy;

    /// <summary>The command: starts the check; the chat hears the result a moment later.</summary>
    public static void Command(CoreContext core)
    {
        if (busy)
        {
            Services.Chat.Print("[Provenance] " + L("The self-check is already running; its result follows in a moment."));
            return;
        }
        Services.Chat.Print("[Provenance] " + L("Self-check started; the result follows in a few seconds."));
        var parts = core.SelfChecks.ToList();
        var watch = Stopwatch.StartNew();
        busy = true;
        Task.Run(Background)
            .ContinueWith(t => Services.Framework.RunOnFrameworkThread(() =>
            {
                try { OnFrames(core, parts, t, watch); }
                catch (Exception e)
                {
                    busy = false;
                    Services.Log.Error(e, "Self-check failed");
                    Services.Chat.PrintError("[Provenance] " + L("The self-check failed; the log has the error."));
                }
            }));
    }

    /// <summary>Everything that touches neither the game's memory nor the hooks nor the scanner: off the framework thread.</summary>
    private static List<CheckItem> Background()
    {
        var items = new List<CheckItem>();
        void Part(string feature, Func<IEnumerable<CheckItem>> part) => Collect(items, feature, part);
        var scan = CodeScan.Provenance;
        Part("Places", PlaceDoors.SelfCheck);
        Part("Yes/No questions", WhitelistTexts);
        Part("Travel", () => new[] { GameChecks.RawSheet("Travel", "transport/Aetheryte", "aethernet menus are chosen by Provenance's fallback words only") });
        Part("Plan and recipes", () => new[] { GameChecks.RawSheet("Plan and recipes", "BaseParam", "gear stats aren't capped by the game's own limits") });
        Part("Shipped tables", ShippedTables.Check);
        Part("Game functions", () => GameChecks.Functions(scan));
        Part("Game data", () => GameChecks.Sheets(scan));
        return items;
    }

    /// <summary>The core's Yes/No questions: each one's game text is there (a missing one leaves its question alone).</summary>
    private static IEnumerable<CheckItem> WhitelistTexts()
    {
        const string asks = "that question is left alone, so the step stops at it";
        return GameChecks.AddonTexts("Vendors", "the shop's purchase question", asks, Shopper.QuestionRows)
            .Concat(GameChecks.AddonTexts("Collectables for scrips", "the scrip-cap question", asks, Appraiser.QuestionRows))
            .Concat(GameChecks.AddonTexts("Travel", "the aetheryte ticket question", "the trip cannot recognise the ticket choice", Teleporter.TicketRow))
            .Concat(GameChecks.AddonTexts("Crafting", "self-repair's questions", asks, Crafter.RepairQuestionRows))
            .Concat(GameChecks.AddonTexts("Order run, allied societies", "the knock-out questions", "a knocked-out character isn't got back up; the run stops after its limit",
                Questions.KnockOutRows));
    }

    /// <summary>
    /// On the framework thread, one step a frame: each pattern Provenance looks for itself (the scans are kept, so the
    /// hooks' own checks after them only read), ECommons' click set-up, the movement and fishing hooks, then the scene
    /// tasks, the layout and the character, the windows, each module's part (their contract: framework thread); then the result.
    /// </summary>
    private static void OnFrames(CoreContext core, IReadOnlyList<ISelfCheckPart> modules, Task<List<CheckItem>> background, Stopwatch watch)
    {
        var items = new List<CheckItem>();
        if (background.IsCompletedSuccessfully) items.AddRange(background.Result);
        else
        {
            Services.Log.Error(background.Exception, "Self-check: the background part failed");
            items.Add(CheckItem.Broken("Provenance's core", CheckKind.Structure, "the self-check", "its main part failed (the log has the error)",
                "what it covers is unknown"));
        }
        var steps = new Queue<Action>();
        foreach (var pattern in Nav.MoveHooks.Patterns.Concat(Fishing.RodHooks.FallbackPatterns()))
            steps.Enqueue(() => Signatures.Unique(pattern, out _));
        steps.Enqueue(() => Collect(items, "Window clicks", Interact.SelfCheck));
        steps.Enqueue(() => Collect(items, "Own navigation", core.Mover.SelfCheck));
        steps.Enqueue(() => Collect(items, "Fishing", core.Angler.SelfCheck));
        steps.Enqueue(() =>
        {
            Collect(items, "Window clicks", Scene.SelfCheck);
            Collect(items, "Game structures", () => GameChecks.Structures(CodeScan.Provenance));
            Collect(items, "Stay active during runs", StayActiveTimers.SelfCheck);
            Collect(items, "Windows", () => WindowWatch.Check(CodeScan.Provenance.Windows));
        });
        foreach (var part in modules) steps.Enqueue(() => Collect(items, part.Feature, part.Check));
        Step(steps, () => Finish(items, watch));
    }

    /// <summary>Runs the next step now and the rest on the following frames, then <paramref name="done"/>.</summary>
    private static void Step(Queue<Action> steps, Action done)
    {
        if (steps.Count == 0)
        {
            done();
            return;
        }
        try { steps.Dequeue()(); }
        catch (Exception e) { Services.Log.Error(e, "Self-check: a step failed"); }
        Services.Framework.RunOnTick(() => Step(steps, done), default, 1, default);
    }

    /// <summary>The result to the chat and the logs.</summary>
    private static void Finish(List<CheckItem> items, Stopwatch watch)
    {
        busy = false;
        var result = new SelfCheckResult(items, watch.Elapsed);
        Last = result;
        var chat = result.ChatLines();
        Services.Chat.Print("[Provenance] " + chat[0]);
        foreach (var line in chat.Skip(1))
        {
            if (result.Broken > 0) Services.Chat.PrintError("[Provenance] " + line);
            else Services.Chat.Print("[Provenance] " + line);
        }
        DebugLog.Write("selfcheck", result.Summary + " " + result.Kinds);
        foreach (var line in result.Lines()) DebugLog.Write("selfcheck", line);
        Services.Log.Information("[Provenance] {Summary} {Kinds}", result.Summary, result.Kinds);
        if (CodeScan.Provenance.Unreadable > 0) DebugLog.Write("selfcheck", $"{CodeScan.Provenance.Unreadable} methods' code couldn't be read for the list");
    }

    private static void Collect(List<CheckItem> items, string feature, Func<IEnumerable<CheckItem>> part)
    {
        try { items.AddRange(part().ToList()); }
        catch (Exception e)
        {
            Services.Log.Error(e, "Self-check: the part for {Feature} failed", feature);
            items.Add(CheckItem.Broken(feature, CheckKind.Structure, "its self-check", $"its check failed ({e.GetType().Name}: {e.Message})",
                "what it covers is unknown; the log has the error"));
        }
    }

    /// <summary>The self-check's part of the bug report: the last result with its time, or that none was run (the report never runs one).</summary>
    public static void Write(ReportWriter report)
    {
        if (Last is { } last) last.Write(report);
        else
        {
            report.Section("Self-check");
            report.Line("Not run this session (/prov selfcheck runs it).");
        }
    }
}
