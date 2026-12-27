using Dalamud.Bindings.ImGui;
using MitReminder.Logic;
using static MitReminder.UI.Kit;

namespace MitReminder.UI;

internal sealed partial class Window
{
    private ReviewItem[] pages = [];
    private int page;
    private ReviewItem CurrentItem => pages[page];
    private Assignment reviewUse = new("", "", "", 0);
    private bool showSource;
    private bool showDetails;
    private bool jumpToReview;
    private bool resetScroll;
    private Assignment? checkedUse;
    private string? reviewProblem;

    private static string ReviewLabel(bool notes, int count) => notes ? $"Notes ({count})" : $"Review ({count})";

    private void ReviewButtons(EventRow? row = null)
    {
        int pending = row?.Pending ?? editor.Decisions;
        int notes = row?.Notes ?? (editor.Items.Length - editor.Decisions);
        if (pending > 0)
        {
            if (Button(ReviewLabel(false, pending)))
                OpenReview(row, false);
            Hint("Check proposed assignments. You can save the plan with questions open.");
            if (row == null || notes > 0)
                ImGui.SameLine();
        }
        if (notes > 0)
        {
            if (Button(ReviewLabel(true, notes)))
                OpenReview(row, true);
            Hint("Read instructions for the fight and optional uses. No answer needed.");
            if (row == null)
                ImGui.SameLine();
        }
    }

    private void OpenReview(EventRow? row, bool notes) => Navigate(() =>
    {
        var items = editor.Items.Where(i => i.IsNote == notes && (row == null || row.Hit.Id == i.Question.Event));
        var item = items.FirstOrDefault(i => i.Draft.Slot == Slot) ?? items.First();
        StartReview(item.Index, notes);
    });

    private void StartReview(int index = -1, bool notes = false)
    {
        pages = editor.Items.Where(i => i.IsNote == notes).ToArray();
        if (pages.Length == 0)
        {
            ReturnToRow();
            return;
        }
        CancelPaste();
        pane = Pane.Review;
        int next = Array.FindIndex(pages, i => i.Index >= index);
        ShowPage(next < 0 ? pages.Length - 1 : next);
    }

    private void ShowPage(int number)
    {
        page = number;
        reviewUse = CurrentItem.Draft;
        checkedUse = null;
        showSource = false;
        showDetails = CurrentItem.Kind == ReviewKind.Use &&
            (reviewUse.Event.Length == 0 || reviewUse.Slot.Length == 0 || Actions.Find(reviewUse.Action, Level) == null);
        editor.Select(CurrentItem.Question.Event);
        jumpToReview = resetScroll = true;
        Report("");
    }

    private string PageName(ReviewItem item)
    {
        var q = item.Question;
        if (item.Kind == ReviewKind.LimitBreak)
            return TopLimitBreak.EventName(q.Event) + (item.Draft.Slot == "" ? " · Confirm tank jobs"
                : $" · {item.Draft.Slot} · {item.Draft.Action}");
        string? name = item.Kind == ReviewKind.Note ? FightNote(q).Name : null;
        name ??= Array.Find(editor.Rows, e => e.Hit.Id == q.Event)?.Name ?? q.Ref;
        return (q.Slot == null ? "" : q.Slot + " · ") + name +
            (q.Action == null ? "" : " · " + q.Action);
    }

    private bool ReviewNavigation()
    {
        bool notes = CurrentItem.IsNote;
        ImGui.AlignTextToFramePadding();
        Label((notes ? "Notes" : "Review") + $"   {page + 1} / {pages.Length}", Muted);
        ImGui.SameLine();
        var start = ImGui.GetCursorScreenPos();
        float buttons = 146 * S + ImGui.GetStyle().ItemSpacing.X;
        ImGui.SetCursorScreenPos(new(start.X + MathF.Max(0, Space - buttons), start.Y));
        int selected = page;
        if (Button("Previous", width: 73 * S, enabled: page > 0))
            selected--;
        Hint(page > 0 ? "Previous entry" : "First entry");
        ImGui.SameLine();
        if (Button("Next", width: 73 * S, enabled: page + 1 < pages.Length))
            selected++;
        Hint(page + 1 < pages.Length ? "Next entry" : "Last entry");
        string entry = PageName(CurrentItem);
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##entries", entry))
        {
            for (int i = 0; i < pages.Length; i++)
            {
                ImGui.PushID(i);
                string name = PageName(pages[i]);
                if (ImGui.Selectable(name.Replace("##", "# #"), i == page))
                    selected = i;
                Hint(name);
                if (i == page)
                    ImGui.SetItemDefaultFocus();
                ImGui.PopID();
            }
            ImGui.EndCombo();
        }
        Hint(entry);
        if (selected == page)
            return false;
        Navigate(() => ShowPage(selected));
        return true;
    }

