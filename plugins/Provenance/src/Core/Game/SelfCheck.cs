using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Provenance.Core.Data;
using Provenance.Core.Logic.Diagnostics;
using Provenance.Core.Workers;

namespace Provenance.Core.Game;

/// <summary>
/// <c>/prov selfcheck</c>: everything a game update can break under Provenance, checked in a few seconds and only by
/// reading. The core's own fragile points are declared next to their code (the movement and fishing hooks, the
/// window clicks, the door questions, the shipped tables); Provenance's compiled code is read for every ClientStructs
/// function, sheet, agent and window it uses (<see cref="CodeScan"/>); each module adds its own
/// (<see cref="ISelfCheckPart"/>). The summary goes to the chat, the full list to the debug log, and the last result
/// into the bug report. Framework thread (a chat command is).
/// </summary>
internal static class SelfCheck
{
    /// <summary>The last check this session, for the bug report.</summary>
    public static SelfCheckResult? Last { get; private set; }

    public static SelfCheckResult Run(CoreContext core)
    {
        var watch = Stopwatch.StartNew();
        var items = new List<CheckItem>();
        void Part(string feature, Func<IEnumerable<CheckItem>> part)
        {
            try { items.AddRange(part().ToList()); }
            catch (Exception e)
            {
                Services.Log.Error(e, "Self-check: the part for {Feature} failed", feature);
                items.Add(CheckItem.Broken(feature, CheckKind.Structure, "its self-check", $"its check failed ({e.GetType().Name}: {e.Message})",
                    "what it covers is unknown; the log has the error"));
            }
        }

        CodeScan? scan = null;
        Part("Provenance's core", () =>
        {
            scan = CodeScan.Provenance;
            return Array.Empty<CheckItem>();
        });
        Part("Own navigation", core.Mover.SelfCheck);
        Part("Fishing", core.Angler.SelfCheck);
        Part("Window clicks", Interact.SelfCheck);
        Part("Window clicks", Scene.SelfCheck);
        Part("Places", PlaceDoors.SelfCheck);
        Part("Travel", () => new[] { GameChecks.RawSheet("Travel", "transport/Aetheryte", "aethernet menus are chosen by Provenance's fallback words only") });
        Part("Plan and recipes", () => new[] { GameChecks.RawSheet("Plan and recipes", "BaseParam", "gear stats aren't capped by the game's own limits") });
        Part("Shipped tables", ShippedTables.Check);
        if (scan != null)
        {
            Part("Game functions", () => GameChecks.Functions(scan));
            Part("Game data", () => GameChecks.Sheets(scan));
            Part("Game structures", () => GameChecks.Structures(scan));
            Part("Windows", () => WindowWatch.Check(scan.Windows));
        }
        foreach (var part in core.SelfChecks) Part(part.Feature, part.Check);

        var result = new SelfCheckResult(items, watch.Elapsed);
        Last = result;
        return result;
    }

    /// <summary>The command: runs it, says the summary and what is broken in the chat, writes the full list to the debug log.</summary>
    public static void Command(CoreContext core)
    {
        var result = Run(core);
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
}
