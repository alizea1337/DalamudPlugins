using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel;
using Provenance.Core.Logic.Diagnostics;

namespace Provenance.Core.Game;

/// <summary>
/// The pieces <c>/prov selfcheck</c> is made of (<see cref="SelfCheck"/>): a signature found exactly once, a hook that
/// can be made, the ClientStructs functions and the sheets Provenance's code uses (<see cref="CodeScan"/>), game texts
/// a whitelist is built from, and plausible values in the structures read every frame. Everything here only reads;
/// framework thread.
/// </summary>
internal static unsafe class GameChecks
{
    /// <summary>What a missing game function does: the code that calls it throws, and an activity that keeps failing stops.</summary>
    private const string FunctionEffect = "the steps that need it fail with an error and the activity stops with a reason";

    /// <summary>
    /// A byte pattern Provenance scans the game's code for itself: found exactly once. Several places mean the first is
    /// taken, which may be the wrong one after an update.
    /// </summary>
    /// <param name="what">The game function in a few words: "walking input".</param>
    public static CheckItem Signature(string feature, string what, string signature, string effect)
    {
        var label = $"{what} [{signature}]";
        nint[] found;
        try { found = Services.SigScanner.ScanAllText(signature); }
        catch (Exception e)
        {
            return CheckItem.Broken(feature, CheckKind.Signature, label, $"the game's {what} couldn't be looked for ({e.GetType().Name})", effect);
        }
        return found.Length switch
        {
            1 => CheckItem.Ok(feature, CheckKind.Signature, label),
            0 => CheckItem.Broken(feature, CheckKind.Signature, label, $"the game's {what} wasn't found", effect),
            var n => CheckItem.Broken(feature, CheckKind.Signature, label, $"the pattern for the game's {what} matches {n} places (one expected)", effect),
        };
    }

    /// <summary>A hook on this address can be made: made disabled and let go at once (it never runs).</summary>
    public static CheckItem Hook<T>(string feature, string what, nint address, T detour, string effect) where T : Delegate
    {
        if (address == 0) return CheckItem.Broken(feature, CheckKind.Hook, what, $"the hook on the game's {what} has no address", effect);
        try
        {
            using var hook = Services.GameInterop.HookFromAddress(address, detour);
            return CheckItem.Ok(feature, CheckKind.Hook, what);
        }
        catch (Exception e)
        {
            return CheckItem.Broken(feature, CheckKind.Hook, what, $"the hook on the game's {what} couldn't be made ({e.GetType().Name})", effect);
        }
    }

    /// <summary>
    /// Game texts a Yes/No whitelist is built from: each row is there with text. A missing one makes that whitelist
    /// refuse (the question is left alone), so the feature stops at the question instead.
    /// </summary>
    public static IEnumerable<CheckItem> AddonTexts(string feature, string use, string effect, params uint[] rows)
    {
        var sheet = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Addon>();
        foreach (var row in rows)
        {
            var text = sheet.GetRowOrDefault(row)?.Text.ExtractText() ?? "";
            yield return text.Trim().Length > 0
                ? CheckItem.Ok(feature, CheckKind.Data, $"Addon {row} ({use})")
                : CheckItem.Broken(feature, CheckKind.Data, $"Addon {row} ({use})", $"the game text Addon {row} ({use}) is missing", effect);
        }
    }

    /// <summary>A sheet read by name (no typed row): there, with rows.</summary>
    public static CheckItem RawSheet(string feature, string name, string effect)
    {
        try
        {
            var sheet = Services.Data.GetExcelSheet<RawRow>(name: name);
            return sheet.Count > 0
                ? CheckItem.Ok(feature, CheckKind.Data, name)
                : CheckItem.Broken(feature, CheckKind.Data, name, $"the game data sheet {name} has no rows", effect);
        }
        catch (Exception e)
        {
            return CheckItem.Broken(feature, CheckKind.Data, name, $"the game data sheet {name} couldn't be read ({e.GetType().Name})", effect);
        }
    }

