using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core.Logic.Search;
using Provenance.Core.UI.Theme;

namespace Provenance.Core.UI;

/// <summary>
/// Showing what was picked in the search: its page opens (its sidebar group unfolding), the setting is found there and
/// scrolled to the middle, then the whole of it glows in the accent colour: two pulses, gone in a second and a half
/// (<see cref="SearchGlow"/>). A setting that's hidden right now lights up what it shows under instead, with a short
/// note why that stays a little longer.
/// </summary>
internal sealed class SearchJump
{
    private const double ScrollSeconds = 0.32;
    private const double NoteSeconds = 4.0;

    private enum Stage { None, Finding, Scrolling, Glowing }

    private readonly Action<int> open;
    private Stage stage;
    private SearchPlace? shown;
    private string? anchor;
    private bool fellBack;
    private int framesLooking;
    private float scrollFrom, scrollTo;
    private double stageAt;

    /// <param name="open">Shows a page, unfolding its group in the sidebar.</param>
    public SearchJump(Action<int> open) => this.open = open;

    /// <summary>Opens the page; for a setting, then finds it there, scrolls it to the middle and lights it up.</summary>
    public void Go(SearchPlace place)
    {
        open(place.Page);
        stage = place.Setting == null ? Stage.None : Stage.Finding;
        shown = place;
        anchor = null;
        fellBack = false;
        framesLooking = 0;
    }

    /// <summary>Before the page draws: what to look for on it.</summary>
    public void BeforePage(int page)
    {
        if (stage == Stage.None || shown == null) return;
        if (page != shown.Page)
        {
            stage = Stage.None;
            return;
        }
        Ui.Seek(shown.Setting, shown.Parent);
    }

    /// <summary>After the page drew, still inside its scrolling area: where the setting was, the scroll, the glow.</summary>
    /// <param name="settled">The page has finished coming in.</param>
    public void AfterPage(int page, bool settled)
    {
        if (stage == Stage.None || shown is not { } place || page != place.Page)
        {
            Ui.StopSeeking();
            return;
        }
        var target = Ui.FoundAt(place.Setting!);
        var parent = place.Parent != null ? Ui.FoundAt(place.Parent) : null;
        Ui.StopSeeking();
        var now = ImGui.GetTime();

        if (stage == Stage.Finding)
        {
            // A page shown for the first time knows how far it scrolls only from its second frame.
            if (++framesLooking < 2) return;
            if (target != null) anchor = place.Setting;
            else if (parent != null) { anchor = place.Parent; fellBack = true; }
            else
            {
                // Not on the page as it is now: the page is open, that's all.
                stage = Stage.None;
                return;
            }
            var rect = (fellBack ? parent : target)!.Value;
            var scroll = ImGui.GetScrollY();
            var middle = rect.Min.Y - ImGui.GetWindowPos().Y + scroll + (rect.Max.Y - rect.Min.Y) / 2;
            scrollFrom = scroll;
            scrollTo = Math.Clamp(middle - ImGui.GetWindowHeight() / 2, 0f, ImGui.GetScrollMaxY());
            stageAt = now;
            stage = Stage.Scrolling;
            // A page coming in, or Reduce motion: straight there.
            if (Ui.ReduceMotion || !settled || MathF.Abs(scrollTo - scrollFrom) < 1f)
            {
                ImGui.SetScrollY(scrollTo);
                stage = Stage.Glowing;
            }
            return;
        }

        if (stage == Stage.Scrolling)
        {
            var t = (float)Math.Clamp((now - stageAt) / ScrollSeconds, 0, 1);
            ImGui.SetScrollY(scrollFrom + (scrollTo - scrollFrom) * (1f - MathF.Pow(1f - t, 3f)));
            if (t >= 1f)
            {
                stage = Stage.Glowing;
                stageAt = now;
            }
            return;
        }

        // Glowing: from when the page has settled, for as long as the glow (and the note) last.
        if (!settled) stageAt = now;
        var at = fellBack ? parent : target;
        var elapsed = now - stageAt;
        if (at is not { } r || elapsed > (fellBack ? NoteSeconds : SearchGlow.Seconds))
        {
            stage = Stage.None;
            return;
        }
        var dl = ImGui.GetWindowDrawList();
        Glow(dl, r.Min, r.Max, SearchGlow.Strength(elapsed, Ui.ReduceMotion));
        if (fellBack && place.Note != null) Note(dl, r.Min, r.Max, place.Note, elapsed);
    }

