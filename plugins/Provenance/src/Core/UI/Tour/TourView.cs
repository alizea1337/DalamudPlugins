using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core.Logic.Tour;
using Provenance.Core.UI.Theme;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.UI.Tour;

/// <summary>
/// The first-time tour, covering the whole window until it's finished or skipped: nothing behind it is drawn, so
/// nothing there can be clicked and no run started from it. The game itself stays free to use.
/// <para>
/// A welcome, six steps that each show the real settings (the same code as their pages, with "Recommended" tags and a
/// "Use recommended" link), and a summary at the end. Closing the window leaves the tour where it is: it opens again at
/// that step. "Skip tour" asks first, listing what's still missing. Should drawing it ever fail, the tour ends as
/// skipped, so the window is never lost behind it.
/// </para>
/// <para>
/// Motion: one moment at the welcome (the name fading and growing in, the lines under it following, light drifting
/// behind, a glow under the button), a short slide and fade between steps with the bar at the top filling, and a tick
/// that draws itself at the end. "Reduce motion" leaves only the fades (<see cref="TourMotion"/>).
/// </para>
/// </summary>
internal sealed partial class TourView
{
    private const float HeaderHeight = 56f;
    private const float FooterHeight = 66f;
    private const float ColumnWidth = 660f;
    /// <summary>How far a step slides in from the side.</summary>
    private const float SlideDistance = 28f;

    private readonly CoreContext core;
    private readonly Action close;

    // The step coming in: which, since when, and from which side (+1 forward, -1 back, 0 the window opening).
    private TourStep? shownStep;
    private double enteredAt;
    private int direction;
    private double welcomeAt;
    /// <summary>The bar at the top starts empty again (a new tour, or the window opened).</summary>
    private bool emptyBar = true;

    // "Skip tour" was clicked: the warning is up, since when, and how tall it came out last frame.
    private bool skipAsked;
    private double skipAt;
    private float dialogHeight = 200f;

    /// <summary>"Use recommended" was clicked on this step: it says so for a moment.</summary>
    private (TourStep Step, DateTime At)? recommendedSet;

    /// <summary>Width of the column the steps are drawn in, this frame.</summary>
    private float columnWidth;

    /// <summary>The hand-over to the real window after "Start using Provenance".</summary>
    public FinaleView Finale { get; } = new();

    // Where the end's tick was last drawn (screen) and how big, and the window's top left then: the finale starts there.
    private Vector2 tickCenter;
    private float tickRadius;
    private Vector2 windowPos;

    public TourView(CoreContext core, Action close)
    {
        this.core = core;
        this.close = close;
        steps = Steps();
    }

    private TourProgress Tour => core.Config.Tour!;

    /// <summary>The skip warning is up: Escape is its own then, not the window's.</summary>
    public bool DialogOpen => skipAsked;

    /// <summary>
    /// Why the tour can't be taken again right now, or null: it would cover the run's page and its Stop button, or the
    /// Places page's trip.
    /// </summary>
    public static string? Busy(CoreContext core)
        => core.Activities.AnyActive ? L("A run is going: the tour would cover its page and its Stop button. Stop it first.")
            : core.PlaceTest.Running ? L("A trip to a place is under way: wait for it to end first.")
            : null;

    /// <summary>The tour starts showing (first time, or taken again): from the start, the welcome playing and the bar empty.</summary>
    public void Begin()
    {
        shownStep = null;
        skipAsked = false;
        emptyBar = true;
        recommendedSet = null;
    }

    /// <summary>The window opened: the step comes in again (the welcome plays again) and the bar fills from empty.</summary>
    public void OnOpen() => Begin();