    /// <summary>Every ClientStructs function and static address Provenance's code calls has an address.</summary>
    public static IEnumerable<CheckItem> Functions(CodeScan scan)
    {
        foreach (var ((owner, name), features) in scan.Functions.OrderBy(f => f.Key.Owner.Name, StringComparer.Ordinal).ThenBy(f => f.Key.Name, StringComparer.Ordinal))
        {
            var what = $"{owner.Name}.{name}";
            var feature = CodeScan.Join(features);
            nint value;
            try
            {
                var address = owner.GetNestedType("Addresses", BindingFlags.Public | BindingFlags.NonPublic)!
                    .GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
                value = (nint)address.GetType().GetField("Value")!.GetValue(address)!;
            }
            catch (Exception e)
            {
                value = 0;
                what += $" ({e.GetType().Name})";
            }
            yield return value != 0
                ? CheckItem.Ok(feature, CheckKind.Function, what)
                : CheckItem.Broken(feature, CheckKind.Function, what, $"the game function {what} wasn't found", FunctionEffect);
        }
    }

    /// <summary>Every sheet Provenance's code opens (by row type, or through a row reference) can be read and has rows.</summary>
    public static IEnumerable<CheckItem> Sheets(CodeScan scan)
    {
        var plain = typeof(Dalamud.Plugin.Services.IDataManager).GetMethod(nameof(Dalamud.Plugin.Services.IDataManager.GetExcelSheet))!;
        var subrows = typeof(Dalamud.Plugin.Services.IDataManager).GetMethod(nameof(Dalamud.Plugin.Services.IDataManager.GetSubrowExcelSheet))!;
        foreach (var ((row, hasSubrows), features) in scan.Sheets.OrderBy(s => s.Key.Row.Name, StringComparer.Ordinal))
        {
            var feature = CodeScan.Join(features);
            var name = row.GetCustomAttributesData().FirstOrDefault(a => a.AttributeType.Name == "SheetAttribute")?.ConstructorArguments.FirstOrDefault().Value as string ?? row.Name;
            const string effect = "what reads it fails or finds nothing";
            CheckItem item;
            try
            {
                var sheet = (hasSubrows ? subrows : plain).MakeGenericMethod(row).Invoke(Services.Data, new object?[] { null, null });
                var count = sheet?.GetType().GetProperty("Count")?.GetValue(sheet) as int? ?? 0;
                item = count > 0
                    ? CheckItem.Ok(feature, CheckKind.Data, $"{name} ({count:N0} rows)")
                    : CheckItem.Broken(feature, CheckKind.Data, name, $"the game data sheet {name} has no rows", effect);
            }
            catch (Exception e)
            {
                var inner = e is TargetInvocationException { InnerException: { } x } ? x : e;
                item = CheckItem.Broken(feature, CheckKind.Data, name, $"the game data sheet {name} couldn't be read ({inner.GetType().Name}: {inner.Message})", effect);
            }
            yield return item;
        }
    }

