using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Provenance.Core.Logic.Diagnostics;

namespace Provenance.Core.Game;

/// <summary>
/// What Provenance's own compiled code uses of the game, read from its IL once (for <c>/prov selfcheck</c>), so the
/// list can't fall behind the code: every FFXIVClientStructs function and static address it calls, every game data
/// sheet it opens (by type, or through a row reference), every agent it asks for by id, and every game window it names
/// (an addon name handed to a window helper, or an ECommons AddonMaster it makes). Each comes with the features whose
/// code uses it (<see cref="CodeFeatures"/>).
/// </summary>
internal sealed class CodeScan
{
    /// <summary>Methods whose first argument, a string literal, is a window's name.</summary>
    private static readonly HashSet<string> WindowHelpers = new(StringComparer.Ordinal)
    {
        "Ready", "IsOpen", "Close", "Addon", "Visible", "TryGetAddonByName", "GetAddonByName", "IsAddonReady",
    };

    private static readonly Lazy<CodeScan> Mine = new(() => new CodeScan(typeof(CodeScan).Assembly));

    /// <summary>Provenance's own code, read once.</summary>
    public static CodeScan Provenance => Mine.Value;

    /// <summary>A ClientStructs type and the name of one of its generated addresses (a member function or its static instance).</summary>
    public Dictionary<(Type Owner, string Name), HashSet<string>> Functions { get; } = new();

    /// <summary>ClientStructs types whose static <c>Instance()</c> is called.</summary>
    public Dictionary<Type, HashSet<string>> Instances { get; } = new();

    /// <summary>Sheet row types, and whether the sheet has subrows.</summary>
    public Dictionary<(Type Row, bool Subrows), HashSet<string>> Sheets { get; } = new();

    /// <summary>Agent ids asked of the agent module (<c>GetAgentByInternalId</c>).</summary>
    public Dictionary<int, HashSet<string>> AgentIds { get; } = new();

    public List<(string Window, string Feature)> Windows { get; } = new();

    /// <summary>Methods whose code couldn't be read (left out of the lists).</summary>
    public int Unreadable { get; private set; }

    private static readonly Dictionary<short, OpCode> Codes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(f => (OpCode)f.GetValue(null)!).ToDictionary(o => o.Value);