    public void Draw(Vector2 pos, Vector2 size)
    {
        windowPos = pos;
        // The gather is over (or a click or key cut it short): the tour ends and the window takes over.
        if (Finale.Playing && (!Finale.Tick() || !Finale.Gathering))
        {
            End(skipped: false);
            return;
        }
        var cards = Ui.CardDepth;
        var disabled = false;
        var clipped = false;
        var dl = ImGui.GetWindowDrawList();
        var chromeFirst = dl.VtxBuffer.Size;
        try
        {
            var s = Ui.S;
            var now = ImGui.GetTime();
            var step = Tour.Step;
            if (shownStep != step)
            {
                direction = shownStep is { } before ? Math.Sign(step - before) : 0;
                shownStep = step;
                enteredAt = now;
                if (step == TourStep.Welcome) welcomeAt = now;
            }

            // Under the warning, or while the end gathers away, nothing else answers the mouse; it keeps its look.
            var dialog = skipAsked;
            if (dialog || Finale.Gathering)
            {
                ImGui.PushStyleVar(ImGuiStyleVar.DisabledAlpha, 1f);
                ImGui.BeginDisabled();
                disabled = true;
            }
            if (step == TourStep.Welcome)
            {
                ImGui.PushClipRect(pos, pos + size, true);
                clipped = true;
                DrawWelcome(pos, size, now - welcomeAt);
                ImGui.PopClipRect();
                clipped = false;
            }
            else DrawStep(pos, size, step, now - enteredAt);
            ImGui.SetCursorScreenPos(new Vector2(pos.X + size.X - 24 * s - 30 * s, pos.Y + (HeaderHeight * s - 30 * s) / 2));
            if (Ui.IconButton("##tourclose", FontAwesomeIcon.Times, L("Close the window. The tour opens again at this step."))) close();
            // The header, the bar and the footer fade while the end gathers away (the step's own parts lift in DrawDone).
            if (Finale.Gathering) TourEffects.Transform(dl, chromeFirst, Vector2.Zero, TourFinale.Chrome(Finale.Seconds));
            if (disabled && !dialog)
            {
                ImGui.EndDisabled();
                ImGui.PopStyleVar();
                disabled = false;
            }
            if (dialog)
            {
                ImGui.EndDisabled();
                ImGui.PopStyleVar();
                disabled = false;
                DrawSkipDialog(pos, size, now - skipAt);
            }
        }
        catch (Exception e)
        {
            // Never leave the player locked out behind a tour that can't be drawn: the window comes back, as after a skip.
            Services.Log.Error(e, "The tour failed to draw; it ends as skipped");
            Ui.UnwindCards(cards);
            Finale.Stop();
            End(skipped: true);
        }
        finally
        {
            if (clipped) ImGui.PopClipRect();
            if (disabled)
            {
                ImGui.EndDisabled();
                ImGui.PopStyleVar();
            }
        }
    }

    private void Save() => core.Config.Save();

    private void Next()
    {
        Tour.Next();
        Save();
    }

    private void Back()
    {
        Tour.Back();
        Save();
    }

    private void AskSkip()
    {
        skipAsked = true;
        skipAt = ImGui.GetTime();
    }

    /// <summary>
    /// "Start using Provenance": the hand-over begins at the tick. With "Reduce motion" the tour ends at once and the window
    /// fades in under it; otherwise the end gathers away first (the tour keeps drawing it) and then hands over.
    /// </summary>
    private void StartFinale()
    {
        if (Finale.Playing) return;
        var reduce = Ui.ReduceMotion;
        Finale.Start(tickCenter - windowPos, tickRadius, reduce);
        if (reduce) End(skipped: false);
    }

    /// <summary>Ends the tour (finished or skipped) and shows the plan, where a skip leaves its note.</summary>
    private void End(bool skipped)
    {
        if (skipped) Tour.Skip();
        else Tour.Finish();
        Begin();
        Save();
        core.ShowPlan();
    }

    // ------------------------------------------------------------------ the welcome

