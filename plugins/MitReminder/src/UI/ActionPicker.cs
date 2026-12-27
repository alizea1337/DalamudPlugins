using System.Numerics;
using Dalamud.Bindings.ImGui;
using MitReminder.Logic;
using static MitReminder.UI.Kit;

namespace MitReminder.UI;

internal sealed partial class Window
{
    private enum ActionScope { Player, Position, All }
    private ActionScope actionScope;
    private string actionQuery = "";
    private ActionFilter? lastFilter;
    private Skill[] results = [];
    private int focusedAction;
    private bool focusActionSearch;

    private Assignment ActionPicker(Assignment item)
    {
        var current = Actions.Find(item.Action, Level);
        var origin = ImGui.GetCursorScreenPos();
        float height = ImGui.GetFrameHeight();
        ImGui.SetNextItemWidth(-1);
        float width = ImGui.CalcItemWidth();
        float popupWidth = Math.Min(ImGui.GetMainViewport().WorkSize.X - 12 * S, Math.Max(width, 344 * S));
        ImGui.SetNextWindowSizeConstraints(new Vector2(popupWidth, 0), new Vector2(popupWidth, 400 * S));
        Skill? picked = null;
        if (ImGui.BeginCombo("##action", "", ImGuiComboFlags.HeightLarge))
        {
            try { picked = ActionMenu(item, current); }
            finally { ImGui.EndCombo(); }
        }

        if (picked != null && current?.Id != picked.Id)
        {
            current = picked;
            item = item with { Action = picked.Name, Target = null };
        }

        var dl = ImGui.GetWindowDrawList();
        string label = item.Action.Length == 0 ? "Choose action" : item.Action;
        var start = origin + new Vector2(5 * S, 0);
        float iconSize = height - 6 * S;
        if (item.Action.Length != 0)
        {
            art.Draw(dl, current, start + new Vector2(0, 3 * S), iconSize);
            start.X += iconSize + 6 * S;
        }
        float room = origin.X + width - height - 4 * S - start.X;
        var shown = FitAction(label, room);
        dl.AddText(start + new Vector2(0, (height - ImGui.GetTextLineHeight()) / 2),
            U(item.Action.Length == 0 ? Muted : Text), shown);
        Hint(item.Action.Length == 0 ? "Search by action name or initials." : label);
        return item;
    }

    private static string FitAction(string name, float width)
    {
        if (ImGui.CalcTextSize(name).X <= width)
            return name;
        for (int n = Math.Min(40, name.Length - 1); n > 0; n--)
        {
            var text = Short(name, n);
            if (ImGui.CalcTextSize(text).X <= width)
                return text;
        }
        return "";
    }

