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
    public static void Draw(WindowSettings window, MapProgress progress)
    {
        if (progress.LoadingLabel is not { } label) return;

        // The main window may be closed for the whole build.
        Palette.Apply(window);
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

        var centre = pos + new Vector2(16 * s, height / 2);
        var start = MapLoadingLayout.SpinnerStart(ImGui.GetTime(), window.ReduceMotion);
        dl.AddCircle(centre, 8 * s, Palette.U32(Palette.Line), 32, 2 * s);
        dl.PathArcTo(centre, 8 * s - 0.5f, start, start + MathF.PI / 2, 12);
        dl.PathStroke(Palette.U32(Palette.Accent), ImDrawFlags.None, 2 * s);
        var caption = pos + new Vector2(bar.CaptionX, (height - text.Y) / 2 - s);
        dl.AddText(caption, Palette.U32(Palette.Text), Ui.Fit(label, bar.CaptionWidth));

        // Reading the assets has no measured progress. Only fill the line as tiles are completed.
        var percent = progress.Percent;
        if (percent > 0)
        {
            var line = pos + new Vector2(bar.CaptionX, height - 5 * s);
            dl.AddRectFilled(line, line + new Vector2(bar.CaptionWidth, 2 * s), Palette.U32(Palette.Line), s);
            dl.AddRectFilled(line, line + new Vector2(bar.CaptionWidth * percent / 100, 2 * s), Palette.U32(Palette.Accent), s);
        }
    }
}
