using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core.Logic.Tour;
using Provenance.Core.UI.Theme;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.UI.Tour;

/// <summary>
/// After the tour was skipped: a small note at the top of the plan page with what's still missing, the way back into the
/// tour, and a cross to close it. Gone once closed, once nothing important is missing, or once the tour is taken again.
/// </summary>
internal static class TourNote
{
    public static void Draw(CoreContext core)
    {
        if (Ui.Collecting || core.Config.Tour is not { ShowsSkipNote: true } tour) return;
        var missing = TourChecks.Missing(TourFacts.Read(core));
        if (missing.Count == 0) return;
        var s = Ui.S;
        Ui.BeginCard();
        var start = ImGui.GetCursorScreenPos();
        var inner = Ui.CardInnerWidth;
        var close = 26 * s;
        Ui.Icon(FontAwesomeIcon.InfoCircle, Palette.TextMuted, small: true);
        ImGui.SameLine(0, 8 * s);
        using (Ui.Group())
        {
            var list = string.Join(", ", missing);
            Ui.Wrapped(L($"Still missing from the tour: {list}."), Palette.TextMuted, inner - close - 30 * s);
            // Not while a run goes: the tour would cover its page and its Stop button.
            if (TourView.Busy(core) is { } busy)
                using (Ui.F.Small.Push()) Ui.Wrapped(busy, Palette.TextMuted);
            else
            {
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() - 10 * s);
                if (Ui.LinkButton(L("Take the tour"), Palette.Accent, FontAwesomeIcon.Route, L("Opens the tour again from its welcome."), "##tournoteagain"))
                {
                    tour.Restart();
                    core.Config.Save();
                }
            }
        }
        var after = ImGui.GetCursorScreenPos();
        ImGui.SetCursorScreenPos(new Vector2(start.X + inner - close, start.Y - 4 * s));
        if (Ui.IconButton("##tournoteclose", FontAwesomeIcon.Times, L("Close this note"), size: 26))
        {
            tour.CloseSkipNote();
            core.Config.Save();
        }
        ImGui.SetCursorScreenPos(after);
        ImGui.Dummy(Vector2.Zero);
        Ui.EndCard();
    }
}
