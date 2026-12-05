using System;
using System.Diagnostics;
using Dalamud.Game.Gui.Dtr;
using Dalamud.Game.Text.SeStringHandling;
using Provenance.Core.Logic.Nav.Maps;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Game.Nav;

/// <summary>
/// The map's entry in the server info bar, next to Provenance's own: "Map: Ready", "Map: 40%" while building, "Map: —"
/// where there is no map. Shown only while "Use Provenance's own navigation" is on; a click opens the Navigation page.
/// Dalamud's own settings (Server Info Bar) can hide or move it. Framework thread.
/// </summary>
internal sealed class MapBar : IDisposable
{
    private const string Title = "Provenance map";

    private readonly Configuration config;
    private readonly NavMaps maps;
    private readonly IDtrBarEntry entry;
    private readonly Stopwatch sinceUpdate = Stopwatch.StartNew();
    private string shown = "";

    /// <param name="open">Opens the Navigation page.</param>
    public MapBar(Configuration config, NavMaps maps, Action open)
    {
        this.config = config;
        this.maps = maps;
        entry = Services.DtrBar.Get(Title);
        entry.Shown = false;
        entry.OnClick = _ => open();
    }

    /// <summary>Twice a second: the map's state, rewritten only when it changes.</summary>
    public void Update()
    {
        if (sinceUpdate.ElapsedMilliseconds < 500) return;
        sinceUpdate.Restart();
        if (!config.Navigation.UseOwn)
        {
            if (shown.Length > 0) entry.Shown = false;
            shown = "";
            return;
        }
        var progress = maps.Progress;
        var key = progress.BarText + "|" + progress.Words;
        if (key == shown) return;
        shown = key;
        entry.Text = new SeStringBuilder().AddText(progress.BarText).Build();
        entry.Tooltip = new SeStringBuilder().AddText(L($"Provenance's map of this zone: {(Provenance.Core.Logic.Text.Loc.Current == Provenance.Core.Logic.Text.UiLanguage.German ? progress.Words : progress.Words.ToLowerInvariant())}.\nClick to open the Navigation page.")).Build();
        entry.Shown = true;
    }

    public void Dispose() => entry.Remove();
}
