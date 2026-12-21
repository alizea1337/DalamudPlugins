using System.Text;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using TableUI.Logic;
using Lumina.Text.ReadOnly;

namespace TableUI;

/// <summary>
/// Diagnostics to learn the layout of a results screen: the shown texts that hold numbers or are the game's own labels,
/// with their node path and screen place. Any other text is logged by its length only, so no name is ever written.
/// Framework thread only.
/// </summary>
internal static unsafe class Probe
{
    private static string Plain(AtkTextNode* node) => new ReadOnlySeStringSpan(node->NodeText.AsSpan()).ExtractText().Trim();

    /// <summary>
    /// "#top/inner=text@x,y" for every visible text with a digit or a label's words, components included. The nodes in
    /// <paramref name="skip"/> (those that show a player's name) are left out with everything in them.
    /// </summary>
    public static string Texts(AtkUnitBase* addon, HashSet<string> labels, uint[]? skip = null, int most = 80)
    {
        var text = new StringBuilder();
        if (addon == null) return "";
        HashSet<nint> seen = [];
        int count = 0;
        var list = addon->UldManager.NodeList;
        for (int n = 0; list != null && n < addon->UldManager.NodeListCount && n < 2000; n++)
            if (list[n] == null || skip == null || Array.IndexOf(skip, list[n]->NodeId) < 0) Visit(list[n], list[n] == null ? "" : list[n]->NodeId.ToString(), 0, labels, seen, text, ref count, most);
        if (count >= most) text.Append($"(cut at {most} texts)");
        return text.ToString();
    }

    private static void Visit(AtkResNode* node, string path, int depth, HashSet<string> labels, HashSet<nint> seen, StringBuilder text, ref int count, int most)
    {
        if (node == null || count >= most || seen.Count >= 3000 || !seen.Add((nint)node)) return;
        if (node->Type == NodeType.Text && Target.Visibility(node) == true)
        {
            var shown = Plain((AtkTextNode*)node);
            if (shown.Length > 0 && (shown.Any(char.IsAsciiDigit) || labels.Contains(new string(shown.Where(char.IsLetter).ToArray()))))
            {
                text.Append($"#{path}={Readout.Safe(shown, labels)}@{node->ScreenX:0},{node->ScreenY:0}; ");
                count++;
            }
        }
        if ((int)node->Type < 1000 || depth >= 4) return;
        var component = ((AtkComponentNode*)node)->Component;
        if (component == null || component->UldManager.NodeList == null) return;
        for (int i = 0; i < Math.Min(512, (int)component->UldManager.NodeListCount); i++)
        {
            var child = component->UldManager.NodeList[i];
            if (child != null) Visit(child, $"{path}/{child->NodeId}", depth + 1, labels, seen, text, ref count, most);
        }
    }

    /// <summary>The addon's values that are numbers ("index:value"), and strings with digits under the same rule as <see cref="Texts"/>.</summary>
    public static string Values(AtkUnitBase* addon, HashSet<string> labels, int most = 96)
    {
        var text = new StringBuilder();
        if (addon == null || addon->AtkValues == null) return "";
        for (int i = 0; i < Math.Min(most, (int)addon->AtkValuesCount); i++)
        {
            var value = addon->AtkValues[i];
            switch (value.Type)
            {
                case AtkValueType.Int: text.Append($"{i}:{value.Int} "); break;
                case AtkValueType.UInt: text.Append($"{i}:{value.UInt}u "); break;
                case AtkValueType.Bool: text.Append($"{i}:{(value.Byte != 0 ? "true" : "false")} "); break;
                case AtkValueType.String or AtkValueType.ManagedString or AtkValueType.ConstString when value.String.Value != null:
                    var shown = new ReadOnlySeStringSpan(value.String.AsSpan()).ExtractText().Trim();
                    if (shown.Any(char.IsAsciiDigit)) text.Append($"{i}:'{Readout.Safe(shown, labels)}' ");
                    break;
            }
        }
        return text.ToString();
    }

    /// <summary>The names of the visible windows whose name starts with <paramref name="prefix"/> (the game's fixed window names).</summary>
    public static string Windows(string prefix)
    {
        var manager = RaptureAtkUnitManager.Instance();
        if (manager == null) return "";
        ref var units = ref manager->AtkUnitManager.AllLoadedUnitsList;
        List<string> names = [];
        for (int i = 0; i < Math.Min(units.Count, units.Entries.Length); i++)
        {
            var addon = units.Entries[i].Value;
            if (addon == null || !addon->IsVisible) continue;
            var name = addon->NameString;
            if (name.StartsWith(prefix, StringComparison.Ordinal)) names.Add(name);
        }
        return string.Join(",", names);
    }
}