    private void DrawWelcome(Vector2 pos, Vector2 size, double seconds)
    {
        var s = Ui.S;
        var reduce = Ui.ReduceMotion;
        var dl = ImGui.GetWindowDrawList();
        // The light comes up with the name and keeps drifting while the welcome is open.
        TourEffects.Aether(dl, pos, pos + size, seconds, reduce, Math.Clamp((float)seconds / 1.2f, 0f, 1f));

        var tagline = L("Turns a Teamcraft list into finished items, from the crystals up.");
        var subline = L("A few short steps set it up for your character.");
        float nameH, nameW, tagH, tagW, subH, subW;
        using (Ui.F.Display.Push()) { var z = ImGui.CalcTextSize("Provenance"); nameW = z.X; nameH = z.Y; }
        using (Ui.F.Title.Push()) { var z = ImGui.CalcTextSize(tagline); tagW = z.X; tagH = z.Y; }
        using (Ui.F.Body.Push()) { var z = ImGui.CalcTextSize(subline); subW = z.X; subH = z.Y; }
        var markH = 30 * s;
        var buttonH = 34 * s;
        var total = markH + 14 * s + nameH + 12 * s + tagH + 8 * s + subH + 34 * s + buttonH + 12 * s + buttonH;
        var cx = pos.X + size.X / 2;
        var y = pos.Y + MathF.Max(HeaderHeight * s, (size.Y - total) / 2 - 12 * s);

        // The name, with the mark over it: fades and grows in about its middle.
        var w0 = TourMotion.Welcome(seconds, 0, reduce);
        var first = dl.VtxBuffer.Size;
        DrawMark(dl, new Vector2(cx - 9 * s, y + markH / 2), 1.7f);
        y += markH + 14 * s;
        using (Ui.F.Display.Push()) dl.AddText(new Vector2(cx - nameW / 2, y), Palette.U32(Palette.Text), "Provenance");
        TourEffects.Transform(dl, first, Vector2.Zero, w0.Alpha, w0.Scale, new Vector2(cx, y + nameH / 2));
        y += nameH + 12 * s;

        // The lines under it, one after another, each rising into place.
        var w1 = TourMotion.Welcome(seconds, 1, reduce);
        first = dl.VtxBuffer.Size;
        using (Ui.F.Title.Push()) dl.AddText(new Vector2(cx - tagW / 2, y), Palette.U32(Palette.Text), tagline);
        TourEffects.Transform(dl, first, new Vector2(0, w1.Rise * 12 * s), w1.Alpha);
        y += tagH + 8 * s;

        var w2 = TourMotion.Welcome(seconds, 2, reduce);
        first = dl.VtxBuffer.Size;
        using (Ui.F.Body.Push()) dl.AddText(new Vector2(cx - subW / 2, y), Palette.U32(Palette.TextMuted), subline);
        TourEffects.Transform(dl, first, new Vector2(0, w2.Rise * 12 * s), w2.Alpha);
        y += subH + 34 * s;

        // The buttons last, a faint glow under the first.
        var w3 = TourMotion.Welcome(seconds, 3, reduce);
        first = dl.VtxBuffer.Size;
        var start = L("Get started");
        var startW = Ui.ButtonWidth(start, FontAwesomeIcon.ArrowRight) + 28 * s;
        var startMin = new Vector2(cx - startW / 2, y);
        TourEffects.GlowUnder(dl, startMin, startMin + new Vector2(startW, buttonH), TourMotion.Glow(seconds, reduce));
        ImGui.SetCursorScreenPos(startMin);
        if (Ui.Button(start, Ui.Kind.Primary, FontAwesomeIcon.ArrowRight, startW, id: "##tourstart")) Next();
        y += buttonH + 12 * s;
        var skip = L("Skip tour");
        var skipW = Ui.ButtonWidth(skip);
        ImGui.SetCursorScreenPos(new Vector2(cx - skipW / 2, y));
        if (Ui.Button(skip, Ui.Kind.Ghost, width: skipW, id: "##tourskipwelcome")) AskSkip();
        y += buttonH + 18 * s;
        // The tour starts in the game's language; English or Deutsch can be picked right here. Picking the game's own
        // language keeps Automatic, so a later change of the game's language is followed.
        string[] languages = ["English", "Deutsch"];
        var shown = Logic.Text.Loc.Current == Logic.Text.UiLanguage.German ? 1 : 0;
        var langW = 230 * s;
        ImGui.SetCursorScreenPos(new Vector2(cx - langW / 2, y));
        if (Ui.Segmented("##tourlanguage", languages, ref shown, langW))
        {
            var picked = shown == 1 ? Logic.Text.UiLanguage.German : Logic.Text.UiLanguage.English;
            var win = core.Config.Window;
            win.Language = Logic.Text.Loc.Resolve(Logic.Text.UiLanguage.Automatic, Data.Translations.GameIsGerman) == picked
                ? Logic.Text.UiLanguage.Automatic : picked;
            core.Config.Save();
            Data.Translations.Apply(win.Language);
        }
        TourEffects.Transform(dl, first, new Vector2(0, w3.Rise * 12 * s), w3.Alpha);
    }

    /// <summary>Provenance's mark (a source curving into a product), as in the sidebar, <paramref name="scale"/> times its size.</summary>
    private static void DrawMark(ImDrawListPtr dl, Vector2 at, float scale)
    {
        var k = Ui.S * scale;
        dl.AddBezierCubic(at + new Vector2(0, -6 * k), at + new Vector2(0, 4 * k), at + new Vector2(4 * k, 6 * k), at + new Vector2(12 * k, 6 * k),
            Palette.U32(Palette.WithAlpha(Palette.Accent, 0.7f)), 2f * k);
        dl.AddCircleFilled(at + new Vector2(0, -7 * k), 3.5f * k, Palette.U32(Palette.SupplyColor(Logic.Planning.Supply.Gather)));
        dl.AddCircleFilled(at + new Vector2(14 * k, 6 * k), 4.5f * k, Palette.U32(Palette.Accent));
    }

    // ------------------------------------------------------------------ a step