    private CodeScan(Assembly assembly)
    {
        var clientStructs = typeof(FFXIVClientStructs.FFXIV.Client.Game.ActionManager).Assembly;
        Type[] types;
        try { types = assembly.GetTypes(); }
        catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray()!; }
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        foreach (var type in types)
        {
            var outer = type;
            while (outer.DeclaringType != null) outer = outer.DeclaringType;
            var feature = CodeFeatures.Of(outer.Namespace, outer.Name);
            foreach (var method in type.GetMethods(all).Cast<MethodBase>().Concat(type.GetConstructors(all)))
            {
                try { Read(method, feature, clientStructs); }
                catch (Exception) { Unreadable++; }
            }
        }
    }

    private void Read(MethodBase method, string feature, Assembly clientStructs)
    {
        var il = method.GetMethodBody()?.GetILAsByteArray();
        if (il == null) return;
        var module = method.Module;
        var typeArgs = method.DeclaringType is { IsGenericType: true } dt ? dt.GetGenericArguments() : null;
        var methodArgs = method.IsGenericMethod ? method.GetGenericArguments() : null;
        // The last string literal and integer constant, and how many instructions ago.
        string? text = null;
        var textAge = 99;
        int? number = null;
        var numberAge = 99;
        var i = 0;
        while (i < il.Length)
        {
            var value = il[i] == 0xFE ? (short)(0xFE00 | il[i + 1]) : il[i];
            if (!Codes.TryGetValue(value, out var op)) return;
            i += op.Size;
            textAge++;
            numberAge++;
            switch (op.OperandType)
            {
                case OperandType.InlineString:
                    text = module.ResolveString(BitConverter.ToInt32(il, i));
                    textAge = 0;
                    break;
                case OperandType.ShortInlineI:
                    number = op == OpCodes.Ldc_I4_S ? (sbyte)il[i] : il[i];
                    numberAge = 0;
                    break;
                case OperandType.InlineI:
                    number = BitConverter.ToInt32(il, i);
                    numberAge = 0;
                    break;
                case OperandType.InlineNone when op.Value is >= 0x15 and <= 0x1E:
                    // ldc.i4.m1 … ldc.i4.8
                    number = op.Value - 0x16;
                    numberAge = 0;
                    break;
                case OperandType.InlineField:
                    if (module.ResolveField(BitConverter.ToInt32(il, i), typeArgs, methodArgs) is { DeclaringType: { Name: "Addresses" } addresses } field
                        && addresses.Assembly == clientStructs && addresses.DeclaringType is { } owner)
                        Add(Functions, (owner, field.Name), feature);
                    break;
                case OperandType.InlineMethod:
                    if (module.ResolveMethod(BitConverter.ToInt32(il, i), typeArgs, methodArgs) is { } called)
                        Called(called, op, feature, clientStructs, textAge <= 3 ? text : null, numberAge <= 2 ? number : null);
                    break;
            }
            i += Size(op, il, i);
        }
    }

    private void Called(MethodBase called, OpCode op, string feature, Assembly clientStructs, string? text, int? number)
    {
        var owner = called.DeclaringType;
        if (owner == null) return;
        if (owner.Assembly == clientStructs)
        {
            var name = called.Name.StartsWith("get_", StringComparison.Ordinal) ? called.Name[4..] : called.Name;
            // MemberFunctionPointers.X and Addresses.X belong to the struct around them.
            var structType = owner.Name is "MemberFunctionPointers" or "StaticAddressPointers" && owner.DeclaringType != null ? owner.DeclaringType : owner;
            if (structType.GetNestedType("Addresses", BindingFlags.Public | BindingFlags.NonPublic)?.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static) != null)
                Add(Functions, (structType, name), feature);
            if (called is MethodInfo { IsStatic: true, Name: "Instance" } m && m.GetParameters().Length == 0) Add(Instances, owner, feature);
            if (called.Name == "GetAgentByInternalId" && number is { } id) Add(AgentIds, id, feature);
            return;
        }
        if (called is MethodInfo { IsGenericMethod: true } generic && owner.Name == "IDataManager"
            && called.Name is "GetExcelSheet" or "GetSubrowExcelSheet"
            && generic.GetGenericArguments()[0] is { IsGenericParameter: false, Name: not "RawRow" and not "RawSubrow" } row)
        {
            Add(Sheets, (row, called.Name == "GetSubrowExcelSheet"), feature);
            return;
        }
        if (owner.IsGenericType && owner.Namespace == "Lumina.Excel" && owner.Name is "RowRef`1" or "SubrowRef`1"
            && owner.GetGenericArguments()[0] is { IsGenericParameter: false } referenced)
        {
            Add(Sheets, (referenced, owner.Name == "SubrowRef`1"), feature);
            return;
        }
        if (op == OpCodes.Newobj && owner.DeclaringType is { Name: "AddonMaster" } && owner.Namespace?.StartsWith("ECommons", StringComparison.Ordinal) == true)
        {
            Windows.Add((owner.Name, feature));
            return;
        }
        if (text != null && WindowHelpers.Contains(called.Name) && called.GetParameters() is { Length: > 0 } ps && ps[0].ParameterType == typeof(string)
            && text.Length > 0 && !text.Contains(' '))
            Windows.Add((text, feature));
    }

    private static void Add<TKey>(Dictionary<TKey, HashSet<string>> into, TKey key, string feature) where TKey : notnull
    {
        if (!into.TryGetValue(key, out var features)) into[key] = features = new HashSet<string>(StringComparer.Ordinal);
        features.Add(feature);
    }

    private static int Size(OpCode op, byte[] il, int at) => op.OperandType switch
    {
        OperandType.InlineNone => 0,
        OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
        OperandType.InlineVar => 2,
        OperandType.InlineI8 or OperandType.InlineR => 8,
        OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(il, at),
        _ => 4,
    };

    /// <summary>"Crafting, Gathering": the features, in order.</summary>
    public static string Join(IEnumerable<string> features) => string.Join(", ", features.Distinct().OrderBy(f => f, StringComparer.Ordinal));
}