    private void Review()
    {
        if (resetScroll)
        {
            ImGui.SetScrollY(0);
            resetScroll = false;
        }
        if (ReviewNavigation())
            return;
        var item = CurrentItem;
        ImGui.PushID(item.Index);
        try
        {
            ImGui.Separator();
            if (item.IsNote && !showDetails)
                ReadNote(item);
            else if (ReviewAssignment(item))
                return;
            ReviewSource(item);
        }
        finally { ImGui.PopID(); }
    }

    private void ReviewSource(ReviewItem item)
    {
        ImGui.Separator();
        if (Button(showSource ? "Hide source" : "Show source"))
            showSource = !showSource;
        if (!showSource)
            return;
        var q = item.Question;
        Label(q.Ref, Accent, true);
        if (item.Kind != ReviewKind.Use && q.Reason != Instructions(item))
            Label(q.Reason, Muted, true);
        if (Button(item.IsNote ? "Remove note" : "Dismiss question"))
            ConfirmChange(item.IsNote ? "Remove this note?" : "Dismiss this question?",
                "Remove", () => Resolve(null));
        Hint("Remove this entry without adding an assignment.");
    }

    private void ReviewTime(Assignment use, bool proposed)
    {
        if (editor.Selected is not { } row)
            return;
        string at = $"{row.Hit.Phase}  ·  {row.Time}";
        int press = row.Hit.AtMs + use.OffsetMs;
        if (proposed && press >= 0)
        {
            string kind = row.Hit.Kind is "cast" or "custom" ? "Event" : "Hit";
            at = $"{row.Hit.Phase}  ·  Proposed press {EventRow.FormatTime(press)}  ·  {kind} {row.Time}";
        }
        Label(at, Accent, true);
    }

    private void ReadNote(ReviewItem item)
    {
        Title(item.Kind switch
        {
            ReviewKind.Loop => "Choose during the pull",
            ReviewKind.LimitBreak => "Use LB3 manually",
            ReviewKind.Optional => "Optional use",
            _ => "Fight note"
        });
        ReviewTime(item.Draft, item.Question.OffsetMs != null);
        Label(Instructions(item), Text, true);
        if (item.Kind == ReviewKind.LimitBreak && item.Draft.Slot != "" &&
            (item.Question.Slot != item.Draft.Slot || item.Question.Action != item.Draft.Action))
            Label("Your jobs differ from the imported order. Check the rest of the tank plan before using it.", Warning, true);
        Label(item.Kind == ReviewKind.Optional
            ? "Leave this as a note unless your group wants to plan the extra use."
            : "No answer needed. This note stays in the profile.", Muted, true);
        if (Button("Back to plan", true))
            ReturnToRow();
        if (item.CanPlan)
        {
            ImGui.SameLine();
            if (Button("Plan this use"))
                showDetails = true;
        }
    }

