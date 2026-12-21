using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Gambit.Game;
using TableUI;

namespace Gambit;

public sealed class Plugin : IDalamudPlugin
{
    private readonly Host host;

    public Plugin(IDalamudPluginInterface plugin, ICommandManager commands, IFramework framework,
        IGameGui gui, IDataManager data, ITextureProvider textures, IClientState client, ICondition condition, IPluginLog log, IUnlockState unlocks,
        IChatGui chat, IPlayerState player, IDutyState duty, IObjectTable objects, IDtrBar dtr)
    {
        var debug = new DebugLog(plugin, log);
        var stats = debug.For("statistics");
        var records = new RecordFile<Logic.TriadMatch>(Path.Combine(plugin.GetPluginConfigDirectory(), "statistics.jsonl"),
            text => stats.Warning("Statistics: {Text}", text));
        host = new(plugin, commands, framework, textures, client, condition, gui, data, dtr, debug, chat,
            new Triad(gui, new Catalog(data, unlocks, client), textures, debug.For("table"), records, player, duty,
                new NpcTour(plugin, data, client, condition, objects, gui, debug.For("tour"))));
    }

    public void Dispose() => host.Dispose();
}
