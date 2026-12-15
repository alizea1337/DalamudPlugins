using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using Dalamud.Memory;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using Provenance.Core.Logic.Diagnostics;

namespace Provenance.Core.Game;

/// <summary>
/// A debug probe for levequests (step L0 of <c>.scratch/leves-relics/PLAN.md</c>): <c>/prov leveprobe</c> switches it on
/// or off. While on, it reads every quarter second what the game shows about leves and writes to the debug log only what
/// changed: the allowances and their next refresh, each accepted leve's journal entry (id, sequence, flags, seed, clear
/// class), the items a delivery leve asks for against the bags (NQ and HQ), which windows are open, and the values of the
/// leve windows (the counter, its difficulty choice, the journal, the hand-in, the result). The owner plays leves by hand
/// meanwhile, so the later steps are built on fields seen to move. <c>/prov leveprobe once</c> logs one full reading.
/// </summary>
/// <remarks>
/// Read-only: no click, callback or game call that changes anything. Framework thread; every pointer is looked up afresh
/// each reading and none is kept. It stops on its own after two hours. Each reading's changes go to the log as one
/// write; a closed window is one line, not one per value; a value that keeps changing is muted after
/// <see cref="MuteAfter"/> changes. Window texts go in the log only when they are a leve's name (two words or more) or
/// the name of an item an accepted leve asks for; any other text (it could carry a player's or retainer's name) is
/// written as its length. Prompts (Yes/No, menus, talk) are logged only as shown or gone.
/// </remarks>
internal sealed unsafe class LeveProbe
{
    private const string Area = "leveprobe";
    private const int MaxValues = 160;
    private const int MaxText = 80;
    private const int MuteAfter = 40;
    private const int MaxLines = 200;
    private static readonly TimeSpan MuteWindow = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Every = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan Limit = TimeSpan.FromHours(2);

    /// <summary>The leve windows whose values are logged (names as the game has them; unknown ones are simply never open).</summary>
    private static readonly HashSet<string> Dumped =
        ["GuildLeve", "GuildLeveDifficulty", "JournalDetail", "JournalResult", "JournalAccept", "Request", "LeveQuestComplete"];

    /// <summary>Windows that open and close all the time and say nothing about leves.</summary>
    private static readonly HashSet<string> Noise =
        ["Tooltip", "ItemDetail", "ActionDetail", "ContextMenu", "AddonContextSub", "ChatLogPanel_0", "ChatLogPanel_1",
         "ChatLogPanel_2", "ChatLogPanel_3", "ChatLog", "NamePlate", "ScreenInfoFrontBack", "FadeMiddle", "FadeBack"];

    private readonly Stopwatch clock = new();
    private TimeSpan next;
    private ProbeLog log = new(MuteAfter, MuteWindow, WindowOf);
    private HashSet<string>? leveNames;
    private readonly HashSet<string> askedItemNames = new(StringComparer.Ordinal);

    public bool On { get; private set; }

    /// <summary>The command: <c>leveprobe</c> (on/off), <c>leveprobe once</c>, <c>leveprobe stop</c>.</summary>
    public void Command(string what)
    {
        try
        {
            switch (what)
            {
                case "once":
                    Log("=== one reading", ProbeSnapshot.Changes(null, Read()));
                    Services.Chat.Print("[Provenance] Leve probe: one reading is in the debug log.");
                    return;
                case "stop":
                    Stop("stopped");
                    return;
                case "":
                    if (On) Stop("stopped");
                    else Start();
                    return;
                default:
                    Services.Chat.Print("[Provenance] /prov leveprobe — log leve state changes until typed again (2 hours at most); /prov leveprobe once — one full reading.");
                    return;
            }
        }
        catch (Exception e)
        {
            Fault(e);
        }
    }

    /// <summary>Every frame: a reading every quarter second while on. A fault stops only this probe.</summary>
    public void Tick()
    {
        if (!On) return;
        try
        {
            var now = clock.Elapsed;
            if (now > Limit) { Stop("ended after two hours"); return; }
            if (now < next) return;
            next = now + Every;
            Log(null, log.Next(Read(), now));
        }
        catch (Exception e)
        {
            Fault(e);
        }
    }

    private static readonly LeveProbe steps = new();