    private bool ReviewAssignment(ReviewItem item)
    {
        bool meteor = item.Kind == ReviewKind.Meteors && !showDetails;
        Title(meteor ? "Who gets the cooldown?" : "Check this use");
        if (showDetails)
        {
            SelectReviewEvent();
            if (editor.Selected is { } selected)
                reviewUse = Fields(reviewUse, selected.Hit);
        }
        var skill = Actions.Find(reviewUse.Action, Level);
        ReviewTime(reviewUse, reviewUse.Action.Length > 0);
        if (item.Kind == ReviewKind.Use)
        {
            if (originals.TryGetValue(item.Question.Ref, out var original))
                Label(Short(original, 480), Muted, true);
            Label(item.Question.Reason, Text, true);
            if (item.Question.OffsetMs == null && editor.Selected != null)
                Label("Check the proposed press time before adding this use.", Warning, true);
        }
        else if (meteor || item.Kind == ReviewKind.Optional)
            Label(Instructions(item), Text, true);
        if (!showDetails && skill?.Target is "ally" or "other")
        {
            var job = reviewUse.Target is { } slot ? Plan.Jobs?.GetValueOrDefault(slot) : null;
            Label(job == null ? "Target" : $"Target · {job}", Muted);
            reviewUse = TargetPicker(reviewUse, skill);
        }
        if (skill?.Mode == "review")
            Label("Planning only. No hotbar reminder for this action.", Muted, true);
        string? missing = MissingField(reviewUse, skill);
        string? blocked = missing;
        if (blocked == null)
        {
            if (checkedUse != reviewUse)
            {
                checkedUse = reviewUse;
                reviewProblem = editor.ReviewProblem(item.Index, reviewUse);
            }
            blocked = reviewProblem;
        }
        if (blocked != null)
            Label(blocked, Warning, true);
        string add = !showDetails && reviewUse.Target is { } target
            ? $"Add for {target}"
            : "Add to plan";
        if (Button(add, true, enabled: blocked == null))
        {
            Resolve(reviewUse);
            return true;
        }
        if (blocked != null) Hint(blocked);
        ImGui.SameLine();
        if (Button("Decide later"))
        {
            Navigate(ReturnToRow);
            return true;
        }
        Hint("Return to the plan and leave this entry open.");
        if (showDetails)
        {
            if (missing == null && editor.Selected is { } row && LinkEarlier(row.Hit))
                return true;
            if (item.IsNote && Button("Back to note"))
                Navigate(() => ShowPage(page));
        }
        else if (Button("Edit details"))
            showDetails = true;
        return false;
    }

    private void SelectReviewEvent()
    {
        var selected = editor.Selected;
        static string Describe(EventRow e) => $"{e.Hit.Phase} / {e.Time} · {e.Name}";
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##event", selected == null ? "Choose an event" : Describe(selected)))
        {
            foreach (var row in editor.Rows)
            {
                ImGui.PushID(row.Hit.Id);
                if (ImGui.Selectable(Describe(row).Replace("##", "# #"), row == selected) && row != selected)
                {
                    jumpToReview = true;
                    editor.Select(row.Hit.Id);
                    reviewUse = reviewUse with { Event = row.Hit.Id, Covers = null };
                }
                Hint(row.Hit.Id);
                ImGui.PopID();
            }
            ImGui.EndCombo();
        }
    }

    private bool LinkEarlier(Mechanic hit)
    {
        if (reviewUse.Slot == "" || hit.Kind is "cast" or "preparation")
            return false;
        ImGui.SetNextItemWidth(-1);
        if (!ImGui.BeginCombo("##linkToUse", "Link to an earlier use"))
            return false;
        int selected = -1;
        int count = 0;
        for (int i = 0; i < editor.Checks.Length; i++)
        {
            var origin = editor.Checks[i];
            if (!Editor.CanLink(origin, reviewUse, hit))
                continue;
            count++;
            ImGui.PushID(i);
            string target = origin.Use.Target == null ? "" : $" for {origin.Use.Target}";
            if (ImGui.Selectable($"{origin.Use.Action}{target} · {Seconds(origin.Press)} s · {origin.Hit.Name.Replace("##", "# #")}"))
                selected = i;
            ImGui.PopID();
        }
        if (count == 0)
            Label("No matching earlier use.", Muted);
        ImGui.EndCombo();
        if (selected < 0)
            return false;
        Try(() =>
        {
            editor.ResolveLink(CurrentItem.Index, selected, reviewUse);
            AfterReview();
        });
        return true;
    }

    private void Resolve(Assignment? assignment) => Try(() =>
    {
        editor.Resolve(CurrentItem.Index, assignment);
        AfterReview();
    });

    private void AfterReview()
    {
        var item = CurrentItem;
        originals.Remove(item.Question.Ref);
        StartReview(item.Index, item.IsNote);
        Report("Draft updated. Save the profile to keep the change.");
    }
}
