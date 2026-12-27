using System.Numerics;
using Dalamud.Bindings.ImGui;
using MitReminder.Logic;
using static MitReminder.UI.Kit;

namespace MitReminder.UI;

internal sealed partial class Window
{
    private const int SlotsStart = 4;
    private bool follow = true;
    private Position? LivePosition => combat && raid.WatchTimeline && saved == raid.ProfileId &&
        !editor.Dirty && raid.Position is { } pos && raid.Data?.UsesOrigin(Plan, pos.Phase) == true ? pos : null;

    private void TimelineTable()
    {
        bool compact = Space < 695 * S;
        var live = LivePosition;
        Title(live is { } time ? time.Phase + "  " + EventRow.FormatTime(time.TimeMs) : "Timeline");
        ImGui.SameLine();
        if (live != null)
        {
            ImGui.Checkbox("Follow", ref follow);
            Hint("Keep the next visible event in view. Scroll to pause following.");
            ImGui.SameLine();
        }
        else if (combat && raid.WatchTimeline)
        {
            Label(raid.LastSignal == null ? "Waiting" : "Paused", Warning);
            ImGui.SameLine();
        }
        else if (!compact)
        {
            Label(Quantity(editor.Rows.Length, "event"), Muted);
            ImGui.SameLine();
        }
        float searchWidth = Math.Clamp(Space - 158 * S, 65 * S, 250 * S);
        RightAlign(158 * S + searchWidth);
        ImGui.SetNextItemWidth(searchWidth);
        ImGui.InputTextWithHint("##find", "Find event or skill", ref search, 120);
        ImGui.SameLine();
        ImGui.PushStyleColor(ImGuiCol.Button, Colour(mine ? Selected : Raised));
        ImGui.PushStyleColor(ImGuiCol.Border, Colour(mine ? Accent : Edge));
        if (Button(mine ? "All" : "Mine", width: 59 * S))
            mine = !mine;
        ImGui.PopStyleColor(2);
        Hint(mine ? "Show all positions." : "Filter by " + Slot + ". Counts still include the group.");
        ImGui.SameLine();
        if (Button("+ Event", width: MathF.Max(68 * S, Space)))
            Navigate(NewEvent);

        var flags = ImGuiTableFlags.ScrollX | ImGuiTableFlags.ScrollY | ImGuiTableFlags.BordersInnerH |
            ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.NoPadOuterX | ImGuiTableFlags.NoSavedSettings;
        float font = ImGui.GetFontSize();
        float roleWidth = MathF.Max(26 * S, ImGui.CalcTextSize("MT").X + 9 * S);
        float timeWidth = ImGui.CalcTextSize("00:00.0").X + 31 * S;
        float typeWidth = ImGui.CalcTextSize("AoE · Spread").X + 10 * S;
        float countWidth = ImGui.CalcTextSize("Uses").X + 10 * S;
        float columns = timeWidth + typeWidth + countWidth;
        float inner = Math.Max(Space - 13 * S, columns + 8 * roleWidth + 104 * S);
        roleWidth = Math.Clamp((inner - columns) * 0.071f, roleWidth, MathF.Max(roleWidth, 47 * S));
        float eventWidth = inner - columns - 8 * roleWidth;
        ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(3, 4) * S);
        int columnCount = SlotsStart + Visit.Slots.Length;
        bool table = ImGui.BeginTable("##timeline", columnCount, flags, new Vector2(0, -1), inner);
        try
        {
            if (!table)
                return;
            void Column(string name, float width) => ImGui.TableSetupColumn(name, ImGuiTableColumnFlags.WidthFixed, width - 6 * S);
            Column("Time", timeWidth);
            Column("Event", eventWidth);
            Column("Type", typeWidth);
            Column("Uses", countWidth);
            foreach (var slot in Visit.Slots)
                Column(slot, roleWidth);
            ImGui.TableSetupScrollFreeze(2, 1);
            ImGui.TableNextRow(ImGuiTableRowFlags.Headers, font + 13 * S);
            for (int c = 0; c < columnCount; c++)
            {
                ImGui.TableSetColumnIndex(c);
                if (c < SlotsStart)
                    Label(c switch { 0 => "Time", 1 => "Event", 2 => "Type", _ => "Uses" }, Muted);
                else
                {
                    var slot = Visit.Slots[c - SlotsStart];
                    if (slot == Slot)
                        ImGui.TableSetBgColor(ImGuiTableBgTarget.CellBg, U(Selected));
                    ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Math.Max(0, (Space - ImGui.CalcTextSize(slot).X) / 2));
                    Label(slot, slot == Slot ? Accent : Role(slot));
                }
            }

