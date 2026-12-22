using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel;
using Provenance.Core.Game.Nav;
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
    /// A byte pattern Provenance scans the game's code for itself: it matches exactly once and leads into the game's
    /// code (<see cref="Signatures"/>; several matches are never used). Framework thread.
    /// </summary>
    /// <param name="what">The game function in a few words: "walking input".</param>
    public static CheckItem Signature(string feature, string what, string signature, string effect)
    {
        var label = $"{what} [{signature}]";
        return Signatures.Unique(signature, out var why) != 0
            ? CheckItem.Ok(feature, CheckKind.Signature, label)
            : CheckItem.Broken(feature, CheckKind.Signature, label, $"the game's {what} {why}", effect);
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
    /// Plausible values in what is read from memory, only by reading static addresses and fields (never calling a game
    /// function, whose table slot may have moved): the zone's layout is the zone the client is in, the character's
    /// position is a real one. The agents Provenance asks for are reached through the UI module's functions, so they are
    /// checked when used. Framework thread; most need a character logged in.
    /// </summary>
    public static List<CheckItem> Structures(CodeScan scan)
    {
        var items = new List<CheckItem>();
        foreach (var (id, features) in scan.AgentIds.OrderBy(a => a.Key))
            items.Add(new CheckItem(CodeScan.Join(features), CheckKind.Structure, $"agent {(AgentId)id}", CheckState.WhenSeen, "checked when used"));
        foreach (var (type, features) in scan.Instances.Where(i => i.Key.Name.StartsWith("Agent", StringComparison.Ordinal) && i.Key.Name != "AgentModule")
                     .OrderBy(i => i.Key.Name, StringComparer.Ordinal))
            items.Add(new CheckItem(CodeScan.Join(features), CheckKind.Structure, type.Name, CheckState.WhenSeen, "checked when used"));

        // The scrip exchange's page count is read from a byte ClientStructs doesn't name (see ExchangeWindow).
        const string pages = "the scrip exchange's page list";
        items.Add(ExchangeWindow.InclusionListCheck() switch
        {
            null => new CheckItem("Master books", CheckKind.Structure, pages, CheckState.WhenSeen, "open a scrip exchange and run /prov selfcheck again"),
            { Ok: true } ok => CheckItem.Ok("Master books", CheckKind.Structure, $"{pages} ({ok.Detail})"),
            var broken => CheckItem.Broken("Master books", CheckKind.Structure, pages, broken.Value.Detail, "buying at scrip exchanges stops before choosing a page"),
        });

        // So is the game's word that it asks whether a ticket pays for a teleport (see Teleporter).
        const string ticket = "the teleport's ticket question";
        items.Add(Teleporter.TicketFlagCheck() switch
        {
            null => new CheckItem("Travel", CheckKind.Structure, ticket, CheckState.WhenSeen, "run /prov selfcheck again while the game asks whether to use an Aetheryte Ticket"),
            true => CheckItem.Ok("Travel", CheckKind.Structure, ticket),
            false => CheckItem.Broken("Travel", CheckKind.Structure, ticket, "the game's flag and its ticket window don't agree", "the ticket question may be left to you"),
        });

        if (!Services.ClientState.IsLoggedIn || Services.Objects.LocalPlayer is not { } me)
        {
            items.Add(new CheckItem("Provenance's core", CheckKind.Structure, "the character and the zone's layout", CheckState.WhenSeen, "log in and run /prov selfcheck again"));
            return items;
        }

        var at = me.Position;
        items.Add(float.IsFinite(at.X) && float.IsFinite(at.Y) && float.IsFinite(at.Z) && at != default && MathF.Abs(at.X) < 10000 && MathF.Abs(at.Z) < 10000
            ? CheckItem.Ok("Own navigation", CheckKind.Structure, "the character's position")
            : CheckItem.Broken("Own navigation", CheckKind.Structure, "the character's position", "the character's position doesn't look real", "trips may go the wrong way"));

        if (LayoutWorld.Addresses.Instance.Value == 0) return items; // listed with the game functions
        var world = LayoutWorld.Instance();
        var layout = world == null ? null : world->ActiveLayout;
        var territory = Services.ClientState.TerritoryType;
        if (!ZoneReader.Settled(layout))
            items.Add(new CheckItem("Own navigation", CheckKind.Structure, "the zone's layout", CheckState.WhenSeen, "still loading; run it again in a moment"));
        else if (ZoneReader.LayoutKey(layout) != null)
            items.Add(CheckItem.Ok("Own navigation", CheckKind.Structure, $"the zone's layout (zone {territory})"));
        else
            items.Add(CheckItem.Broken("Own navigation", CheckKind.Structure, "the zone's layout",
                $"{ZoneReader.DescribeLayout(layout)}, client territory {territory}", "the map waits until the layout and the client agree"));
        return items;
    }
}
