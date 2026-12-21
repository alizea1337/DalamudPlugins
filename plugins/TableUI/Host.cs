using System.Text.Json;
using Dalamud.Bindings.ImGui;
using Dalamud.Game;
using Dalamud.Game.Command;
using Dalamud.Plugin;
using Dalamud.Interface.Utility;
using Dalamud.Plugin.Services;
using TableUI.Logic;

namespace TableUI;

internal sealed class Host : IDisposable
{
    private readonly IDalamudPluginInterface plugin;
    private readonly ICommandManager commands;
    private readonly IFramework framework;
    private readonly Journal log;
    private readonly DebugLog debug;
    private readonly IChatGui chat;
    private readonly IClientState client;
    private readonly Table table;
    private readonly Preferences settings;
    private readonly Panel panel;
    private readonly GoldSaucer saucer;
    private readonly string command;
    private readonly ServerBar? bar;
    private long next;
    private bool open;
    private bool fault;
    private bool saucerFault;
    private bool barFault;

    public Host(IDalamudPluginInterface plugin, ICommandManager commands, IFramework framework,
        ITextureProvider textures, IClientState client, ICondition condition, IGameGui gui, IDataManager data,
        IDtrBar dtr, DebugLog debug, IChatGui chat, Table table)
    {
        this.plugin = plugin;
        this.commands = commands;
        this.framework = framework;
        this.debug = debug;
        this.chat = chat;
        this.client = client;
        log = debug.For("plugin");
        this.table = table;
        command = "/" + table.Name.ToLowerInvariant();
        settings = plugin.GetPluginConfig() as Preferences ?? new Preferences();
        // Autoplay lasts one session: a restart never resumes play on its own.
        settings.Autoplay = false;
        plugin.SavePluginConfig(settings);
        table.Settings = settings;
        saucer = new GoldSaucer(plugin, data, client, condition, gui, debug.For("saucer"), table.Mode);
        table.Act = saucer.Request;
        panel = new Panel(plugin, textures, settings, client.ClientLanguage == ClientLanguage.German) { CopyReport = CopyReport };
        table.Halt = (english, german) =>
        {
            settings.Autoplay = false;
            saucer.Disarm();
            plugin.SavePluginConfig(settings);
            chat.PrintError($"[{table.Name}] " + panel.L(english, german));
        };
        log.Information("{Table} {Version} started, game language {Language}", table.Name, Version, client.ClientLanguage);
        commands.AddHandler(command, new CommandInfo(OnCommand)
        {
            HelpMessage = panel.L("Open the window. Add stop to disable autoplay, bugreport to copy a bug report.",
                "Fenster öffnen. Mit stop das automatische Spiel beenden, mit bugreport einen Fehlerbericht kopieren.")
        });
        // The bar entry is a convenience: without it (its name taken, say) the plugin works on.
        try { bar = new ServerBar(dtr, table.Name, table.Mark, () => open = !open, State); }
        catch (Exception e) { log.Error("{Table} server info bar entry failed with {Type}", table.Name, e.GetType().Name); }
        framework.Update += Update;
        plugin.UiBuilder.Draw += Draw;
        plugin.UiBuilder.OpenMainUi += Show;
        plugin.UiBuilder.OpenConfigUi += Configure;
    }

    private void OnCommand(string _, string args)
    {
        var word = args.Trim();
        if (word.Equals("bugreport", StringComparison.OrdinalIgnoreCase)) CopyReport();
        else if (word.Equals("readreport", StringComparison.OrdinalIgnoreCase)) ReadReport();
        else if (word.Equals("stop", StringComparison.OrdinalIgnoreCase))
        {
            settings.Autoplay = false;
            plugin.SavePluginConfig(settings);
            saucer.Disarm();
            framework.RunOnFrameworkThread(() =>
            {
                // After a fault in unlock and queue its view of whose chain runs is stale: leave Provenance alone.
                if (!saucerFault) saucer.StopChain();
                table.Stop();
            });
        }
        else open = !open;
    }

    private void Show() => open = true;
    private void Configure()
    {
        panel.Settings();
        Show();
    }

    private bool autoplayLogged;

    private void Update(IFramework _)
    {
        long now = Environment.TickCount64;
        if (now < next) return;
        next = now + 90;
        // The bar entry is a convenience: a failure in it ends only the entry's updates.
        if (!barFault)
        {
            try { bar?.Update(now); }
            catch (Exception e)
            {
                barFault = true;
                log.Error("{Table} server info bar entry stopped after {Type}", table.Name, e.GetType().Name);
            }
        }
        if (fault) return;
        if (!saucerFault)
        {
            // Unlock and queue are separate from the table: a failure here never stops advice or autoplay.
            try { saucer.Tick(now, settings, table.Active); table.Saucer = saucer.State; }
            catch (Exception e)
            {
                saucerFault = true;
                log.Error("{Table} unlock and queue stopped after {Type}\n{Stack}", table.Name, e.GetType().Name, e.StackTrace ?? "");
                saucer.Disarm();
                table.Saucer = null;
            }
        }
        if (settings.Autoplay != autoplayLogged)
        {
            // Every switch of autoplay is logged, so input in a match can be matched to the setting that allowed it.
            autoplayLogged = settings.Autoplay;
            log.Information("{Table} autoplay {State}", table.Name, settings.Autoplay ? "on" : "off");
        }
        try { table.Tick(now, settings.Autoplay); }
        catch (Exception e)
        {
            fault = true;
            settings.Autoplay = false;
            // Only the type and stack: a message could carry text read from the game.
            log.Error("{Table} stopped after {Type}\n{Stack}", table.Name, e.GetType().Name, e.StackTrace ?? "");
            saucer.Disarm();
            try { table.Stop(); }
            catch (Exception stop) { log.Error("{Table} stop after the fault failed with {Type}", table.Name, stop.GetType().Name); }
            table.Reset();
            open = true;
            plugin.SavePluginConfig(settings);
        }
    }