    /// <summary>
    /// One full reading to the debug log under <paramref name="heading"/>, whether the probe is on or not: a levequest run
    /// writes one at each of its steps (owner, D12), so a bug report carries the same fields as the probe, through the
    /// same text filter. Framework thread. Never throws.
    /// </summary>
    public static void Step(string heading)
    {
        try
        {
            Log($"=== leve run: {heading}", ProbeSnapshot.Changes(null, steps.Read()));
        }
        catch (Exception e)
        {
            Services.Log.Warning(e, "The leve run's probe reading failed");
        }
    }

    private void Start()
    {
        On = true;
        log = new ProbeLog(MuteAfter, MuteWindow, WindowOf);
        next = TimeSpan.Zero;
        clock.Restart();
        Log("=== probe on", []);
        Services.Chat.Print("[Provenance] Leve probe on: changes go to the debug log. Type /prov leveprobe again to stop.");
    }

    public void Stop(string why)
    {
        if (!On) { Services.Chat.Print("[Provenance] The leve probe isn't on."); return; }
        On = false;
        leveNames = null;
        askedItemNames.Clear();
        Log($"=== probe {why} after {clock.Elapsed.TotalMinutes:0.0} min", []);
        Services.Chat.Print($"[Provenance] Leve probe {why}: it is in the debug log.");
    }

    private void Fault(Exception e)
    {
        Services.Log.Error(e, "Leve probe failed");
        if (On)
        {
            Log($"=== probe stopped by a fault ({e.GetType().Name})", []);
            Services.Chat.PrintError($"[Provenance] The leve probe stopped on a fault ({e.GetType().Name}); the readings before it are in the debug log.");
        }
        else Services.Chat.PrintError($"[Provenance] The leve probe's reading failed ({e.GetType().Name}).");
        On = false;
        leveNames = null;
        askedItemNames.Clear();
    }

    /// <summary>A window value's window ("window Request value 3" → "window Request"): closing the window logs one line.</summary>
    private static string? WindowOf(string key)
        => key.StartsWith("window ", StringComparison.Ordinal) && key.IndexOf(" value ", StringComparison.Ordinal) is > 0 and var at ? key[..at] : null;

    // ---- One reading ----

    private Dictionary<string, string> Read()
    {
        var values = new Dictionary<string, string>();
        ReadJournal(values);
        ReadWindows(values);
        return values;
    }

    private void ReadJournal(Dictionary<string, string> values)
    {
        var quests = QuestManager.Instance();
        if (quests == null) { values["journal"] = "not loaded"; return; }
        values["allowances"] = quests->NumLeveAllowances.ToString(CultureInfo.InvariantCulture);
        values["next refresh"] = DateTimeOffset.FromUnixTimeSeconds(QuestManager.GetNextLeveAllowancesUnixTimestamp()).ToString("u", CultureInfo.InvariantCulture);
        values["accepted leves"] = quests->NumAcceptedLeveQuests.ToString(CultureInfo.InvariantCulture);
        foreach (ref var work in quests->LeveQuests)
        {
            if (work.LeveId == 0) continue;
            var id = work.LeveId;
            values[$"leve {id}"] = $"seq {work.Sequence}, flags 0x{work.Flags:X4}, seed {work.LeveSeed}, clear class {work.ClearClass}, "
                + $"hidden {work.IsHidden}, priority {work.IsPriority}, completed before {quests->IsLevequestComplete(id)}";
            if (Asked(id) is not { } asked) continue;
            for (var i = 0; i < asked.Items.Length; i++)
            {
                var item = asked.Items[i];
                values[$"leve {id} slot {i} item {item}"] = $"wants {asked.Counts[i]}, sets {asked.Repeats + 1}, "
                    + $"bags NQ {GameState.BagCount(item, false)} HQ {GameState.BagCount(item, true)}";
                if (Services.Data.GetExcelSheet<Item>().GetRowOrDefault(item) is { } row) askedItemNames.Add(Plain(row.Name.ExtractText()));
            }
        }
    }