    /// <summary>
    /// Plausible values in what is read from memory: the singletons Provenance reaches for are there, the agents it asks
    /// for exist, the zone's layout is the zone the client is in, the character's position is a real one, the bags have
    /// their sizes. Most need a character logged in; without one they wait to be seen.
    /// </summary>
    public static List<CheckItem> Structures(CodeScan scan)
    {
        const string effect = "what reads it may misbehave; check the features that use it";
        var items = new List<CheckItem>();
        // The agents are reached through the UI module: never asked for before it is there (that would read through null).
        var framework = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.Instance();
        var uiReady = framework != null && framework->UIModule != null;
        foreach (var (type, features) in scan.Instances.OrderBy(i => i.Key.Name, StringComparer.Ordinal))
        {
            var feature = CodeScan.Join(features);
            var what = $"{type.Name}.Instance()";
            if (!uiReady && (type.Name.StartsWith("Agent", StringComparison.Ordinal) || type.Name == "UIModule"))
            {
                items.Add(new CheckItem(feature, CheckKind.Structure, what, CheckState.WhenSeen, "the game's interface isn't there yet"));
                continue;
            }
            bool there;
            try
            {
                var result = type.GetMethod("Instance", BindingFlags.Public | BindingFlags.Static, Type.EmptyTypes)!.Invoke(null, null);
                there = result is Pointer pointer && Pointer.Unbox(pointer) != null;
            }
            catch (Exception e)
            {
                var inner = e is TargetInvocationException { InnerException: { } x } ? x : e;
                items.Add(CheckItem.Broken(feature, CheckKind.Structure, what, $"{what} couldn't be reached ({inner.GetType().Name})", effect));
                continue;
            }
            // Agents are always there once the agent module is; the other singletons may wait for a zone or a log-in.
            if (there) items.Add(CheckItem.Ok(feature, CheckKind.Structure, what));
            else if (type.Name.StartsWith("Agent", StringComparison.Ordinal) && Services.ClientState.IsLoggedIn)
                items.Add(CheckItem.Broken(feature, CheckKind.Structure, what, $"the game's {type.Name} wasn't there", effect));
            else items.Add(new CheckItem(feature, CheckKind.Structure, what, CheckState.WhenSeen, "not there right now (logged out or not in its place)"));
        }

        var agents = uiReady ? AgentModule.Instance() : null;
        foreach (var (id, features) in scan.AgentIds.OrderBy(a => a.Key))
        {
            var what = $"agent {(AgentId)id}";
            var feature = CodeScan.Join(features);
            if (agents == null) items.Add(new CheckItem(feature, CheckKind.Structure, what, CheckState.WhenSeen, "the agent module isn't there yet"));
            else if (agents->GetAgentByInternalId((AgentId)id) != null) items.Add(CheckItem.Ok(feature, CheckKind.Structure, what));
            else items.Add(CheckItem.Broken(feature, CheckKind.Structure, what, $"the game's {what} wasn't there", effect));
        }

        if (!Services.ClientState.IsLoggedIn || Services.Objects.LocalPlayer is not { } me)
        {
            items.Add(new CheckItem("Provenance's core", CheckKind.Structure, "character, zone layout and bags", CheckState.WhenSeen, "log in and run /prov selfcheck again"));
            return items;
        }

        var at = me.Position;
        items.Add(float.IsFinite(at.X) && float.IsFinite(at.Y) && float.IsFinite(at.Z) && at != default && MathF.Abs(at.X) < 10000 && MathF.Abs(at.Z) < 10000
            ? CheckItem.Ok("Own navigation", CheckKind.Structure, "the character's position")
            : CheckItem.Broken("Own navigation", CheckKind.Structure, "the character's position", "the character's position doesn't look real", "trips may go the wrong way"));

        var world = LayoutWorld.Instance();
        var layout = world == null ? null : world->ActiveLayout;
        var territory = Services.ClientState.TerritoryType;
        if (layout == null || layout->InitState != 7)
            items.Add(new CheckItem("Own navigation", CheckKind.Structure, "the zone's layout", CheckState.WhenSeen, "still loading; run it again in a moment"));
        else if (layout->TerritoryTypeId == territory)
            items.Add(CheckItem.Ok("Own navigation", CheckKind.Structure, $"the zone's layout (zone {territory})"));
        else
            items.Add(CheckItem.Broken("Own navigation", CheckKind.Structure, "the zone's layout",
                $"the layout says zone {layout->TerritoryTypeId}, the client {territory}", "the map is read for the wrong zone; own navigation can't be trusted until it's fixed"));

        var inventory = InventoryManager.Instance();
        if (inventory == null) return items;
        foreach (var (type, size) in new[]
                 {
                     (InventoryType.Inventory1, 35), (InventoryType.Inventory2, 35), (InventoryType.Inventory3, 35), (InventoryType.Inventory4, 35),
                     (InventoryType.EquippedItems, 14), (InventoryType.Crystals, 18),
                 })
        {
            var container = inventory->GetInventoryContainer(type);
            var what = $"bag {type}";
            if (container == null || !container->IsLoaded)
                items.Add(new CheckItem("Plan and recipes", CheckKind.Structure, what, CheckState.WhenSeen, "not loaded yet"));
            else if (container->Size == size)
                items.Add(CheckItem.Ok("Plan and recipes", CheckKind.Structure, $"{what} ({size} slots)"));
            else
                items.Add(CheckItem.Broken("Plan and recipes", CheckKind.Structure, what, $"{what} has {container->Size} slots, {size} expected",
                    "counting items in the bags may be wrong, so plans and runs may misjudge what you have"));
        }
        return items;
    }
}