            if (live != null && ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem) &&
                (ImGui.GetIO().MouseWheel != 0 || ImGui.IsMouseDragging(ImGuiMouseButton.Left)))
                follow = false;
            var upcoming = live is { } now ? editor.Upcoming(now, search, mine ? Slot : null) : null;
            string? last = null;
            var reveal = pane == Pane.Review && live == null ? editor.Selected : null;
            foreach (var row in editor.Filter(search, mine ? Slot : null, reveal))
            {
                if (row.Hit.Phase != last)
                {
                    last = row.Hit.Phase;
                    if (Plan.PhaseStarts?.Count > 1 || last != "P1")
                    {
                        ImGui.TableNextRow();
                        ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, U(Surface));
                        ImGui.TableSetColumnIndex(0);
                        Label(last, Accent);
                        ImGui.TableSetColumnIndex(1);
                        Label("Phase " + last[1..], Muted);
                        Hint(Plan.PhaseStarts?.GetValueOrDefault(last) ?? "Confirmed pull");
                    }
                }
                ImGui.TableNextRow(ImGuiTableRowFlags.None, MathF.Max(font + 15 * S, 33 * S));
                ImGui.TableSetColumnIndex(0);
                if ((follow && row == upcoming) || (pane == Pane.Review && jumpToReview && row == editor.Selected && live == null))
                    ImGui.SetScrollFromPosY(ImGui.GetCursorPosY() - ImGui.GetScrollY(), .28f);
                if (!ImGui.IsRectVisible(new Vector2(1, font + 12 * S)))
                    continue;
                DrawRow(row, upcoming != null && row.Hit.Phase == upcoming.Hit.Phase &&
                    row.Hit.AtMs == upcoming.Hit.AtMs);
            }
            jumpToReview = false;
            if (last == null)
            {
                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(1);
                Label("No matches", Muted);
                Hint("Clear the search or turn off Mine.");
            }
        }
        finally
        {
            if (table) ImGui.EndTable();
            ImGui.PopStyleVar();
        }
    }

    private void DrawRow(EventRow row, bool next)
    {
        bool selected = row == editor.Selected;
        if (next)
            ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, U(Accent, .12f));
        else if (selected)
            ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, U(Selected));
        ImGui.PushID(row.Hit.Id);
        bool pickedTime = Cell("time", row.Time, next || selected ? Accent : Muted);
        var a = ImGui.GetItemRectMin();
        var b = ImGui.GetItemRectMax();
        var dl = ImGui.GetWindowDrawList();
        float tick = b.X - 10 * S;
        dl.AddLine(new(tick, a.Y), new(tick, b.Y), U(Edge, .55f), S);
        var center = new Vector2(tick, (a.Y + b.Y) * .5f);
        if (next)
            dl.AddTriangleFilled(center + new Vector2(-4, -5) * S, center + new Vector2(5, 0) * S,
                center + new Vector2(-4, 5) * S, U(Accent));
        else
            dl.AddCircleFilled(center, (selected ? 4 : 3) * S, U(selected ? Accent : Edge));
        if (selected)
            dl.AddRectFilled(new(a.X + 3 * S, a.Y), new(a.X + 6 * S, b.Y), U(Accent));
        var picked = pickedTime;
        if (ImGui.TableSetColumnIndex(1))
            picked |= EventCell(row, selected);
        picked |= NextCell(2, row.Type, row.Type.Contains("TB") ? Danger : Text);
        if (ImGui.TableSetColumnIndex(3))
        {
            bool review = row.Pending > 0 || row.Notes > 0;
            string mark = row.Pending > 0 ? "?" : row.Notes > 0 ? "i" : "";
            string count = row.Count > 0 ? $"[{row.Count}]{mark}" : review ? mark : "·";
            if (Cell("3", count, row.Pending > 0 ? Warning : row.Notes > 0 ? Accent : Muted))
            {
                if (review)
                    OpenReview(row, row.Pending == 0);
                else
                    picked = true;
            }
            if (review)
                Hint(row.Pending > 0 ? "Review proposed uses for this event"
                    : "Read notes for this event");
        }
        if (picked)
            FocusRow(row, null);

        for (int i = 0; i < Visit.Slots.Length; i++)
        {
            if (!ImGui.TableSetColumnIndex(SlotsStart + i))
                continue;
            var slot = Visit.Slots[i];
            if (slot == Slot && !selected)
                ImGui.TableSetBgColor(ImGuiTableBgTarget.CellBg, U(Accent, 0.055f));
            var uses = row.ForSlot(slot);
            int active = 0;
            foreach (var u in uses)
                if (editor.Checks[u].Active) active++;
            bool linked = row.Covered.Contains(slot);
            var text = active > 1 ? $"×{active}" : active == 1 ? slot : uses.Length > 0 ? "!" : linked ? "+" : "·";
            bool current = selected && (pane == Pane.Review ? reviewUse.Slot : editor.SelectedUse?.Slot) == slot && uses.Length > 0;
            int colour = active > 0 || linked ? Role(slot) : uses.Length > 0 ? Warning : Edge;
            if (Cell(slot, text, colour, active > 0, current))
                FocusRow(row, slot);
            if (uses.Length > 0 && ImGui.IsItemHovered())
                Hint(string.Join("\n", uses.Select(u => slot + " · " + Plan.Uses[u].Action +
                    (editor.Checks[u].Problem is { } problem ? " · " + problem : Plan.Uses[u].Enabled == false ? " · Off" : ""))));
            else if (linked)
                Hint("Already covered by an earlier use from " + slot);
        }
        ImGui.PopID();
    }

    private static bool EventCell(EventRow row, bool selected)
    {
        var p = ImGui.GetCursorScreenPos();
        var size = new Vector2(Math.Max(1, Space), ImGui.GetFontSize() + 8 * S);
        bool clicked = ImGui.Selectable("##event", false, ImGuiSelectableFlags.None, size);
        var dl = ImGui.GetWindowDrawList();
        var name = row.Name;
        float gap = row.Icon == DamageIcon.None ? 0 : 5 * S;
        float limit = Math.Max(1, size.X - DamageMarks.Width(row.Icon) - gap);
        float width = ImGui.CalcTextSize(name).X;
        bool clipped = width > limit;
        if (clipped)
        {
            int count = Math.Min(name.Length, Math.Max(1, (int)(name.Length * limit / width)));
            do
            {
                name = Short(row.Name, count--);
                width = ImGui.CalcTextSize(name).X;
            } while (width > limit && count > 0);
        }
        dl.PushClipRect(p, p + size, true);
        dl.AddText(p + new Vector2(0, 4 * S), U(row.Count > 0 || selected ? Text : Muted), name);
        if (row.Icon != DamageIcon.None)
            DamageMarks.Draw(dl, p + new Vector2(Math.Min(width, limit) + gap, (size.Y - 14 * S) / 2), row.Icon);
        dl.PopClipRect();
        if (ImGui.IsItemHovered())
        {
            if (row.Icon != DamageIcon.None)
                Hint(row.Name + " · " + row.Damage + " damage");
            else if (clipped)
                Hint(row.Name);
        }
        return clicked;
    }

    private static bool NextCell(int i, string text, int colour) =>
        ImGui.TableSetColumnIndex(i) && Cell(i.ToString(), text, colour);

    private static bool Cell(string key, string text, int colour, bool chip = false, bool selected = false)
    {
        var p = ImGui.GetCursorScreenPos();
        var size = new Vector2(Math.Max(1, Space), ImGui.GetFontSize() + 8 * S);
        bool clicked = ImGui.Selectable("##" + key, false, ImGuiSelectableFlags.None, size);
        var dl = ImGui.GetWindowDrawList();
        if (chip || selected)
        {
            dl.AddRectFilled(p, p + size, selected ? U(Accent) : U(colour, 0.14f), 5 * S);
            dl.AddRect(p, p + size, U(selected ? Accent : colour, 0.75f), 5 * S);
        }
        var measured = ImGui.CalcTextSize(text);
        float offset = chip || key.Length == 2 || key == "3" ? Math.Max(0, (size.X - measured.X) / 2) :
            key == "time" ? 6 * S : 0;
        dl.PushClipRect(p, p + size, true);
        if (text == "—")
        {
            float mid = MathF.Floor(p.Y + size.Y / 2);
            dl.AddLine(new(p.X, mid), new(p.X + 13 * S, mid), U(Muted), S);
        }
        else
            dl.AddText(p + new Vector2(offset, 4 * S), U(selected ? Ink : colour), text);
        dl.PopClipRect();
        if (measured.X > size.X)
            Hint(text);
        return clicked;
    }

    private void FocusRow(EventRow row, string? slot) => Navigate(() =>
    {
        pane = Pane.Assignment;
        Report("");
        editor.Select(row.Hit.Id, slot);
        ResetForms();
        if (slot != null && editor.UseIndex < 0)
            NewUse(slot);
    });
}