    private Skill? ActionMenu(Assignment item, Skill? current)
    {
        bool opened = ImGui.IsWindowAppearing();
        if (opened)
        {
            actionQuery = "";
            actionScope = ActionScope.Player;
        }
        var planned = Plan.Jobs?.GetValueOrDefault(item.Slot);
        var preview = item.Slot == Slot && !InDuty && previewJob != "Plan" ? previewJob : null;
        int sync = Encounter.Find(Plan.Fight)!.Level;
        var player = ActionFilter.ForPlayer(playerJob, playerLevel, sync, preview ?? planned);
        var position = new ActionFilter(planned, sync);
        bool hasPlayer = playerLevel > 0 && player.Job != null && player.Job == playerJob;
        bool showPosition = planned != null && position != player;
        if (player.Job == null || actionScope == ActionScope.Position && !showPosition)
            actionScope = ActionScope.Player;
        bool changed = false;

        void Scope(string label, ActionScope scope, string hint)
        {
            bool active = actionScope == scope;
            ImGui.PushStyleColor(ImGuiCol.Button, Colour(active ? Selected : Raised));
            ImGui.PushStyleColor(ImGuiCol.Border, Colour(active ? Accent : Edge));
            ImGui.PushStyleColor(ImGuiCol.Text, Colour(active ? Accent : Text));
            if (Button(label))
            {
                actionScope = scope;
                changed = true;
            }
            ImGui.PopStyleColor(3);
            Hint(hint);
            ImGui.SameLine();
        }

        if (hasPlayer)
            Scope("My job · " + playerJob, ActionScope.Player, "Actions for the job you are playing." +
                (planned != null && planned != playerJob ? $" The plan lists {planned} on {item.Slot}." : ""));
        else if (player.Job != null)
            Scope((preview != null ? "Preview" : item.Slot) + " · " + player.Job, ActionScope.Player,
                $"Actions for {item.Slot} as {player.Job} at the encounter level.");
        if (showPosition)
            Scope(item.Slot + " · " + planned, ActionScope.Position,
                $"Planned actions for {item.Slot} as {planned} at the encounter level.");
        if (player.Job != null)
            Scope("All jobs", ActionScope.All, "Browse all jobs at the encounter level for this edit.");

        var filter = actionScope switch
        {
            ActionScope.Position => position,
            ActionScope.All => new ActionFilter(null, sync),
            _ => player
        };
        ImGui.AlignTextToFramePadding();
        Label((filter.Job == null && !hasPlayer ? "All jobs · " : "") + $"Lv. {filter.Level}", Muted);

        var iconPos = ImGui.GetCursorScreenPos();
        float iconSize = ImGui.GetFrameHeight();
        ImGui.Dummy(new Vector2(iconSize));
        ImGui.SameLine();
        if (opened || changed || focusActionSearch)
            ImGui.SetKeyboardFocusHere();
        focusActionSearch = false;
        bool canClear = actionQuery.Length > 0;
        ImGui.SetNextItemWidth(canClear ? -iconSize - ImGui.GetStyle().ItemSpacing.X : -1);
        // Keep Up/Down in the search field even with ImGui keyboard navigation enabled.
        int move = 0;
        bool confirm = ImGui.InputTextWithHint("##actionSearch", "Find action or initials", ref actionQuery, 96,
            ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.CallbackHistory,
            static (ref ImGuiInputTextCallbackData data, ref int direction) =>
            {
                direction = data.EventKey == ImGuiKey.DownArrow ? 1 : -1;
                return 0;
            }, ref move);
        bool scroll = opened || changed || ImGui.IsItemEdited() || filter != lastFilter;
        if (canClear)
        {
            ImGui.SameLine();
            if (Button("×##clearAction", width: iconSize))
            {
                actionQuery = "";
                focusActionSearch = scroll = true;
            }
            Hint("Clear search");
        }
        if (scroll)
        {
            results = filter.Search(actionQuery);
            focusedAction = opened ? Math.Max(0, Array.FindIndex(results, s => s.Id == current?.Id)) : 0;
            lastFilter = filter;
        }
        if (ImGui.IsKeyPressed(ImGuiKey.Escape))
        {
            ImGui.CloseCurrentPopup();
            return null;
        }
        if (results.Length > 0 && move != 0)
        {
            focusedAction = Math.Clamp(focusedAction + move, 0, results.Length - 1);
            scroll = true;
        }
        var active = results.Length == 0 ? null : results[focusedAction];
        art.Draw(ImGui.GetWindowDrawList(), active, iconPos, iconSize);
        if (results.Length == 0)
        {
            focusActionSearch |= confirm;
            Label(filter.Job == null ? "No matching actions." : $"No matching {filter.Job} actions at level {filter.Level}.", Muted, true);
            return null;
        }

        Skill? pick = confirm ? active : null;
        float rowHeight = 34 * S;
        float listHeight = Math.Min(Math.Min(results.Length, 7) * rowHeight + 4 * S,
            Math.Max(rowHeight, ImGui.GetMainViewport().WorkSize.Y - 148 * S));
        bool draw = ImGui.BeginChild("##actionMatches", new Vector2(0, listHeight));
        if (draw)
        {
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(0, 0));
            for (int i = 0; i < results.Length; i++)
            {
                var result = results[i];
                bool focus = i == focusedAction;
                if (ActionRow(result, current?.Id == result.Id, focus, filter.Job == null, rowHeight))
                    pick = result;
                if (scroll && focus)
                    ImGui.SetScrollHereY(.5f);
            }
            ImGui.PopStyleVar();
        }
        ImGui.EndChild();
        if (pick != null)
            ImGui.CloseCurrentPopup();
        return pick;
    }

    private bool ActionRow(Skill skill, bool selected, bool focused, bool allJobs, float height)
    {
        ImGui.PushID((int)skill.Id);
        bool clicked = ImGui.Selectable("##skill", focused, ImGuiSelectableFlags.None, new Vector2(0, height));
        ImGui.PopID();
        if (!ImGui.IsItemVisible())
            return clicked;
        var a = ImGui.GetItemRectMin();
        var b = ImGui.GetItemRectMax();
        var dl = ImGui.GetWindowDrawList();
        if (focused)
            dl.AddRect(a + new Vector2(S), b - new Vector2(S), U(Accent), 5 * S,
                ImDrawFlags.None, S);
        if (selected)
            dl.AddRectFilled(a + new Vector2(0, 5 * S), new Vector2(a.X + 3 * S, b.Y - 5 * S), U(Accent), S);
        art.Draw(dl, skill, a + new Vector2(8, 5) * S, height - 10 * S);
        float y = a.Y + (height - ImGui.GetTextLineHeight()) / 2;
        string detail = allJobs ? (skill.Jobs.Contains(' ') ? "Role" : skill.Jobs) : Seconds(skill.RecastMs) + " s";
        float right = b.X - 9 * S - ImGui.CalcTextSize(detail).X;
        float left = a.X + height + 6 * S;
        dl.AddText(new Vector2(left, y), U(selected ? Accent : Text), FitAction(skill.Name, right - left - 6 * S));
        dl.AddText(new Vector2(right, y), U(Muted), detail);
        Hint($"{skill.Name} · {skill.Jobs}\nLv. {skill.MinLevel} · {Seconds(skill.RecastMs)} s recast");
        return clicked;
    }
}