    /// <summary>The glow: a tint over the whole setting, an accent edge, and a soft halo outside it.</summary>
    private static void Glow(ImDrawListPtr dl, Vector2 min, Vector2 max, float k)
    {
        if (k <= 0.005f) return;
        var s = Ui.S;
        var a = min - new Vector2(8 * s, 6 * s);
        var b = max + new Vector2(8 * s, 6 * s);
        var r = 10 * s;
        for (var i = 3; i >= 1; i--)
        {
            var spread = i * 2.5f * s;
            dl.AddRect(a - new Vector2(spread), b + new Vector2(spread), Palette.U32(Palette.WithAlpha(Palette.Accent, 0.16f * k * (1f - i / 4f))), r + spread, ImDrawFlags.None, 2.5f * s);
        }
        dl.AddRectFilled(a, b, Palette.U32(Palette.WithAlpha(Palette.Accent, 0.13f * k)), r);
        dl.AddRect(a, b, Palette.U32(Palette.WithAlpha(Palette.Accent, 0.85f * k)), r, ImDrawFlags.None, 1.5f * s);
    }

    /// <summary>The note under what lit up instead: why the setting asked for isn't there, in a small pill.</summary>
    private static void Note(ImDrawListPtr dl, Vector2 min, Vector2 max, string text, double elapsed)
    {
        var s = Ui.S;
        var alpha = (float)Math.Clamp(Math.Min(elapsed / 0.15, (NoteSeconds - elapsed) / 0.6), 0, 1);
        if (alpha <= 0.01f) return;
        var first = dl.VtxBuffer.Size;
        using (Ui.F.Small.Push())
        {
            var icon = FontAwesomeIcon.InfoCircle.ToIconString();
            Vector2 iconSize;
            using (Ui.F.IconSmall.Push()) iconSize = ImGui.CalcTextSize(icon);
            var h = 24 * s;
            var pillMin = new Vector2(min.X, max.Y + 12 * s);
            var pillMax = pillMin + new Vector2(10 * s + iconSize.X + 6 * s + ImGui.CalcTextSize(text).X + 12 * s, h);
            Ui.PanelShadow(dl, pillMin, pillMax, h / 2);
            dl.AddRectFilled(pillMin, pillMax, Palette.U32(Palette.Raised), h / 2);
            using (Ui.F.IconSmall.Push())
                dl.AddText(new Vector2(pillMin.X + 10 * s, pillMin.Y + (h - iconSize.Y) / 2), Palette.U32(Palette.Accent), icon);
            dl.AddText(new Vector2(pillMin.X + 16 * s + iconSize.X, pillMin.Y + (h - ImGui.GetTextLineHeight()) / 2), Palette.U32(Palette.TextMuted), text);
        }
        FadeSince(dl, first, alpha);
    }

    /// <summary>Fades what was drawn since <paramref name="first"/>.</summary>
    internal static unsafe void FadeSince(ImDrawListPtr dl, int first, float alpha)
    {
        if (alpha >= 1f) return;
        var data = dl.VtxBuffer.Data;
        for (var i = first; i < dl.VtxBuffer.Size; i++)
        {
            ref var v = ref data[i];
            v.Col = (v.Col & 0x00FFFFFFu) | ((uint)(((v.Col >> 24) & 0xFF) * alpha) << 24);
        }
    }
}