    /// <summary>A delivery leve's requested items and counts (the CraftLeve row its Leve row points to), or null.</summary>
    private static (uint[] Items, int[] Counts, int Repeats)? Asked(uint leveId)
    {
        var leve = Services.Data.GetExcelSheet<Leve>().GetRowOrDefault(leveId);
        if (leve == null) return null;
        var craft = Services.Data.GetExcelSheet<CraftLeve>().GetRowOrDefault(leve.Value.DataId.RowId);
        if (craft == null || craft.Value.Leve.RowId != leveId) return null;
        var items = new List<uint>();
        var counts = new List<int>();
        for (var i = 0; i < craft.Value.Item.Count && i < craft.Value.ItemCount.Count; i++)
        {
            var item = craft.Value.Item[i].RowId;
            if (item == 0) continue;
            items.Add(item);
            counts.Add(craft.Value.ItemCount[i]);
        }
        return (items.ToArray(), counts.ToArray(), craft.Value.Repeats);
    }

    private void ReadWindows(Dictionary<string, string> values)
    {
        var manager = RaptureAtkUnitManager.Instance();
        if (manager == null) return;
        ref var loaded = ref manager->AtkUnitManager.AllLoadedUnitsList;
        var entries = loaded.Entries;
        for (var i = 0; i < loaded.Count && i < entries.Length; i++)
        {
            var addon = entries[i].Value;
            if (addon == null || !addon->IsVisible) continue;
            var name = addon->NameString;
            if (name.Length == 0 || name[0] == '_' || Noise.Contains(name)) continue;
            values[$"window {name}"] = $"shown, {addon->AtkValuesCount} values";
            if (Dumped.Contains(name)) ReadValues(values, name, addon);
        }
    }

    private void ReadValues(Dictionary<string, string> values, string name, AtkUnitBase* addon)
    {
        var count = Math.Min((int)addon->AtkValuesCount, MaxValues);
        for (var i = 0; i < count; i++)
        {
            var value = addon->AtkValues[i];
            var shown = value.Type switch
            {
                AtkValueType.Int => value.Int.ToString(CultureInfo.InvariantCulture),
                AtkValueType.UInt => value.UInt.ToString(CultureInfo.InvariantCulture),
                AtkValueType.Float => value.Float.ToString("0.###", CultureInfo.InvariantCulture),
                AtkValueType.Bool => value.Byte != 0 ? "true" : "false",
                AtkValueType.String or AtkValueType.ConstString or AtkValueType.ManagedString => Text(value),
                AtkValueType.Undefined or AtkValueType.Null => null,
                _ => value.Type.ToString(),
            };
            if (shown != null) values[$"window {name} value {i}"] = shown;
        }
    }

    /// <summary>
    /// A window text: as is when it is a leve's name of two words or more, or the name of an item an accepted leve asks
    /// for; otherwise only its length. One-word texts never pass: a retainer's name is one word and could equal a name.
    /// </summary>
    private string Text(AtkValue value)
    {
        if (value.String.Value == null) return "text (none)";
        var text = Plain(MemoryHelper.ReadSeStringNullTerminated((nint)value.String.Value).TextValue);
        if (text.Length == 0) return "text (empty)";
        leveNames ??= LeveNames();
        var known = text.Contains(' ') && (leveNames.Contains(text) || askedItemNames.Contains(text));
        return known ? $"\"{(text.Length > MaxText ? text[..MaxText] : text)}\"" : $"text ({text.Length} chars)";
    }

    private static HashSet<string> LeveNames()
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var leve in Services.Data.GetExcelSheet<Leve>())
            if (Plain(leve.Name.ExtractText()) is { Length: > 0 } name) names.Add(name);
        return names;
    }

    /// <summary>A text without the game's private-use glyphs (the HQ mark and the like) and soft hyphens, trimmed.</summary>
    private static string Plain(string text)
    {
        var plain = new StringBuilder(text.Length);
        foreach (var c in text)
            if (c != '­' && c is not (>= '' and <= '')) plain.Append(c);
        return plain.ToString().Trim();
    }

    /// <summary>One write per reading: a heading line (or none) and the changes, indented under it.</summary>
    private static void Log(string? heading, List<string> lines)
    {
        if (heading == null && lines.Count == 0) return;
        var text = new StringBuilder(heading ?? "changes:");
        foreach (var line in lines.Take(MaxLines)) text.Append(Environment.NewLine).Append("    ").Append(line);
        if (lines.Count > MaxLines) text.Append(Environment.NewLine).Append($"    ... {lines.Count - MaxLines} more");
        DebugLog.Write(Area, text.ToString());
    }
}
