using System;
using Dalamud.Game.Gui.Dtr;
using Dalamud.Game.Text.SeStringHandling;
using Provenance.Core.Logic.Nav.Maps;
using Provenance.Core.Logic.Text;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Game.Nav;

/// <summary>
/// The map's entry in the server info bar. Once the map is ready a click opens the Navigation page.
/// Dalamud's own settings (Server Info Bar) can hide or move it. Framework thread.
/// </summary>
internal sealed class MapBar : IDisposable
{
    private const string Title = "Provenance map";

    private readonly NavMaps maps;
    private readonly IDtrBarEntry entry;
    private readonly MapWorkWait wait = new();
    private (uint Territory, FlightState Flight, UiLanguage Language)? shown;

    /// <param name="open">Opens the Navigation page.</param>
    public MapBar(NavMaps maps, Action open)
    {
        this.maps = maps;
        entry = Services.DtrBar.Get(Title);
        entry.Shown = false;
        entry.OnClick = _ => open();
    }

    /// <summary>
    /// Hide on a new build, but stay through the short re-reads within a zone (<see cref="MapWorkWait"/>). Only rewrite the ready entry when
    /// its text can change.
    /// </summary>
    public void Update()
    {
        var progress = maps.Progress;
        var keep = wait.KeepsReady(shown?.Territory ?? 0, progress, Environment.TickCount64 / 1000d);
        if (progress.ServerBarText is not { } text)
        {
            if (shown.HasValue && keep) return;
            if (shown.HasValue) entry.Shown = false;
            shown = null;
            return;
        }

        var key = (progress.Territory, progress.Flight, Current);
        if (key == shown) return;
        entry.Text = new SeStringBuilder().AddText(text).Build();
        var words = Current == UiLanguage.German ? progress.Words : progress.Words.ToLowerInvariant();
        entry.Tooltip = new SeStringBuilder().AddText(L($"Provenance's map of this zone: {words}.\nClick to open the Navigation page.")).Build();
        entry.Shown = true;
        shown = key;
    }

    public void Dispose() => entry.Remove();
}