    /// <summary>The server info bar's tooltip after the plugin's name: what it is doing, then what a click does.</summary>
    private string State() => (fault ? panel.L("Stopped after an error", "Nach einem Fehler gestoppt")
        : table.Busy(panel) ?? (!table.Active ? panel.L("Waiting for a match", "Wartet auf eine Partie")
            : settings.Autoplay ? panel.L("Playing the match for you", "Spielt die Partie für dich")
            : panel.L("Advising in the match", "Berät dich in der Partie")))
        + "\n" + panel.L("Click to open or close the window.", "Klicke, um das Fenster zu öffnen oder zu schließen.");

    private void Draw()
    {
        if (settings.Highlight && table.Active) table.Highlight();
        if (open) panel.Draw(table, ref open, ref fault);
    }

    private string Version => table.GetType().Assembly.GetName().Version?.ToString() ?? "?";

    /// <summary>
    /// The bug report, compressed, onto the clipboard with a chat line. Built from what the host and the table keep:
    /// nothing is read from the game here, and nothing names a character, world, retainer or opponent.
    /// </summary>
    private void CopyReport()
    {
        string plain;
        try
        {
            var facts = new ReportFacts(table.Name, Version, client.ClientLanguage.ToString(), DateTimeOffset.Now, ImGuiHelpers.GlobalScale,
                JsonSerializer.Serialize(settings, ReportJson),
                plugin.InstalledPlugins.Where(p => p.IsLoaded).OrderBy(p => p.InternalName, StringComparer.OrdinalIgnoreCase)
                    .Select(p => $"{p.InternalName} {p.Version}").ToList(),
                debug.Tails(ReportLogBytes));
            plain = BugReportText.Build(facts, WriteState);
        }
        catch (Exception e)
        {
            log.Error("{Table} bug report failed with {Type}\n{Stack}", table.Name, e.GetType().Name, e.StackTrace ?? "");
            chat.PrintError($"[{table.Name}] " + panel.L("The bug report couldn't be made.", "Der Fehlerbericht konnte nicht erstellt werden."));
            return;
        }
        var text = ReportCodec.Encode(plain, table.ReportTag, $"{table.Name} {Version}");
        ImGui.SetClipboardText(text);
        int kb = Math.Max(1, (int)Math.Round(text.Length / 1024.0));
        chat.Print($"[{table.Name}] " + panel.L($"Bug report copied to the clipboard ({kb} KB). Paste all of it into your report.",
            $"Fehlerbericht in die Zwischenablage kopiert ({kb} KB). Füge ihn ganz in deine Meldung ein."));
    }

    private void WriteState(ReportText report)
    {
        report.Line($"Window open: {open}, autoplay: {settings.Autoplay}, stopped after a fault: {fault}, unlock and queue off after a fault: {saucerFault}");
        report.Part("The table's own part", () => table.Report(report));
        report.Part("The Gold Saucer part", () =>
        {
            if (table.Saucer is not { } s) { report.Line("Gold Saucer: not read yet."); return; }
            report.Line($"Gold Saucer: card {s.Screen}, quests done {s.Chain.Count(q => q.Done)}/{s.Chain.Length}, story done {s.Story.Count(q => q.Done)}/{s.Story.Length}, "
                + $"Provenance {s.Provenance}, its run {s.Run.Kind}, ours {s.Ours}, refused {s.Refused}; queue {s.Queue} ({s.Problem}), in queue {s.InQueue}, "
                + $"entry {s.Selected.Entry.Condition}, registering {s.Registering?.Entry.Condition.ToString() ?? "none"}");
        });
    }

    /// <summary>For the developer: the compressed report on the clipboard, unpacked into the logs folder and opened (not in the command help).</summary>
    private void ReadReport()
    {
        try
        {
            var plain = ReportCodec.Decode(ImGui.GetClipboardText() ?? "", table.ReportTag);
            Directory.CreateDirectory(debug.Folder);
            var file = Path.Combine(debug.Folder, $"report-{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.log");
            File.WriteAllText(file, plain);
            chat.Print($"[{table.Name}] " + panel.L($"Bug report unpacked into {file}.", $"Fehlerbericht entpackt nach {file}."));
            Dalamud.Utility.Util.OpenLink(file);
        }
        catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException)
        {
            chat.PrintError($"[{table.Name}] " + panel.L($"Couldn't read the bug report on the clipboard: {e.Message}",
                $"Der Fehlerbericht in der Zwischenablage konnte nicht gelesen werden: {e.Message}"));
        }
    }

    /// <summary>How much of the debug log the report carries (this session's end, then the one before).</summary>
    private const int ReportLogBytes = 256 * 1024;
    private static readonly JsonSerializerOptions ReportJson = new() { IncludeFields = true };

    public void Dispose()
    {
        framework.Update -= Update;
        try
        {
            framework.RunOnFrameworkThread(() =>
            {
                // After a fault in unlock and queue its view of whose chain runs is stale: leave Provenance alone.
                if (!saucerFault) saucer.StopChain();
                table.Stop();
            }).Wait(2000);
        }
        catch (Exception e) { log.Error("{Table} stop on unload failed with {Type}", table.Name, e.GetType().Name); }
        plugin.UiBuilder.Draw -= Draw;
        plugin.UiBuilder.OpenMainUi -= Show;
        plugin.UiBuilder.OpenConfigUi -= Configure;
        commands.RemoveHandler(command);
        bar?.Dispose();
        panel.Dispose();
        log.Information("{Table} stopped", table.Name);
        debug.Dispose();
    }
}
