using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace MitReminder.UI;

// The timeline uses a tighter rhythm than the editor. Both use the same selection and role colours.
internal static partial class Kit
{
    internal const int Back = 0x10161E, Surface = 0x161F2B, Raised = 0x202C39, Hover = 0x304355,
        Text = 0xEDF4FA, Muted = 0xB0C2D5, Edge = 0x829CB4, Divider = 0x334657,
        Accent = 0x76E0C8, Selected = 0x1B3B38, Ink = 0x092323, Warning = 0xFFCA85, Danger = 0xFFA496,
        WarningTime = 0x9FCAFF;

    public static float S { get; set; } = 1;
    public static float Space => ImGui.GetContentRegionAvail().X;
    public static float ButtonWidth(string label) =>
        ImGui.CalcTextSize(label).X + 2 * ImGui.GetStyle().FramePadding.X;
    public static void RightAlign(float width) =>
        ImGui.SetCursorScreenPos(ImGui.GetCursorScreenPos() + new Vector2(MathF.Max(0, Space - width), 0));
    public static float LabelWidth(ReadOnlySpan<string> labels)
    {
        float width = 0;
        foreach (var label in labels)
            width = Math.Max(width, ImGui.CalcTextSize(label).X);
        return MathF.Ceiling(width) + 10 * S;
    }

    public static void FieldLabel(string name, float width, int colour)
    {
        var start = ImGui.GetCursorScreenPos();
        bool stack = Space < width + 98 * S;
        if (!stack)
            ImGui.AlignTextToFramePadding();
        Label(name, colour);
        if (stack)
            return;
        ImGui.SameLine();
        ImGui.SetCursorScreenPos(start + new Vector2(width, 0));
    }
    public static string Quantity(int count, string noun) => $"{count} {noun}" + (count == 1 ? "" : "s");
    public static unsafe string Dash => ImGui.GetFont().FindGlyphNoFallback('—') == null ? "-" : "—";
    public static unsafe string Ellipsis => ImGui.GetFont().FindGlyphNoFallback('…') == null ? "..." : "…";
    public static Vector4 Colour(int rgb, float alpha = 1) =>
        new((rgb >> 16 & 255) / 255f, (rgb >> 8 & 255) / 255f, (rgb & 255) / 255f, alpha);
    public static uint U(int rgb, float alpha = 1) => ImGui.ColorConvertFloat4ToU32(Colour(rgb, alpha));
    public static int Role(string slot) => slot[0] switch
    {
        'H' => 0x86E1BB, 'M' when slot != "MT" => 0xFFAB98, 'R' => 0xCDB4FF, _ => 0x93BFFF
    };

    private static readonly (ImGuiCol Key, int Value)[] Colours =
    [
        (ImGuiCol.WindowBg, Back), (ImGuiCol.ChildBg, Back), (ImGuiCol.PopupBg, Surface),
        (ImGuiCol.Text, Text), (ImGuiCol.TextDisabled, Muted), (ImGuiCol.Border, Edge),
        (ImGuiCol.FrameBg, Raised), (ImGuiCol.FrameBgActive, Hover), (ImGuiCol.FrameBgHovered, Hover),
        (ImGuiCol.Button, Raised), (ImGuiCol.ButtonHovered, Hover), (ImGuiCol.ButtonActive, Selected),
        (ImGuiCol.Separator, Divider), (ImGuiCol.CheckMark, Accent), (ImGuiCol.SliderGrab, Accent),
        (ImGuiCol.Header, Selected), (ImGuiCol.HeaderHovered, Hover), (ImGuiCol.HeaderActive, Selected),
        (ImGuiCol.ScrollbarBg, Back), (ImGuiCol.ScrollbarGrab, Edge), (ImGuiCol.ScrollbarGrabHovered, Muted),
        (ImGuiCol.TableHeaderBg, Surface), (ImGuiCol.TableBorderLight, Divider), (ImGuiCol.TableBorderStrong, Edge),
        (ImGuiCol.TitleBg, Surface), (ImGuiCol.TitleBgActive, Surface),
        (ImGuiCol.Tab, Surface), (ImGuiCol.TabHovered, Hover), (ImGuiCol.TabActive, Selected),
        (ImGuiCol.TabUnfocused, Surface), (ImGuiCol.TabUnfocusedActive, Selected)
    ];

