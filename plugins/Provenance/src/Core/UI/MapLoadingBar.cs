using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Provenance.Core.Logic.Appearance;
using Provenance.Core.Logic.Nav.Maps;
using Provenance.Core.UI.Theme;

namespace Provenance.Core.UI;

/// <summary>Draw directly over the game so the loading bar never takes focus or catches a click.</summary>
internal static class MapLoadingBar
{
    private static uint lastTerritory;

    public static void Draw(WindowSettings window, MapProgress progress)
    {
        if (progress.LoadingLabel is not { } label)
        {
            lastTerritory = 0;
            return;
        }

        // The main window may be closed for the whole build.
        Palette.Apply(window);
        Ui.ReduceMotion = window.ReduceMotion;
        Ui.F.SetScale(window.TextScaleFactor, window.ScaleFactor);
        Ui.F.Update();
        if (!Ui.F.Title.Available) return;
        using var font = Ui.F.Title.Push();
        var viewport = ImGui.GetMainViewport();
        var text = ImGui.CalcTextSize(label);
        var bar = MapLoadingLayout.Place(viewport.Size, text, ImGuiHelpers.GlobalScale * window.ScaleFactor);
        if (bar.Size == Vector2.Zero) return;

        var pos = viewport.Pos + bar.Offset;
        var s = bar.Scale;
        var height = bar.Size.Y;
        var dl = ImGui.GetForegroundDrawList();
        dl.AddRectFilled(pos, pos + bar.Size, Palette.U32(Palette.Surface), height / 2);

        // Never ease from the previous zone or a previous build.
        var fraction = progress.Percent / 100f;
        var id = ImGui.GetID("##ProvenanceMapLoading");
        if (lastTerritory != progress.Territory || fraction == 0) Ui.Snap(id, fraction);
        lastTerritory = progress.Territory;
        var fill = Ui.Ease(id, fraction, 10f);

        var centre = pos + new Vector2(16 * s, height / 2);
        var start = MapLoadingLayout.SpinnerStart(ImGui.GetTime(), window.ReduceMotion);
        dl.AddCircle(centre, 8 * s, Palette.U32(Palette.Line), 32, 2 * s);
        dl.PathArcTo(centre, 8 * s - 0.5f, start, start + bar.SpinnerSweep(fill), 32);
        dl.PathStroke(Palette.U32(Palette.Accent), ImDrawFlags.None, 2 * s);
        var caption = pos + new Vector2(bar.CaptionX, (height - text.Y) / 2);
        dl.AddText(caption, Palette.U32(Palette.Text), Ui.Fit(label, bar.CaptionWidth));

        if (fraction == 0 || bar.TrackWidth == 0) return;
        var track = pos + new Vector2(bar.CaptionX + bar.CaptionWidth - bar.TrackWidth, height / 2 - 3 * s);
        Ui.DrawBar(dl, track, new(bar.TrackWidth, 6 * s), fill, Palette.Accent);
    }
}
