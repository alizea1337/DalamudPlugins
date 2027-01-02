using System.Numerics;
using Dalamud.Bindings.ImGui;
using MitReminder.Logic;
using static MitReminder.UI.Kit;

namespace MitReminder.UI;

internal sealed class Overlay(ActionArt art)
{
    private static readonly string LongestCue = Popup.Cue(ReminderQueue.MaxLeadMs);
    private long pressAt;
    public Skill? Preview { get; private set; }
    public bool Moving { get; private set; }
    public int DrawnButtons { get; private set; }

    public void Play(Skill skill, Display settings, bool moving)
    {
        Preview = skill;
        Moving = moving;
        pressAt = Environment.TickCount64 + settings.LeadMs;
    }

    public void Stop()
    {
        Preview = null;
        Moving = false;
    }

    public Display Draw(Display settings, Notice? notice, ReadOnlySpan<Rect> icons)
    {
        DrawnButtons = 0;
        if (Preview != null && !Moving && Environment.TickCount64 >= pressAt + 1000)
            Stop();
        var skill = Preview ?? notice?.Skill;
        if (skill == null)
            return settings;
        int ms = Preview == null ? notice!.Value.RemainingMs :
            Moving ? 2000 : (int)Math.Max(0, pressAt - Environment.TickCount64);
        var viewport = ImGui.GetMainViewport();
        var dl = ImGui.GetForegroundDrawList();
        if (!Moving)
        {
            foreach (var rect in icons)
            {
                if (!rect.Inside(viewport.Size))
                    continue;
                DrawnButtons++;
                var a = rect.Min + viewport.Pos;
                var b = rect.Max + viewport.Pos;
                if (settings.Frame)
                    Frame(dl, a, b);
                if (settings.ButtonTime)
                {
                    string value = ms <= 0 ? "Now" : $"{(ms + 999) / 1000}";
                    var text = ImGui.CalcTextSize(value);
                    var pos = new Vector2((a.X + b.X - text.X) * 0.5f, a.Y);
                    var padding = new Vector2(3, 1) * S;
                    dl.AddRectFilled(pos - padding, pos + text + padding, U(Back), 3 * S);
                    dl.AddText(pos, U(Warning), value);
                }
            }
        }

        if (!settings.Popup && !Moving)
            return settings;
        var prefix = Preview != null ? "Preview · " : "";
        var cue = prefix + Popup.Cue(ms);
        float font = ImGui.GetFontSize(), nameSize = font * 1.15f;
        // Reserve the full lead time so the notice stays put as the seconds change.
        float textWidth = Math.Max(ImGui.CalcTextSize(skill.Name).X * 1.15f,
            ImGui.CalcTextSize(prefix + LongestCue).X);
        float block = nameSize + 5 * S + font;
        var size = Vector2.Min(viewport.Size,
            new Vector2(textWidth + 76 * S, Math.Max(60 * S, block + 18 * S)));
        var origin = viewport.Pos + Popup.Position(settings, viewport.Size, size);
        dl.AddRectFilled(origin, origin + size, U(Back, .98f), 9 * S);
        dl.AddRect(origin, origin + size, U(Accent), 9 * S,
            ImDrawFlags.None, 1.5f * S);
        art.Draw(dl, skill, origin + new Vector2(10 * S, (size.Y - 40 * S) / 2), 40 * S);

        var line = origin + new Vector2(62 * S, (size.Y - block) / 2);
        dl.AddText(ImGui.GetFont(), nameSize, line, U(Text), skill.Name);
        line.Y += nameSize + 5 * S;
        bool now = ms <= 0;
        if (now)
        {
            var pad = new Vector2(6, 1) * S;
            dl.AddRectFilled(line - pad, line + ImGui.CalcTextSize(cue) + pad,
                U(Accent), 4 * S);
        }
        dl.AddText(line, U(now ? Ink : Accent), cue);

        // A live notice uses only the draw list. This input area exists exclusively in the positioning preview.
        if (Moving)
        {
            ImGui.SetNextWindowPos(origin);
            ImGui.SetNextWindowSize(size);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
            if (ImGui.Begin("##MitReminderPosition", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove |
                ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoBackground))
            {
                ImGui.InvisibleButton("##move", size);
                var delta = ImGui.IsItemActive() ? ImGui.GetIO().MouseDelta : Vector2.Zero;
                if (ImGui.IsWindowFocused())
                {
                    if (ImGui.IsKeyPressed(ImGuiKey.LeftArrow)) delta.X--;
                    if (ImGui.IsKeyPressed(ImGuiKey.RightArrow)) delta.X++;
                    if (ImGui.IsKeyPressed(ImGuiKey.UpArrow)) delta.Y--;
                    if (ImGui.IsKeyPressed(ImGuiKey.DownArrow)) delta.Y++;
                    if (ImGui.IsKeyPressed(ImGuiKey.Escape)) Stop();
                }
                if (delta != Vector2.Zero)
                    settings = Popup.Move(settings, viewport.Size, size, delta);
            }
            ImGui.End();
            ImGui.PopStyleVar();
        }
        return settings;
    }

    public static void Frame(ImDrawListPtr dl, Vector2 a, Vector2 b)
    {
        float length = MathF.Min(b.X - a.X, b.Y - a.Y) * 0.32f;
        for (int i = 0; i < 4; i++)
        {
            bool left = i < 2;
            bool top = i % 2 == 0;
            Vector2 start = new(left ? a.X : b.X, top ? a.Y : b.Y);
            var x = start + new Vector2(left ? length : -length, 0);
            var y = start + new Vector2(0, top ? length : -length);
            var width = Math.Clamp(length * 0.23f, 1.5f, 5);
            dl.AddLine(start, x, U(Back), width + 3);
            dl.AddLine(start, y, U(Back), width + 3);
            dl.AddLine(start, x, U(0xFFD478), width);
            dl.AddLine(start, y, U(0xFFD478), width);
        }
    }
}
