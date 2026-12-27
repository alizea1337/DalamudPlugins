using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace MitReminder.UI;

internal static partial class Kit
{
    // An omitted label leaves a context-dependent option out of the track.
    public static bool Segmented<T>(string id, ref T choice,
        params ReadOnlySpan<(T Value, string? Label, string Hint)> options) where T : struct, Enum
    {
        float height = ImGui.GetFrameHeight();
        float Width(string label) => ImGui.CalcTextSize(label).X + 27 * S;
        float width = 0;
        foreach (var option in options)
            if (option.Label != null)
                width += Width(option.Label);

        var dl = ImGui.GetWindowDrawList();
        var origin = ImGui.GetCursorScreenPos();
        var end = origin + new Vector2(width, height);
        dl.AddRectFilled(origin, end, U(Raised), height / 2);
        ImGui.PushID(id);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 0);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, height / 2);
        ImGui.PushStyleColor(ImGuiCol.Button, Vector4.Zero);
        var active = choice;
        bool clicked = false, first = true;
        foreach (var (value, label, hint) in options)
        {
            if (label == null)
                continue;
            if (!first)
                ImGui.SameLine(0, 0);
            first = false;
            if (Button("##" + label, width: Width(label)))
            {
                choice = value;
                clicked = true;
            }
            var a = ImGui.GetItemRectMin();
            var b = ImGui.GetItemRectMax();
            bool selected = EqualityComparer<T>.Default.Equals(value, active);
            if (selected)
            {
                var inset = new Vector2(2 * S);
                dl.AddRectFilled(a + inset, b - inset, U(Accent), height / 2);
                var p = a + new Vector2(8 * S, height / 2);
                var tick = p + new Vector2(3, 3) * S;
                dl.AddLine(p, tick, U(Ink), 1.8f * S);
                dl.AddLine(tick, p + new Vector2(9, -3) * S, U(Ink), 1.8f * S);
            }
            var offset = new Vector2((selected ? 20 : 13.5f) * S, (height - ImGui.GetTextLineHeight()) / 2);
            dl.AddText(a + offset, U(selected ? Ink : Text), label);
            Hint(hint);
        }
        ImGui.PopStyleColor();
        ImGui.PopStyleVar(2);
        ImGui.PopID();
        dl.AddRect(origin, end, U(Edge), height / 2, ImDrawFlags.None, S);
        return clicked;
    }

    public static (bool Confirmed, int Move, bool Edited) SearchField(
        string id, string hint, ref string query, ref bool focus)
    {
        ImGui.PushID(id);
        if (focus)
            ImGui.SetKeyboardFocusHere();
        focus = false;
        bool canClear = query.Length > 0;
        float size = ImGui.GetFrameHeight();
        ImGui.SetNextItemWidth(canClear ? -size - ImGui.GetStyle().ItemSpacing.X : -1);
        // Keep Up/Down in the search field even with ImGui keyboard navigation enabled.
        int move = 0;
        bool confirm = ImGui.InputTextWithHint("##search", hint, ref query, 96,
            ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.CallbackHistory,
            static (ref ImGuiInputTextCallbackData data, ref int direction) =>
            {
                direction = data.EventKey == ImGuiKey.DownArrow ? 1 : -1;
                return 0;
            }, ref move);
        bool edited = ImGui.IsItemEdited();
        if (canClear)
        {
            ImGui.SameLine();
            if (Button("×##clear", width: size))
            {
                query = "";
                focus = edited = true;
            }
            Hint("Clear search");
        }
        ImGui.PopID();
        return (confirm, move, edited);
    }
}
