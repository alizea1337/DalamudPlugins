using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using TableUI;
using Tenpai.Game;

namespace Tenpai;

public sealed class Plugin : IDalamudPlugin
{
    private readonly Host host;
    private readonly WindowInputs inputs;

    public Plugin(IDalamudPluginInterface plugin, ICommandManager commands, IFramework framework,
        IGameGui gui, IDataManager data, ITextureProvider textures, IClientState client, ICondition condition, IPluginLog log, IChatGui chat,
        IPlayerState player, IDutyState duty, IDtrBar dtr, IGameInteropProvider interop)
    {
        var debug = new DebugLog(plugin, log);
        var stats = debug.For("statistics");
        var records = new RecordFile<Logic.MahjongMatch>(Path.Combine(plugin.GetPluginConfigDirectory(), "statistics.jsonl"),
            text => stats.Warning("Statistics: {Text}", text));
        inputs = new(interop, debug.For("table"));
        host = new(plugin, commands, framework, textures, client, condition, gui, data, dtr, debug, chat,
            new Mahjong(gui, data, textures, debug.For("table"), debug.For("game"), records, player, duty, inputs));
    }

    public void Dispose()
    {
        // The host first: its ticks are what makes the hook.
        host.Dispose();
        inputs.Dispose();
    }
}