    public static void BeginStyle(float scale)
    {
        S = MathF.Max(scale, ImGui.GetFontSize() / 17);
        foreach (var (key, value) in Colours)
            ImGui.PushStyleColor(key, Colour(value));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(14, 12) * S);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(8, 6) * S);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(8, 8) * S);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 11 * S);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 8 * S);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 8 * S);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1 * S);
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, 12 * S);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 12 * S);
    }

    public static void EndStyle()
    {
        ImGui.PopStyleVar(9);
        ImGui.PopStyleColor(Colours.Length);
    }

    public static void Label(string text, int colour = Text, bool wrap = false)
    {
        if (wrap)
            ImGui.PushTextWrapPos(0);
        ImGui.PushStyleColor(ImGuiCol.Text, Colour(colour));
        ImGui.TextUnformatted(text);
        ImGui.PopStyleColor();
        if (wrap)
            ImGui.PopTextWrapPos();
    }

    public static void Hint(string? text, bool onFocus = false)
    {
        if (text != null && (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled) ||
            onFocus && ImGui.IsItemFocused() && ImGui.GetIO().NavVisible))
        {
            ImGui.BeginTooltip();
            ImGui.PushTextWrapPos(360 * S);
            ImGui.TextUnformatted(text);
            ImGui.PopTextWrapPos();
            ImGui.EndTooltip();
        }
    }

    public static void Title(string text, int colour = Text)
    {
        var size = ImGui.GetFontSize() * 1.24f;
        var pos = ImGui.GetCursorScreenPos();
        ImGui.GetWindowDrawList().AddText(ImGui.GetFont(), size, pos, U(colour), text);
        ImGui.Dummy(new Vector2(ImGui.CalcTextSize(text).X * 1.24f, size));
    }

    public static void Brand(bool compact = false)
    {
        var start = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        ReadOnlySpan<Vector2> shield = [new(14, 1), new(26, 6), new(25, 16), new(21, 23), new(14, 29),
            new(7, 23), new(3, 16), new(2, 6), new(14, 1)];
        ReadOnlySpan<Vector2> beat = [new(1, 15), new(9, 15), new(12, 9), new(16, 20), new(19, 14), new(27, 14)];
        Line(shield);
        Line(beat);
        void Line(ReadOnlySpan<Vector2> points)
        {
            for (int i = 1; i < points.Length; i++)
                dl.AddLine(start + points[i - 1] * S, start + points[i] * S, U(Accent), 1.8f * S);
        }
        ImGui.Dummy(new Vector2(28, 30) * S);
        if (compact)
            return;
        ImGui.SameLine();
        var p = ImGui.GetCursorScreenPos();
        float font = ImGui.GetFontSize();
        float factor = 1.18f;
        p.Y = start.Y + (30 * S - font * factor) / 2;
        dl.AddText(ImGui.GetFont(), font * factor, p, U(Text), "Mit");
        p.X += ImGui.CalcTextSize("Mit").X * factor;
        dl.AddText(ImGui.GetFont(), font * factor, p, U(Accent), "Reminder");
        ImGui.Dummy(new Vector2(ImGui.CalcTextSize("MitReminder").X * factor + 5 * S, 30 * S));
    }

    public static bool Button(string label, bool primary = false, float width = 0, bool enabled = true)
    {
        if (primary)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Colour(Ink));
            ImGui.PushStyleColor(ImGuiCol.Button, Colour(Accent));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Colour(0x9FEFD9));
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, Colour(0x62C2AB));
        }
        ImGui.BeginDisabled(!enabled);
        bool clicked = ImGui.Button(label, new Vector2(width, 0));
        ImGui.EndDisabled();
        if (primary)
            ImGui.PopStyleColor(4);
        return clicked;
    }

    public static bool DeleteButton(string label, bool enabled = true)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, Colour(Danger));
        bool clicked = Button(label, enabled: enabled);
        ImGui.PopStyleColor();
        return clicked;
    }

    public static bool Choice(string id, string current, IEnumerable<string> values, out string value, float width = -1)
    {
        value = current;
        ImGui.SetNextItemWidth(width);
        if (!ImGui.BeginCombo("##" + id, current))
            return false;
        int n = 0;
        foreach (var v in values)
        {
            ImGui.PushID(n++);
            if (ImGui.Selectable(v.Replace("##", "# #"), v == current))
                value = v;
            if (v == current)
                ImGui.SetItemDefaultFocus();
            ImGui.PopID();
        }
        ImGui.EndCombo();
        return value != current;
    }
}
