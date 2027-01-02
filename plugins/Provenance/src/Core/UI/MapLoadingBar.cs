using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Provenance.Core.Logic.Appearance;
using Provenance.Core.Logic.Nav.Maps;
using Provenance.Core.Logic.Text;
using Provenance.Core.UI.Theme;

namespace Provenance.Core.UI;

/// <summary>Draw directly over the game so the loading card never takes focus or catches a click.</summary>
internal static class MapLoadingBar
{
    private static readonly MapWorkWait Wait = new();
    private static uint lastTerritory;

    public static void Draw(WindowSettings window, MapProgress progress)
    {
        if (!Wait.Lasted(progress, ImGui.GetTime()) || progress.LoadingLabel is not { } label)
        {
            lastTerritory = 0;
            return;
        }

        // The main window may be closed for the whole build.
        Palette.Apply(window);
        Ui.ReduceMotion = window.ReduceMotion;
        Ui.F.SetScale(window.TextScaleFactor, window.ScaleFactor);
        Ui.F.Update();
        if (!Ui.F.Strong.Available) return;
        using var font = Ui.F.Strong.Push();
        var viewport = ImGui.GetMainViewport();
        var text = ImGui.CalcTextSize(label);
        var bar = MapLoadingLayout.Place(viewport.Size, text, ImGuiHelpers.GlobalScale * window.ScaleFactor);
        if (bar.Size == Vector2.Zero) return;

        var pos = viewport.Pos + bar.Offset;
        var s = bar.Scale;
        var dl = ImGui.GetForegroundDrawList(viewport);
        dl.AddRectFilled(pos, pos + bar.Size, Palette.U32(Palette.Surface), Ui.CardRadius * s);

        var time = ImGui.GetTime();
        for (var i = 0; i < 3; i++)
        {
            var lift = MapLoadingLayout.DotLift(time, i, window.ReduceMotion);
            var offset = window.ReduceMotion ? 0 : (1.5f - 4 * lift) * s;
            var centre = pos + new Vector2((18 + 8 * i) * s, bar.RowCentre + offset);
            var alpha = window.ReduceMotion ? 1f : 0.55f + 0.45f * lift;
            dl.AddCircleFilled(centre, 2.5f * s, Palette.U32(Palette.WithAlpha(Palette.Accent, alpha)), 16);
        }

        var y = bar.RowCentre - text.Y / 2;
        dl.AddText(pos + new Vector2(bar.CaptionX, y), Palette.U32(Palette.Text), Ui.Fit(label, bar.CaptionWidth));
        var fraction = progress.Percent / 100f;
        if (fraction > 0)
        {
            var percent = fraction.ToString("P0", Loc.Culture);
            var width = ImGui.CalcTextSize(percent).X;
            if (bar.FitsPercent(text.X, width))
                dl.AddText(pos + new Vector2(bar.Size.X - bar.Padding - width, y), Palette.U32(Palette.Accent), percent);
        }

        // Never ease from the previous zone or a previous build.
        var id = ImGui.GetID("##ProvenanceMapLoading");
        if (lastTerritory != progress.Territory || fraction == 0) Ui.Snap(id, fraction);
        lastTerritory = progress.Territory;
        var fill = Ui.Ease(id, fraction, 10f);
        Ui.DrawBar(dl, pos + new Vector2(bar.Padding, bar.TrackY), new(bar.TrackWidth, 6 * s), fill, Palette.Accent);
    }
}