    private void DrawStep(Vector2 pos, Vector2 size, TourStep step, double seconds)
    {
        var s = Ui.S;
        var dl = ImGui.GetWindowDrawList();
        var tour = Tour;

        // Top: the mark and name, where the step is, and the bar filling along the bottom edge.
        var h = HeaderHeight * s;
        DrawMark(dl, pos + new Vector2(26 * s, h / 2 + 1 * s), 1f);
        using (Ui.F.Title.Push())
            dl.AddText(pos + new Vector2(48 * s, (h - ImGui.GetTextLineHeight()) / 2), Palette.U32(Palette.Text), "Provenance");
        using (Ui.F.Small.Push())
        {
            var where = L($"Step {tour.Number} of {TourProgress.Count}");
            var ww = ImGui.CalcTextSize(where).X;
            dl.AddText(new Vector2(pos.X + size.X - 24 * s - 30 * s - 12 * s - ww, pos.Y + (h - ImGui.GetTextLineHeight()) / 2), Palette.U32(Palette.TextMuted), where);
        }
        var barL = pos.X + 28 * s;
        var barR = pos.X + size.X - 28 * s;
        var barY = pos.Y + h - 2 * s;
        var barId = ImGui.GetID("##tourbar");
        if (emptyBar)
        {
            Ui.Snap(barId, 0f);
            emptyBar = false;
        }
        var fill = Ui.Ease(barId, tour.Fraction, 7f);
        dl.AddRectFilled(new Vector2(barL, barY), new Vector2(barR, barY + 3 * s), Palette.U32(Palette.Raised), 1.5f * s);
        if (fill > 0.001f)
            dl.AddRectFilled(new Vector2(barL, barY), new Vector2(barL + (barR - barL) * fill, barY + 3 * s), Palette.U32(Palette.Accent), 1.5f * s);

        // The step, in a centred column that scrolls; it comes in from the side it was reached from.
        var footer = FooterHeight * s;
        var top = pos.Y + h + 18 * s;
        columnWidth = MathF.Min(ColumnWidth * s, size.X - 56 * s);
        var padX = (size.X - columnWidth) / 2;
        ImGui.SetCursorScreenPos(new Vector2(pos.X, top));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(padX, 4 * s));
        try
        {
            if (ImGui.BeginChild("##tourstep" + (int)step, new Vector2(size.X, pos.Y + size.Y - footer - top), false, ImGuiWindowFlags.AlwaysUseWindowPadding))
            {
                var cdl = ImGui.GetWindowDrawList();
                var first = cdl.VtxBuffer.Size;
                var cards = Ui.CardDepth;
                try
                {
                    if (step == TourStep.Done) DrawDone(seconds);
                    else
                    {
                        StepHeading(step);
                        steps[(int)step].Body();
                    }
                }
                catch
                {
                    // The cards it left open belong to this child's draw list: closed here, before the child ends.
                    Ui.UnwindCards(cards);
                    throw;
                }
                ImGui.Dummy(new Vector2(0, 12 * s));
                var (alpha, slide) = TourMotion.StepEnter(seconds, Ui.ReduceMotion);
                var offset = direction == 0 ? new Vector2(0, slide * 12 * s) : new Vector2(direction * slide * SlideDistance * s, 0);
                TourEffects.Transform(cdl, first, offset, alpha);
            }
        }
        finally
        {
            ImGui.EndChild();
            ImGui.PopStyleVar();
        }

