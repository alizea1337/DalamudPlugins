using System;
using System.Drawing;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core.Game;
using Provenance.Core.Logic.Appearance;
using Provenance.Core.UI.Theme;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.UI;

/// <summary>Simulator shortcuts on the logs. The buttons own no native nodes, hooks or game actions.</summary>
internal sealed class LogButtons(Configuration config, Action<uint> openRecipe, Action<uint> openGathering)
{
    private readonly LogButtonClick click = new();
    private LogButtonTarget recipe, gathering;
    public LogButtonTarget? CommandTarget => LogButtonTarget.ForCommand(recipe, gathering);

    public void Update()
    {
        recipe = gathering = default;
        try { (recipe, gathering) = LogSelection.Read(); }
        finally { click.Check(recipe, gathering); }
    }

    public void Draw()
    {
        if (click.Take() is { } selected)
        {
            if (selected.Log == LogButtonKind.Gathering) openGathering(selected.Selection);
            else openRecipe(selected.Selection);
        }
        if (!recipe.Available && !gathering.Available) return;

        // Follow changes even when the main window is closed.
        Palette.Apply(config.Window);
        Ui.Scale = config.Window.ScaleFactor;
        Ui.TextScale = config.Window.TextScaleFactor;
        Ui.TooltipSize = config.Window.TooltipSize;
        Ui.F.SetScale(Ui.TextScale, Ui.Scale);
        Ui.F.Update();
        if (!Ui.F.Strong.Available || !Ui.F.Icon.Available) return;

        var viewport = ImGui.GetMainViewport();
        var origin = viewport.Pos;
        var area = new RectangleF(viewport.WorkPos.X - origin.X, viewport.WorkPos.Y - origin.Y, viewport.WorkSize.X, viewport.WorkSize.Y);
        var label = L("Simulate");
        var scale = Ui.S;
        var padding = 3 * scale;
        var width = Ui.ButtonWidth(label, FontAwesomeIcon.Calculator);
        float lineHeight;
        using (Ui.F.Strong.Push()) lineHeight = ImGui.GetTextLineHeight();

        using var style = Ui.PushStyle();
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(padding));
        try
        {
            var name = recipe.Log == LogButtonKind.Cosmic ? "##ProvenanceCosmicSimulator" : "##ProvenanceRecipeSimulator";
            var first = DrawButton(recipe, name, [gathering.Window]);
            DrawButton(gathering, "##ProvenanceGatherSimulator", [recipe.Window, first]);
        }
        finally { ImGui.PopStyleVar(2); }

        RectangleF DrawButton(LogButtonTarget target, string name, ReadOnlySpan<RectangleF> occupied)
        {
            if (!target.Available) return default;
            var gap = 6 * scale;
            var diameter = MathF.Max(34 * scale, 24);
            var iconSize = diameter + 2 * padding;
            var button = lineHeight <= 30 * scale && 34 * scale >= 24
                ? LogButtonLayout.Place(target.Window, area, new Vector2(width, 34 * scale) + new Vector2(2 * padding),
                    gap, occupied, target.Title, iconSize)
                : default;
            // Keep a labelled tooltip and a usable target if only a narrow strip is free.
            if (button.IsEmpty) button = LogButtonLayout.Place(target.Window, area, new(iconSize), gap, occupied, target.Title);
            if (button.IsEmpty) return default;
            var compact = button.Width == iconSize;
            var hint = target.Log != LogButtonKind.Gathering ? L("Open the selected recipe in the Provenance simulator.")
                : target.Selection == 0 ? L("Choose an item in the Provenance simulator.")
                : L("Open the selected item in the Provenance simulator.");

            const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoMove |
                ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoScrollWithMouse;
            ImGui.SetNextWindowPos(origin + new Vector2(button.X, button.Y));
            ImGui.SetNextWindowSize(new Vector2(button.Width, button.Height));
            var draw = ImGui.Begin(name, flags);
            try
            {
                if (!draw) return button;
                ImGui.PushID((int)target.Selection);
                try
                {
                    var pressed = compact
                        ? Ui.IconButton("##simulate", FontAwesomeIcon.Calculator, hint, Ui.Kind.Secondary, diameter / scale)
                        : Ui.Button(label, Ui.Kind.Primary, FontAwesomeIcon.Calculator, width, tooltip: hint, id: "##simulate");
                    if (pressed) click.Request(target);
                }
                finally { ImGui.PopID(); }
            }
            finally { ImGui.End(); }
            return button;
        }
    }
}
