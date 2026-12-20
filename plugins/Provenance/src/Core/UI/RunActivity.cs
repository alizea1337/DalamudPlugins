using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core.Logic.Run;
using Provenance.Core.UI.Theme;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.UI;

/// <summary>
/// The Run page's view of an activity under way that isn't the order run (an expedition, a delivery round, a relic
/// run), drawn from its compact view: what it is doing now and how far along it is, what comes next, and what happened.
/// It also keeps the last such run in memory, so the page can still show how it ended.
/// </summary>
internal sealed class RunActivity
{
    /// <summary>
    /// The run that was shown last: what it is called, its last details and when it ended (null: still going), with the
    /// module's last word on it then (why it stopped) and that word's colour.
    /// </summary>
    private sealed record Seen(ICompactView View, string Headline, CompactDetails Details, DateTime? Ended, string EndNote = "", Vector4 EndColor = default);

    private const int LastRunLines = 5;

    private Seen? seen;
    private long refreshedAt = long.MinValue / 2;

    /// <summary>
    /// Follows the activity shown now (null: none) once a frame. Its details build lists from the run, so they are
    /// asked for four times a second, as the compact card does; a run that stops showing is marked as ended.
    /// </summary>
    public void Track(ICompactView? view)
    {
        var now = Environment.TickCount64;
        if (view == null)
        {
            if (seen is { Ended: null } ending)
            {
                // The line saying why it stopped comes in the same tick as the end: read the status once more, and the log
                // when the module still hands it over (most leave it empty once the run is over).
                var state = ending.View.State;
                var last = ending.View.Details;
                seen = ending with
                {
                    Ended = DateTime.Now, EndNote = state.Detail, EndColor = state.Dot,
                    Details = last.Log.Count > 0 ? ending.Details with { Log = last.Log } : ending.Details,
                };
            }
            return;
        }
        if (seen?.View == view && seen.Ended == null && now - refreshedAt < 250) return;
        seen = new Seen(view, view.State.Headline, view.Details, null);
        refreshedAt = now;
    }

    /// <summary>Forgets the last run (an order run started, which has its own result).</summary>
    public void Forget() => seen = null;

    /// <summary>The activity under way: a card with what it is doing, then what comes next, then its log.</summary>
    public void Draw(CoreContext core, ICompactView view, float width)
    {
        Track(view);
        var details = seen!.Details;
        var state = view.State;
        DrawNow(core, view, state, details, width);
        OtherPluginsNotice.Draw(core, width);
        DrawNext(details, width);
        DrawLog(details.Log, RunFeed.LogLines, width);
    }

    /// <summary>The last activity's end, above the order run's preview: its name, when it ended and its last lines.</summary>
    public void DrawLast(CoreContext core, float width)
    {
        if (seen is not { Ended: { } ended } last) return;
        Ui.BeginCard(width: width);
        Ui.ListRow(RowLead.Of(last.Details.Glyph, Palette.TextMuted), last.Headline, L($"Last run, ended at {ended:HH:mm}"));
        if (last.EndNote.Length > 0) Ui.Note(FontAwesomeIcon.InfoCircle, last.EndColor, last.EndNote);
        if (last.Details.Log.Count > 0)
        {
            ImGui.Dummy(new Vector2(0, 2 * Ui.S));
            DrawLines(last.Details.Log, LastRunLines);
        }
        DrawHome(core, last.View);
        Ui.EndCard();
    }

    // ------------------------------------------------------------------ parts

    private static void DrawNow(CoreContext core, ICompactView view, CompactState state, CompactDetails details, float width)
    {
        var s = Ui.S;
        Ui.BeginCard(Palette.WithAlpha(state.Dot, 0.07f), width: width);
        var dl = ImGui.GetWindowDrawList();
        var origin = ImGui.GetCursorScreenPos();
        var inner = Ui.CardInnerWidth;
        var d = 44 * s;
        var now = details.Now;
        DrawLead(dl, origin, d, s, now, details.Glyph);

        // The kind of work as a chip at the right, when the title is the thing being worked on.
        var chip = now != null ? state.Headline : "";
        var chipW = chip.Length > 0 ? Ui.ChipWidth(chip) : 0f;
        if (chipW > 0)
        {
            ImGui.SetCursorScreenPos(new Vector2(origin.X + inner - chipW, origin.Y + 2 * s));
            Ui.Chip(chip, state.Dot);
        }
        var tx = origin.X + d + 12 * s;
        var room = inner - d - 12 * s - (chipW > 0 ? chipW + 12 * s : 0);
        var title = now?.Title ?? state.Headline;
        var action = now?.Action ?? state.Detail;
        float th;
        using (Ui.F.Title.Push())
        {
            th = ImGui.GetTextLineHeight();
            dl.AddText(new Vector2(tx, origin.Y), Palette.U32(Palette.Text), Ui.Fit(title, room));
        }
        if (action.Length > 0)
            dl.AddText(new Vector2(tx, origin.Y + th + 2 * s), Palette.U32(Palette.TextMuted), Ui.Fit(action, room));
        ImGui.SetCursorScreenPos(new Vector2(origin.X, origin.Y + MathF.Max(d, th + 2 * s + ImGui.GetTextLineHeight()) + 10 * s));

        // The status under the "now", when the "now" took the place where the status would stand.
        if (now != null && state.Detail.Length > 0 && state.Detail != now.Value.Action)
            Ui.Note(FontAwesomeIcon.InfoCircle, state.Dot, state.Detail);

        var barW = MathF.Min(inner, 420 * s);
        if (state.Fraction is { } f) Ui.Bar("##activityprogress", Math.Clamp(f, 0f, 1f), state.Dot, barW, 8);
        var progress = string.Join(", ", new[] { state.Progress, details.Timing }.Where(t => t.Length > 0));
        if (progress.Length > 0) Ui.Muted(progress);
        DrawHome(core, view);
        Ui.EndCard();
    }

