using System;
using Dalamud.Game.Gui.Dtr;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;

namespace Provenance.Core.Game;

/// <summary>
/// Provenance's entry in the server info bar (top right, next to the clocks): a boxed P like the game's own LT and ST
/// marks; hovering it names Provenance and says whether a run is going or paused. A click opens or closes the window.
/// Dalamud's own settings (Server Info Bar) can hide or move it. Framework thread.
/// </summary>
internal sealed class ServerBar : IDisposable
{
    private const string Name = "Provenance";

    private readonly Plugin plugin;
    private readonly IDtrBarEntry entry;
    private DateTime nextUpdate = DateTime.MinValue;
    private string shown = "";

    public ServerBar(Plugin plugin)
    {
        this.plugin = plugin;
        entry = Services.DtrBar.Get(Name);
        entry.OnClick = _ => plugin.Main.IsOpen = !plugin.Main.IsOpen;
        Update(force: true);
    }

    /// <summary>About once a second: the run's state, rewritten only when it changes.</summary>
    public void Update(bool force = false)
    {
        if (!force && DateTime.UtcNow < nextUpdate) return;
        nextUpdate = DateTime.UtcNow.AddSeconds(1);

        // "running" or "paused" with the run's own status line, or nothing while no run is going.
        var (state, status) = plugin.Activities.Status;
        var key = state + "|" + status;
        if (key == shown) return;
        shown = key;

        entry.Text = new SeStringBuilder().AddText(SeIconChar.BoxedLetterP.ToIconString()).Build();
        var tip = Name + (state != null ? ": " + state : "") + (status is { Length: > 0 } ? "\n" + status : "");
        entry.Tooltip = new SeStringBuilder().AddText(tip + "\nClick to open or close it.").Build();
        entry.Shown = true;
    }

    public void Dispose() => entry.Remove();
}
