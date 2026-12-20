using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using Provenance.Core.Game.Fishing;
using Provenance.Core.UI.Theme;

namespace Provenance.Core.UI;

/// <summary>
/// The fish timer in a small window of its own: it shows itself while the player fishes (rod out, or a spearfishing window
/// open), whether a run fishes or the player does, and hides when the rod is put away. It can be moved anywhere (the game
/// remembers where); its close button hides it until the rod goes away. Settings, Fishing, "Show the fish timer" turns it
/// off. The content is <see cref="FishTimerView"/>, so the compact card can hold the same timer later.
/// </summary>
internal sealed class FishTimerWindow : Window
{
    private readonly Configuration config;
    private readonly FishTimerWatch watch;

    public FishTimerWindow(Configuration config, FishTimerWatch watch) : base("Fish timer###ProvenanceFishTimer")
    {
        this.config = config;
        this.watch = watch;
        Flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse
                | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoDocking;
        RespectCloseHotkey = false;
        // It opens and closes with the rod: no window sound each time.
        DisableWindowSounds = true;
        IsOpen = false;
    }

    /// <summary>Framework thread, after the watch's tick: open while there is something to show and the player hasn't closed it.</summary>
    public void Follow() => IsOpen = watch.Now.Mode != FishTimerMode.Hidden && !watch.Dismissed;

    public override void PreDraw()
    {
        // Like the main window: the player's colours and sizes, also while that window is closed.
        Palette.Apply(config.Window);
        Ui.Scale = config.Window.ScaleFactor;
        Ui.TextScale = config.Window.TextScaleFactor;
        Ui.F.SetScale(Ui.TextScale, Ui.Scale);
        Ui.F.Update();
        var s = Ui.S;
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(16, 14) * s);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 16 * s);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Palette.Window);
    }

    public override void PostDraw()
    {
        ImGui.PopStyleColor();
        ImGui.PopStyleVar(3);
    }

    public override void Draw()
    {
        ImGui.SetWindowFontScale(Ui.TextScale / Ui.F.Scale);
        using var style = Ui.PushStyle();
        using var body = Ui.F.Body.Push();
        FishTimerView.Draw(watch.Now, FishTimerView.DesignWidth * Ui.S, () => watch.Dismissed = true);
    }
}
