using Dalamud.Bindings.ImGui;
using Dalamud.Game.Command;
using Dalamud.Game.DutyState;
using Dalamud.Interface.Utility;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using MitReminder.Game;
using MitReminder.Logic;
using MitReminder.UI;

namespace MitReminder;

public sealed class Plugin : IDalamudPlugin
{
    private const string Command = "/mitreminder";
    private const int ResetPull = 1, StopVisit = 2, Logout = 4;
    private readonly IDalamudPluginInterface plugin;
    private readonly ICommandManager commands;
    private readonly IFramework framework;
    private readonly IDutyState duties;
    private readonly IClientState client;
    private readonly IPluginLog log;
    private readonly Profiles profiles;
    private readonly Battle battle;
    private readonly Window window;
    private int pending;
    private bool reportedRead;
    private bool reportedDraw;
    private bool disposed;

    public Plugin(IDalamudPluginInterface plugin, ICommandManager commands, IFramework framework,
        IClientState client, IDutyState duties, ICondition conditions, IObjectTable objects,
        ITargetManager targets, IGameGui gui, IPluginLog log, IDataManager data, ITextureProvider textures)
    {
        this.plugin = plugin;
        this.commands = commands;
        this.framework = framework;
        this.client = client;
        this.duties = duties;
        this.log = log;
        var directory = plugin.GetPluginConfigDirectory();
        profiles = new Profiles(directory);
        battle = new Battle(client, duties, conditions, objects, targets, gui);
        window = new Window(profiles, battle.Raid, new ActionArt(new ActionIcons(data, textures, log).Find));

        if (!commands.AddHandler(Command, new CommandInfo(OnCommand)
            { HelpMessage = "Open mitigation plans. Use /mitreminder off to stop reminders for this visit." }))
        {
            window.Dispose();
            throw new InvalidOperationException("The /mitreminder command is already in use.");
        }
        client.Logout += OnLogout;
        duties.DutyWiped += OnWipe;
        duties.DutyRecommenced += OnWipe;
        duties.DutyCompleted += OnComplete;
        framework.Update += Update;
        plugin.UiBuilder.OpenMainUi += Open;
        plugin.UiBuilder.OpenConfigUi += Open;
        plugin.UiBuilder.Draw += Draw;
        battle.Raid.Log.Start(new DiagnosticFile(directory));
    }

    private void OnCommand(string command, string args)
    {
        if (args.Trim().Equals("off", StringComparison.OrdinalIgnoreCase))
            Interlocked.Or(ref pending, StopVisit);
        else
            Open();
    }

    private void Open() => window.Open = true;
    private void OnLogout(int type, int code) => Interlocked.Or(ref pending, Logout);
    private void OnWipe(IDutyStateEventArgs args) => Interlocked.Or(ref pending, ResetPull);
    private void OnComplete(IDutyStateEventArgs args) => Interlocked.Or(ref pending, StopVisit);

    private void Update(IFramework _)
    {
        if (disposed)
            return;
        try
        {
            int flags = Interlocked.Exchange(ref pending, 0);
            if ((flags & Logout) != 0)
            {
                battle.Reset(true);
                window.Stop();
                window.Open = false;
                return;
            }
            if ((flags & ResetPull) != 0)
                battle.Reset(false);
            battle.Read(Environment.TickCount64, profiles.Display, profiles.ActPort, window.Preview);
            if ((flags & StopVisit) != 0)
            {
                battle.Clear();
                window.Stop();
            }
            window.OnFrame(battle.InCombat, Actions.Job(battle.JobId), battle.PlayerLevel);
        }
        catch (Exception ex)
        {
            battle.Raid.Log.Fault(display: false);
            battle.Clear();
            battle.Raid.Suspend();
            window.Stop();
            if (!reportedRead)
                log.Warning("Stopped reminders after a game state error ({ErrorType}).", ex.GetType().Name);
            reportedRead = true;
        }
    }

    private void Draw()
    {
        if (disposed)
            return;
        bool resetting = Volatile.Read(ref pending) != 0;
        if (resetting || !battle.CanDraw || Environment.TickCount64 - battle.FrameTime is < 0 or > 200)
        {
            if (battle.Notice is { } stale)
                battle.Raid.Log.Hidden(stale, resetting ? HiddenReason.PendingReset :
                    !battle.CanDraw ? HiddenReason.GameUi : HiddenReason.StaleFrame);
            return;
        }
        try
        {
            battle.ViewportSize = ImGui.GetMainViewport().Size;
            window.Draw(ImGuiHelpers.GlobalScale, battle.Notice, battle.Icons.AsSpan(0, battle.IconCount));
        }
        catch (Exception ex)
        {
            battle.Raid.Log.Fault(display: true);
            window.Stop();
            window.Open = false;
            if (!reportedDraw)
                log.Warning("Closed MitReminder after a display error ({ErrorType}).", ex.GetType().Name);
            reportedDraw = true;
        }
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        plugin.UiBuilder.Draw -= Draw;
        plugin.UiBuilder.OpenConfigUi -= Open;
        plugin.UiBuilder.OpenMainUi -= Open;
        framework.Update -= Update;
        duties.DutyCompleted -= OnComplete;
        duties.DutyRecommenced -= OnWipe;
        duties.DutyWiped -= OnWipe;
        client.Logout -= OnLogout;
        commands.RemoveHandler(Command);
        battle.Clear();
        battle.Raid.Log.Stop();
        window.Dispose();
    }
}
