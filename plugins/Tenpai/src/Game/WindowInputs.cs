using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;
using TableUI;

namespace Tenpai.Game;

/// <summary>
/// Hears the inputs the Mahjong window takes: a recording of play by hand shows the player's going through its FireCallback as
/// Tenpai's do. It only listens, and only while the window exists. Without it (the function not found after a game update) nothing
/// is heard and Tenpai judges by what the table shows alone. Framework thread, as the game's own calls are.
/// </summary>
internal sealed unsafe class WindowInputs(IGameInteropProvider interop, Journal log) : IDisposable
{
    // Nobody gives more between two ticks; a window that calls without end must not fill the list.
    private const int Most = 32;
    private readonly List<(int Op, int Value)> heard = [];
    private Hook<AtkUnitBase.Delegates.FireCallback>? hook;
    private nint window;
    private bool tried;

    /// <summary>Tenpai's own tick is running: what goes through the window now is Tenpai's doing and is not kept.</summary>
    public bool Own { get; set; }

    /// <summary>The window's inputs are being heard.</summary>
    public bool Hears => hook is { IsEnabled: true };

    /// <summary>The window to listen to from now on, by its address in this tick; 0 for none.</summary>
    public void Watch(nint address)
    {
        if (address == window) return;
        window = address;
        heard.Clear();
        try
        {
            if (address == 0) { hook?.Disable(); return; }
            if (!tried)
            {
                tried = true;
                nint function = (nint)AtkUnitBase.Addresses.FireCallback.Value;
                if (function != 0) hook = interop.HookFromAddress<AtkUnitBase.Delegates.FireCallback>(function, Detour);
                else log.Warning("Tenpai can't hear the table's inputs: the game function was not found");
            }
            hook?.Enable();
        }
        catch (Exception e) { log.Warning("Tenpai can't hear the table's inputs ({Error})", e.GetType().Name); }
    }

    /// <summary>What the window took since the last time that Tenpai did not give: the input's number and its value, -1 for none.</summary>
    public (int Op, int Value)[] Take()
    {
        var taken = heard.ToArray();
        heard.Clear();
        return taken;
    }

    // The game calls this for every window. The values are only valid now, and nothing here may throw into the game.
    private bool Detour(AtkUnitBase* addon, uint count, AtkValue* values, bool close)
    {
        try
        {
            if (addon != null && (nint)addon == window && !Own && values != null && count > 0 && heard.Count < Most && Number(values[0]) is { } op)
                heard.Add((op, count > 1 ? Number(values[1]) ?? -1 : -1));
        }
        catch { }
        // The game can still be in here while the plugin unloads.
        return hook!.OriginalDisposeSafe(addon, count, values, close);
    }

    private static int? Number(AtkValue value) => value.Type is AtkValueType.Int or AtkValueType.UInt ? value.Int : null;

    public void Dispose() => hook?.Dispose();
}
