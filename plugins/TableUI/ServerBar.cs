using Dalamud.Game.Gui.Dtr;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Plugin.Services;

namespace TableUI;

/// <summary>
/// The plugin's entry in the server info bar (top right, next to the clocks): a boxed letter like the game's own LT
/// and ST marks, as Provenance has its boxed P. Hovering it names the plugin and says what it is doing; a click opens
/// or closes the window. Dalamud's own settings (Server Info Bar) can hide or move it. Framework thread.
/// </summary>
internal sealed class ServerBar : IDisposable
{
    private readonly IDtrBarEntry entry;
    private readonly string name;
    private readonly SeIconChar mark;
    private readonly Func<string> state;
    private long next;
    private string shown = "";

    /// <param name="state">What the plugin is doing and the click hint, asked for only when the entry is due.</param>
    public ServerBar(IDtrBar bar, string name, SeIconChar mark, Action toggle, Func<string> state)
    {
        this.name = name;
        this.mark = mark;
        this.state = state;
        entry = bar.Get(name);
        entry.OnClick = _ => toggle();
    }

    /// <summary>About once a second: the tooltip, rewritten only when it changes.</summary>
    public void Update(long now)
    {
        if (now < next) return;
        next = now + 1000;
        var tip = $"{name}: {state()}";
        if (tip == shown) return;
        shown = tip;
        entry.Text = new SeStringBuilder().AddText(mark.ToIconString()).Build();
        entry.Tooltip = new SeStringBuilder().AddText(tip).Build();
        entry.Shown = true;
    }

    public void Dispose() => entry.Remove();
}