        DrawFooter(pos, size, step);
    }

    /// <summary>The step's title and line under it, with "Use recommended" on the right where the step has recommendations.</summary>
    private void StepHeading(TourStep step)
    {
        var s = Ui.S;
        var info = steps[(int)step];
        var start = ImGui.GetCursorScreenPos();
        Ui.Heading(info.Title, info.Subtitle);
        ImGui.Dummy(new Vector2(0, 2 * s));
        if (info.UseRecommended is not { } use) return;
        var after = ImGui.GetCursorScreenPos();
        float titleH;
        using (Ui.F.Title.Push()) titleH = ImGui.GetTextLineHeight();
        var justSet = recommendedSet is { } r && r.Step == step && (DateTime.UtcNow - r.At).TotalSeconds < 2.5;
        var label = justSet ? L("Recommended values set") : L("Use recommended");
        var icon = justSet ? FontAwesomeIcon.Check : FontAwesomeIcon.Magic;
        var linkSize = Ui.LinkButtonSize(label, icon);
        ImGui.SetCursorScreenPos(new Vector2(start.X + columnWidth - linkSize.X, start.Y + (titleH - linkSize.Y) / 2));
        if (Ui.LinkButton(label, Palette.Accent, icon, info.RecommendTooltip, "##tourrecommend"))
        {
            use();
            core.Changed();
            recommendedSet = (step, DateTime.UtcNow);
        }
        ImGui.SetCursorScreenPos(after);
        ImGui.Dummy(Vector2.Zero);
    }

    private void DrawFooter(Vector2 pos, Vector2 size, TourStep step)
    {
        var s = Ui.S;
        var dl = ImGui.GetWindowDrawList();
        var h = FooterHeight * s;
        var top = pos.Y + size.Y - h;
        dl.AddRectFilled(new Vector2(pos.X, top), pos + size, Palette.U32(Palette.Surface), 16 * s, ImDrawFlags.RoundCornersBottom);
        dl.AddLine(new Vector2(pos.X, top), new Vector2(pos.X + size.X, top), Palette.U32(Palette.Line), 1 * s);
        var by = top + (h - 34 * s) / 2;

        if (step != TourStep.Done)
        {
            ImGui.SetCursorScreenPos(new Vector2(pos.X + 22 * s, by));
            if (Ui.Button(L("Skip tour"), Ui.Kind.Ghost, id: "##tourskip")) AskSkip();
        }

        var (label, icon) = step == TourStep.Done ? (L("Start using Provenance"), FontAwesomeIcon.Check) : (L("Next"), FontAwesomeIcon.ArrowRight);
        var x = pos.X + size.X - 28 * s - Ui.ButtonWidth(label, icon);
        ImGui.SetCursorScreenPos(new Vector2(x, by));
        if (Ui.Button(label, Ui.Kind.Primary, icon, id: "##tournext"))
        {
            if (step == TourStep.Done) StartFinale();
            else Next();
        }
        x -= 10 * s + Ui.ButtonWidth(L("Back"), FontAwesomeIcon.ArrowLeft);
        ImGui.SetCursorScreenPos(new Vector2(x, by));
        if (Ui.Button(L("Back"), Ui.Kind.Secondary, FontAwesomeIcon.ArrowLeft, id: "##tourback")) Back();
    }

    // ------------------------------------------------------------------ skipping

    /// <summary>
    /// The warning behind "Skip tour": what's still missing for this player, "Go back" (the main button) and "Skip
    /// anyway". Escape goes back while the window has the keyboard.
    /// </summary>
    private void DrawSkipDialog(Vector2 pos, Vector2 size, double seconds)
    {
        var s = Ui.S;
        var dl = ImGui.GetWindowDrawList();
        var a = Math.Clamp((float)(seconds / 0.16), 0f, 1f);
        dl.AddRectFilled(pos, pos + size, Palette.U32(Palette.WithAlpha(Palette.Scrim, 0.82f * a)), 16 * s);

        var w = MathF.Min(470 * s, size.X - 64 * s);
        var min = new Vector2(pos.X + (size.X - w) / 2, pos.Y + MathF.Max(24 * s, (size.Y - dialogHeight) / 2));
        var first = dl.VtxBuffer.Size;
        ImGui.SetCursorScreenPos(min);
        Ui.BeginCard(Palette.Surface, 22, w);
        Ui.Icon(FontAwesomeIcon.ExclamationTriangle, Palette.Warn);
        ImGui.SameLine(0, 10 * s);
        using (Ui.F.Title.Push()) Ui.Text(L("Skip the tour?"));
        ImGui.Dummy(new Vector2(0, 2 * s));
        Ui.Wrapped(TourChecks.SkipWarning(TourFacts.Read(core)), Palette.TextMuted);
        ImGui.Dummy(new Vector2(0, 8 * s));
        var inner = Ui.CardInnerWidth;
        var lineX = ImGui.GetCursorScreenPos().X;
        var backW = Ui.ButtonWidth(L("Go back"));
        var skipW = Ui.ButtonWidth(L("Skip anyway"));
        ImGui.SetCursorScreenPos(new Vector2(lineX + inner - backW - 10 * s - skipW, ImGui.GetCursorScreenPos().Y));
        var skipAnyway = Ui.Button(L("Skip anyway"), Ui.Kind.Secondary, id: "##tourskipanyway");
        ImGui.SameLine(0, 10 * s);
        var goBack = Ui.Button(L("Go back"), Ui.Kind.Primary, id: "##tourgoback");
        Ui.EndCard(0);
        dialogHeight = ImGui.GetCursorScreenPos().Y - min.Y;
        TourEffects.Transform(dl, first, new Vector2(0, (1f - a) * 8 * s * (Ui.ReduceMotion ? 0 : 1)), a);
        if (skipAnyway) End(skipped: true);
        else if (goBack || (ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows) && ImGui.IsKeyPressed(ImGuiKey.Escape))) skipAsked = false;
    }
}