    /// <summary>The 44 lead: the item's icon, else the job's glyph or the module's glyph on a raised square.</summary>
    private static void DrawLead(ImDrawListPtr dl, Vector2 at, float d, float s, CompactNow? now, FontAwesomeIcon glyph)
    {
        if (now is { Icon: not 0 } n)
        {
            Ui.DrawItemIcon(dl, n.Icon, at, d, n.Hq);
            return;
        }
        dl.AddRectFilled(at, at + new Vector2(d, d), Palette.U32(Palette.Raised), 10 * s);
        if (now is { Job: not 0 } j)
        {
            JobIcons.Draw(dl, j.Job, at + new Vector2(d / 2, d / 2), 26 * s);
            return;
        }
        using (Ui.F.Icon.Push())
        {
            var gs = ImGui.CalcTextSize(glyph.ToIconString());
            dl.AddText(at + new Vector2((d - gs.X) / 2, (d - gs.Y) / 2), Palette.U32(Palette.Accent), glyph.ToIconString());
        }
    }

    private static void DrawNext(CompactDetails details, float width)
    {
        if (details.Next.Count == 0) return;
        Ui.BeginCard(width: width);
        using (Ui.F.Strong.Push()) Ui.Text(details.NextTitle ?? L("Next"));
        ImGui.Dummy(new Vector2(0, 2 * Ui.S));
        foreach (var step in details.Next)
        {
            var lead = step.Icon != 0 ? RowLead.Item(step.Icon)
                : step.Job != 0 ? new RowLead(Job: step.Job)
                : RowLead.Of(details.Glyph, Palette.TextMuted);
            Ui.ListRow(lead, step.Text, value: step.Detail.Length > 0 ? step.Detail : null, valueColor: Palette.TextMuted);
        }
        Ui.EndCard();
    }

    private static void DrawLog(IReadOnlyList<CompactLine> log, int max, float width)
    {
        Ui.BeginCard(width: width);
        using (Ui.F.Strong.Push()) Ui.Text(L("What happened"));
        ImGui.Dummy(new Vector2(0, 2 * Ui.S));
        if (log.Count == 0) Ui.Muted(L("Nothing logged yet."));
        else DrawLines(log, max);
        Ui.EndCard();
    }

    /// <summary>The log's newest lines, newest first: the time where the minute changes, problems in the warning colour.</summary>
    private static void DrawLines(IReadOnlyList<CompactLine> log, int max)
    {
        foreach (var row in RunFeed.Rows(log, max))
        {
            // The text column is placed by screen position: an offset in SameLine would count the card's indent twice.
            var start = ImGui.GetCursorScreenPos();
            if (row.Time.Length > 0) using (Ui.F.Small.Push()) Ui.Muted(row.Time);
            ImGui.SetCursorScreenPos(start + new Vector2(56 * Ui.S, 0));
            Ui.Wrapped(row.Text, row.Problem ? Palette.Warn : Palette.Text);
        }
    }

    /// <summary>A link to the activity's own page, for its settings and anything it asks.</summary>
    private static void DrawHome(CoreContext core, ICompactView view)
    {
        // A page shown as another page's tab (the Sightseeing Log) can't be opened on its own.
        if (view.Home is not { Embedded: false } home) return;
        ImGui.Dummy(new Vector2(0, 2 * Ui.S));
        if (Ui.LinkButton(L($"Open {home.Title}"), Palette.Accent, id: "##activityhome"))
            core.Main.Select(home);
    }
}
